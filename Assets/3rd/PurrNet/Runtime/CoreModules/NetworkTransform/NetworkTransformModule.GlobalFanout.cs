using System.Collections.Generic;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;

namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
        // A peer remains independent until its baseline, generation and pending work
        // agree with the shared stream. This index only needs access to registration slots.
        private sealed class PeerOverrides
        {
            private readonly TransformRegistry _registry;
            private bool[] _changed = System.Array.Empty<bool>();

            public PeerOverrides(in TransformRegistry registry) => _registry = registry;

            // The peer takes the transform over from the shared stream, starting from its state.
            public void Add(NTUnreliableSendStream shared, NTUnreliableSendStream peer, int index,
                in NTBaselineSlot? baseline = null)
            {
                if (index < 0 || index >= _registry.slotCount || _registry.AtSlot(index) is not { } nt)
                    return;

                peer.slots.EnsureCapacity(_registry.slotCount);
                shared.slots.EnsureCapacity(_registry.slotCount);
                peer.slots.BeginOverride(index, shared.slots.adaptiveByIndex[index]);

                peer.slots.baselines[index] = baseline ?? shared.slots.baselines[index];
                if (!peer.slots.pendingByIndex[index])
                    AddPending(peer, nt);
            }

            public static void Remove(NTUnreliableSendStream peer, int index, NetworkID nid)
            {
                if (!peer.slots.RemoveOverride(index))
                    return;

                if (peer.slots.pendingByIndex[index] && !RemovePending(peer, nid))
                    peer.slots.pendingByIndex[index] = false;
            }

            public void Converge(NTUnreliableSendStream shared, NTUnreliableSendStream peer)
            {
                bool compact = false;
                for (int o = peer.slots.overrideCount - 1; o >= 0; o--)
                {
                    int i = peer.slots.OverrideAt(o);
                    if (i >= shared.slots.baselines.Length || i >= _registry.slotCount || _registry.AtSlot(i) is not { } nt)
                        continue;

                    if (!peer.slots.MatchesShared(i, in shared.slots) ||
                        peer.generationOverrides.ContainsKey(nt.registration.id))
                        continue;

                    peer.slots.RemoveOverrideAt(o);
                    if (peer.slots.pendingByIndex[i])
                    {
                        peer.slots.pendingByIndex[i] = false;
                        compact = true;
                    }
                }

                // Many exceptions converge on the same anchor. Remove them in one stable
                // pass instead of searching and shifting the sorted list for each one.
                if (!compact)
                    return;

                var pending = peer.pending;
                int write = 0;
                for (int read = 0; read < pending.Count; read++)
                {
                    var nt = pending[read];
                    if (nt is null || !peer.IsPending(nt))
                        continue;
                    if (write != read)
                        pending[write] = nt;
                    write++;
                }
                pending.RemoveRange(write, pending.Count - write);
            }

            // Mark by transform once per gather, regardless of the number of peers.
            public void QueueChanged(Dictionary<PlayerID, NTUnreliableSendStream>.ValueCollection streams,
                List<NetworkTransform> changed, bool asServer)
            {
                bool marked = false;
                foreach (var peer in streams)
                {
                    int count = peer.slots.overrideCount;
                    if (peer.shared == null || count == 0)
                        continue;

                    // Intersect by scanning the shorter list, preserving its original order.
                    if (count > changed.Count)
                    {
                        foreach (var nt in changed)
                        {
                            int index = nt.registration.GetIndex(asServer);
                            if (peer.slots.IsOverridden(index) && !peer.slots.pendingByIndex[index])
                                AddPending(peer, nt);
                        }
                        continue;
                    }

                    if (!marked)
                    {
                        if (_changed.Length < _registry.slotCount)
                            System.Array.Resize(ref _changed, _registry.slotCount);
                        MarkChanges(changed, asServer, true);
                        marked = true;
                    }
                    QueueOverrides(peer);
                }

                if (marked)
                    MarkChanges(changed, asServer, false);
            }

            private void MarkChanges(List<NetworkTransform> changed, bool asServer, bool value)
            {
                foreach (var nt in changed)
                {
                    int index = nt.registration.GetIndex(asServer);
                    if ((uint)index < (uint)_changed.Length)
                        _changed[index] = value;
                }
            }

            private void QueueOverrides(NTUnreliableSendStream peer)
            {
                for (int o = 0; o < peer.slots.overrideCount; o++)
                {
                    int index = peer.slots.OverrideAt(o);
                    if (index < _changed.Length && _changed[index] && !peer.slots.pendingByIndex[index] &&
                        _registry.AtSlot(index) is { } nt)
                        AddPending(peer, nt);
                }
            }
        }

        // One shared stream encodes every transform once per tick and never loses a packet: it
        // adopts each anchor at the common delay. Every peer sends the shared packets under its
        // own sequence. A transform whose baseline a peer lacks (it lost the anchor, NACKed it,
        // just started observing it) is an exception for that peer: excluded from the shared
        // packets' adoption, encoded against the peer's own baseline in a patch packet, and handed
        // back to the shared stream once both baselines match again.
        private sealed class GlobalFanout
        {
            private readonly NetworkTransformModule _module;
            private readonly List<int> _forced = new();
            private readonly HashSet<int> _forcedSet = new();
            private readonly List<NetworkID> _excluded = new();
            private readonly List<(NetworkTransform nt, bool force)> _patches = new();
            private bool[] _mixed = new bool[0];
            private readonly List<NetworkTransform> _demoted = new();
            private readonly NTPeerSlotIndex _peerSlots = new();
            private int _botCount;

            public GlobalFanout(NetworkTransformModule module) => _module = module;

            private void KeepRepairs()
            {
                for (int i = 0; i < _module._sharedPackets.Count; i++)
                {
                    var record = _module._sharedPackets[i];
                    _module._repairs.Store(record.entries, _module._currentTick, record.packet.ToByteData().span);
                }
            }

            // Resends a shared anchor the peer lost, as it was: its deltas are against the shared
            // stream's previous anchor, which the peer holds, so the peer gets the shared baseline back
            // instead of taking every transform in it over.
            private bool TrySendRepair(PlayerID player, NTUnreliableSendStream peer, in NTDeferredAnchor anchor)
            {
                if (!_module._repairs.TryGet(anchor, out var payload))
                    return false;

                ushort seq = peer.delivery.RecordRepair(_module._currentTick, anchor);

                var delta = new NetworkTransformUnreliableDelta
                {
                    scene = _module._scene,
                    seq = seq,
                    tick = anchor.tick,
                    repair = true,
                    packet = payload
                };
                _module.SendDelta(player, delta, seq);
                return true;
            }

            private NTUnreliableSendStream GetGlobalStream()
            {
                if (_module._global != null)
                    return _module._global;

                _module._global = new NTUnreliableSendStream { asServer = _module._asServer };
                _module._global.slots.TrackPrevious();
                _module._global.slots.EnsureCapacity(_module._registry.slotCount);
                _module._global.pendingInitialized = true;
                for (int i = 0; i < _module._registry.Count; i++)
                {
                    var nt = _module._registry[i];
                    if (_module.IsLive(nt) && nt.IsSpawned(_module._asServer))
                        AddPending(_module._global, nt);
                }

                return _module._global;
            }

            // A demoted transform is every candidate peer's own until it can be shared again or who
            // controls it changes; until then its changes are queued by PeerOverrides.QueueChanged alone.
            public bool StaysDemoted(NetworkTransform nt, PlayerID localPlayer)
            {
                int index = nt.registration.GetIndex(_module._asServer);
                if (index < 0 || index >= _mixed.Length || !_mixed[index])
                    return false;

                if (!SharedByPeers(nt, localPlayer))
                    return true;

                _mixed[index] = false;
                return false;
            }

            public void ForgetDemotion(int index)
            {
                if (index >= 0 && index < _mixed.Length)
                    _mixed[index] = false;
            }

            // The shared stream carries the transforms no peer controls and at least one observes.
            private bool SharedByPeers(NetworkTransform nt, PlayerID localPlayer)
            {
                if (nt.HasRemoteController || !nt.id.HasValue)
                    return false;

                var observers = nt.observers;
                int count = observers?.Count ?? 0;
                if (_botCount > 0)
                {
                    for (int i = 0; i < count; i++)
                    {
                        if (!observers[i].isBot && observers[i] != localPlayer)
                            return true;
                    }

                    return false;
                }

                return count > 1 || (count == 1 && observers[0] != localPlayer);
            }

            // A transform a peer controls is each other candidate peer's own.
            private void DemoteMixedTransforms(PlayerID localPlayer)
            {
                var g = _module._global;
                _demoted.Clear();
                for (int i = 0; i < g.pending.Count; i++)
                {
                    var nt = g.pending[i];
                    if (_module.IsLive(nt) && !(nt.IsSpawned(_module._asServer) && SharedByPeers(nt, localPlayer)))
                        _demoted.Add(nt);
                }

                if (_demoted.Count == 0)
                    return;

                for (int d = 0; d < _demoted.Count; d++)
                {
                    var nt = _demoted[d];
                    int index = nt.registration.GetIndex(_module._asServer);
                    foreach (var (player, peer) in _module._sendStreams)
                    {
                        if (peer.shared != g)
                            continue;
                        if (!_module.IsSendCandidate(nt, player, localPlayer))
                        {
                            PeerOverrides.Remove(peer, index, nt.registration.id);
                            continue;
                        }

                        if (!peer.slots.IsOverridden(index))
                            _module._overrides.Add(g, peer, index);
                        else if (!peer.slots.pendingByIndex[index])
                            AddPending(peer, nt);
                    }

                    RemovePending(g, nt.registration.id);
                    g.slots.ForgetBaseline(index);

                    if (_mixed.Length < _module._registry.slotCount)
                        System.Array.Resize(ref _mixed, _module._registry.slotCount);
                    if (index >= 0)
                        _mixed[index] = true;
                }

                _demoted.Clear();
            }

            private NTUnreliableSendStream PrepareGlobalPeer(PlayerID player, PlayerID localPlayer)
            {
                var g = _module._global;
                var peer = _module.GetSendStream(player);
                if (peer.shared == g)
                    return peer;

                // A new peer has no baseline of its own yet: everything it observes starts as its own
                // and joins the shared stream as its anchors are acknowledged.
                peer.pending.Clear();
                peer.slots.EnsureCapacity(_module._registry.slotCount);
                peer.slots.ResetPeerMembership();

                bool hadState = peer.pendingInitialized;
                peer.pendingInitialized = true;
                peer.shared = g;

                for (int i = 0; i < _module._registry.Count; i++)
                {
                    var nt = _module._registry[i];
                    if (!_module.IsSendCandidate(nt, player, localPlayer))
                        continue;
                    int index = nt.registration.GetIndex(_module._asServer);
                    _module._overrides.Add(g, peer, index, hadState ? peer.slots.baselines[index] : default(NTBaselineSlot));
                }

                return peer;
            }

            // Due anchors of a peer: its own patch packets carry its exceptions' baselines; a shared
            // anchor it lost leaves it on the baseline the shared stream had before adopting it.
            private void ProcessGlobalPeerAnchors(PlayerID player, NTUnreliableSendStream peer, PlayerID localPlayer)
            {
                var deferred = peer.delivery.deferredAnchors;
                List<int> completed = null;
                int writeIndex = 0;
                for (int i = 0; i < deferred.Count; i++)
                {
                    var anchor = deferred[i];
                    if (!_module._adoption.IsDue(_module._currentTick, anchor.tick) ||
                        !ResolveAnchor(player, peer, localPlayer, in anchor, ref completed))
                    {
                        deferred[writeIndex++] = anchor;
                        continue;
                    }
                    anchor.ReleasePayload(_module._repairs);
                }
                deferred.RemoveRange(writeIndex, deferred.Count - writeIndex);
                if (completed != null)
                {
                    BaselineAdoption.RemovePendingCompleted(peer, completed);
                    ListPool<int>.Destroy(completed);
                }
            }

            // A patch can be adopted before confirmation. Shared entries must remain
            // available for repair until their ACK arrives or the receive window expires.
            private bool ResolveAnchor(PlayerID player, NTUnreliableSendStream peer, PlayerID localPlayer,
                in NTDeferredAnchor anchor, ref List<int> completed)
            {
                var decision = peer.delivery.Decide(anchor.seq);
                bool expired = NTRepairCache.IsExpired(_module._currentTick, anchor.tick);
                if (decision == NTAnchorDecision.Optimistic && expired)
                    decision = NTAnchorDecision.Lost;
                if (decision == NTAnchorDecision.Optimistic)
                    peer.delivery.MarkOptimistic(anchor.seq);

                if (anchor.patch)
                {
                    if (decision != NTAnchorDecision.Lost)
                        BaselineAdoption.AdoptEntries(_module, peer, anchor.entries, anchor.order, true,
                            decision == NTAnchorDecision.Acked, ref completed);
                    else
                        NTSharedEntries.Release(anchor.entries);
                    return true;
                }
                if (decision == NTAnchorDecision.Optimistic)
                    return false;

                if (decision == NTAnchorDecision.Lost)
                {
                    if (!expired && TrySendRepair(player, peer, anchor))
                        return true; // Repair owns the retained entries now.
                    RecoverLostEntries(player, peer, localPlayer, in anchor);
                }
                NTSharedEntries.Release(anchor.entries);
                return true;
            }

            private void RecoverLostEntries(PlayerID player, NTUnreliableSendStream peer,
                PlayerID localPlayer, in NTDeferredAnchor anchor)
            {
                var shared = _module._global;
                foreach (var entry in anchor.entries)
                {
                    var nt = entry.transform;
                    if (!_module.IsLive(nt) || !nt.registration.id.Equals(entry.nid) ||
                        entry.life != nt.registration.life || anchor.excluded?.Contains(entry.nid) == true)
                        continue;
                    int index = nt.registration.GetIndex(_module._asServer);
                    if (peer.slots.IsOverridden(index) || index >= shared.slots.baselines.Length ||
                        !_module.IsSendCandidate(nt, player, localPlayer))
                        continue;

                    _module._overrides.Add(shared, peer, index, shared.slots.BeforeLoss(index, anchor.tick));
                }
            }

            private void PreparePeers(NTUnreliableSendStream g, IReadOnlyList<PlayerID> players, PlayerID localPlayer)
            {
                _botCount = 0;
                for (var i = 0; i < players.Count; i++)
                {
                    var player = players[i];
                    if (player.isBot)
                    {
                        _botCount++;
                        continue;
                    }

                    if (player == localPlayer)
                        continue;
                    var peer = PrepareGlobalPeer(player, localPlayer);
                    if (peer.budgetBits == 0)
                        peer.budgetBits = CalculateBudgetBits(_module._manager.GetMTU(player, Channel.Unreliable, _module._asServer));
                    if (g.budgetBits == 0 || peer.budgetBits < g.budgetBits)
                        g.budgetBits = peer.budgetBits;
                }
            }

            private void ApplyObserverChanges(NTUnreliableSendStream g, PlayerID localPlayer)
            {
                // Observer changes of this tick: a peer that starts observing a transform takes it over
                // until it has the shared baseline; one that stops observing simply stops getting it.
                foreach (var (player, peer) in _module._sendStreams)
                {
                    if (peer.shared != g || peer.tickInvalidations.Count == 0)
                        continue;

                    for (int i = 0; i < peer.tickInvalidations.Count; i++)
                    {
                        var nid = peer.tickInvalidations[i];
                        if (!_module._registry.TryGet(nid, out var nt))
                            continue;
                        int index = nt.registration.GetIndex(_module._asServer);
                        if (_module.IsSendCandidate(nt, player, localPlayer))
                        {
                            // The registry lookup above already resolved the observer change.
                            _module._overrides.Add(g, peer, index, new NTBaselineSlot { hasFloor = true, floorTick = _module._currentTick });
                            peer.slots.SetAdaptiveAt(index, null);
                        }
                        else
                        {
                            PeerOverrides.Remove(peer, index, nid);
                        }
                    }

                    peer.tickInvalidations.Clear();
                }
            }

            // A diagnostic stream cannot share the global encode. Filter stale or settled
            // entries before starting any packet, so a skipped pass never publishes a prefix.
            private bool PrepareSharedEntries(NTUnreliableSendStream stream)
            {
                var pending = stream.pending;
                for (int i = 0; i < pending.Count;)
                {
                    var nt = pending[i];
                    if (!_module.IsLive(nt))
                    {
                        pending.RemoveAt(i);
                        continue;
                    }

                    if (nt.adaptiveDebugDumpEnabled)
                        return false;

                    int index = nt.registration.GetIndex(stream.asServer);
                    ref var baseline = ref stream.slots.baselines[index];
                    if (baseline.has && baseline.genEpoch == nt.sendGenEpoch && baseline.revision == nt.capturedRevision &&
                        stream.slots.IsSettled(index, nt.hasSyncStrategy))
                    {
                        pending.RemoveAt(i);
                        stream.SetPending(nt, false);
                        continue;
                    }

                    i++;
                }

                return true;
            }

            public void SendGlobalFanout(IReadOnlyList<PlayerID> players, PlayerID localPlayer)
            {
                var g = GetGlobalStream();
                PreparePeers(g, players, localPlayer);
                if (g.budgetBits == 0)
                    return;

                ApplyObserverChanges(g, localPlayer);

                DemoteMixedTransforms(localPlayer);

                _module._adoption.AdoptDeferredAnchors(_module, g);
                if (g.pending.Count > 0 && PrepareSharedEntries(g))
                {
                    for (int i = 0; i < g.pending.Count;)
                        i = _module.EncodeSharePacket(i);
                }

                if (NTUnreliable.IsAnchorTick(_module._currentTick))
                    KeepRepairs();

                _peerSlots.BeginPass();
                for (var i = 0; i < players.Count; i++)
                {
                    var player = players[i];
                    if (player == localPlayer || !_module._sendStreams.TryGetValue(player, out var peer) || peer.shared != g)
                        continue;

                    _peerSlots.Add(player);
                }

                for (int p = 0; p < _module._sharedPackets.Count; p++)
                    _module._sharedPackets[p].MarkObservers(_peerSlots, localPlayer, _botCount, _module._asServer);

                for (var i = 0; i < players.Count; i++)
                {
                    var player = players[i];
                    if (player == localPlayer || !_module._sendStreams.TryGetValue(player, out var peer) || peer.shared != g)
                        continue;

                    SendGlobalPeer(player, peer, localPlayer, _peerSlots[player]);
                }
            }

            private void SendGlobalPeer(PlayerID player, NTUnreliableSendStream peer, PlayerID localPlayer, int slot)
            {
                ProcessGlobalPeerAnchors(player, peer, localPlayer);
                if (peer.slots.overrideCount > 0)
                    _module._overrides.Converge(_module._global, peer);

                var observed = new ObservedPacketWriter(_module, player, peer);
                _forced.Clear();
                _forcedSet.Clear();
                for (int p = 0; p < _module._sharedPackets.Count; p++)
                {
                    var record = _module._sharedPackets[p];
                    int visibleCount = record.mixed ? record.visible[slot] + record.allCount : record.entries.Count;
                    if (visibleCount < record.entries.Count)
                    {
                        if (visibleCount > 0)
                            observed.CopyVisible(record, slot);
                        continue;
                    }

                    entriesWrittenCount += record.entries.Count;
                    sharedPacketCount++;

                    List<NetworkID> excluded = null;
                    _excluded.Clear();
                    var entries = record.entries;
                    for (int e = 0; e < entries.Count && peer.slots.overrideCount > 0; e++)
                    {
                        ref var entry = ref record.refs[e];
                        int index = entry.index;
                        if (peer.slots.IsOverridden(index))
                        {
                            _excluded.Add(entry.nid);
                            if (_forcedSet.Add(index))
                                _forced.Add(index);
                        }
                    }

                    if (_excluded.Count > 0)
                    {
                        // Every entry excluded: nothing in it is for this peer.
                        if (_excluded.Count == entries.Count)
                            continue;
                        excluded = _excluded;
                    }

                    _module.CommitPacket(player, peer, record.packet, record.entries, excluded);
                }

                observed.Flush();

                if (peer.slots.overrideCount > 0)
                    EncodeGlobalPatches(player, peer, localPlayer);
            }

            // Pending overrides come first. A forced transform already in the pending
            // list must appear only once, even if several shared packets named it.
            private void CollectPatches(NTUnreliableSendStream peer)
            {
                _patches.Clear();
                for (int i = 0; i < peer.pending.Count; i++)
                {
                    var nt = peer.pending[i];
                    if (!_module.IsLive(nt))
                        continue;
                    int index = nt.registration.GetIndex(_module._asServer);
                    if (!peer.slots.IsOverridden(index))
                        continue;
                    _patches.Add((nt, _forcedSet.Remove(index)));
                }

                for (int f = 0; f < _forced.Count; f++)
                {
                    int index = _forced[f];
                    if (_forcedSet.Contains(index) && index < _module._registry.slotCount && _module._registry.AtSlot(index) is { } nt)
                        _patches.Add((nt, true));
                }

                _forced.Clear();
                _forcedSet.Clear();
            }

            // The peer's own transforms: the ones it still has to send, and the ones the shared
            // packets carried this tick, which its client must take from the patch instead.
            private void EncodeGlobalPatches(PlayerID player, NTUnreliableSendStream peer, PlayerID localPlayer)
            {
                CollectPatches(peer);
                if (_patches.Count == 0)
                    return;

                _prepareUnreliableMarker.Begin();

                long budgetBits = peer.budgetBits;
                int p = 0;
                while (p < _patches.Count)
                {
                    var writer = new NTPacketWriter();

                    for (; p < _patches.Count; p++)
                    {
                        var (nt, force) = _patches[p];
                        if (!_module.IsSendCandidate(nt, player, localPlayer))
                            continue;

                        var result = NTEntryPlan.Prepare(nt, peer, _module._currentTick, out var plan, force);
                        if (result == NTWriteResult.SkipAcked)
                            RemovePending(peer, nt.registration.id);
                        if (result != NTWriteResult.Written)
                            continue;

                        if (writer.WouldOverflow(budgetBits, plan.distance, plan.bodyBits))
                            break;

                        entriesWrittenCount++;
                        writer.Append(nt, _module._currentTick, in plan);
                    }

                    if (writer.packet == null)
                        break;
                    _module.FlushPacket(player, peer, ref writer, patch: true);
                }

                _patches.Clear();
                _prepareUnreliableMarker.End();
            }
        }
    }
}
