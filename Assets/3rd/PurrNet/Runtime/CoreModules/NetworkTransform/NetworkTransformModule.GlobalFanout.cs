using System.Collections.Generic;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;

namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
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
            private bool[] _changed = new bool[0];
            private bool[] _mixed = new bool[0];
            private readonly List<NetworkTransform> _demoted = new();
            private readonly NTPeerSlotIndex _peerSlots = new();
            private int _botCount;

            public GlobalFanout(NetworkTransformModule module) => _module = module;

            private void KeepRepairs(NTUnreliableSendStream global)
            {
                _module._repairs.Expire(_module._currentTick);
                for (int i = 0; i < global.tickPackets.Count; i++)
                {
                    var record = _module._sharedPackets[global.tickPackets[i]];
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

                ushort seq = peer.nextSeq;
                ref var slot = ref peer.ring[seq % NTUnreliable.RING_SIZE];
                if (slot.entries != null)
                    NTSharedEntries.Release(slot.entries);
                slot = new NTUnreliableSlot
                {
                    used = true,
                    seq = seq,
                    order = peer.nextOrder,
                    tick = _module._currentTick
                };

                peer.deferredAnchors.Add(new NTDeferredAnchor
                {
                    entries = anchor.entries,
                    excluded = CopyExcluded(anchor.excluded),
                    order = anchor.order,
                    seq = seq,
                    tick = anchor.tick,
                    repaired = true
                });

                peer.nextSeq += 1;
                peer.nextOrder += 1;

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

                _module._global = new NTUnreliableSendStream { asServer = _module._asServer, prevBaselines = new NTBaselineSlot[0] };
                _module._global.EnsureBaselineCapacity(_module._byIndex.Count);
                _module._global.pendingInitialized = true;
                for (int i = 0; i < _module._networkTransforms.Count; i++)
                {
                    var nt = _module._networkTransforms[i];
                    if (_module.IsLive(nt) && nt.IsSpawned(_module._asServer))
                        AddPending(_module._global, nt);
                }

                return _module._global;
            }

            // The peer takes the transform over from the shared stream, starting from its state.
            public void AddException(NTUnreliableSendStream peer, int index, in NTBaselineSlot? baseline = null)
            {
                var g = _module._global;
                if (index < 0 || index >= _module._byIndex.Count || _module._byIndex[index] is not { } nt)
                    return;

                peer.EnsureBaselineCapacity(_module._byIndex.Count);
                g.EnsureBaselineCapacity(_module._byIndex.Count);
                if (!peer.overrideByIndex[index])
                {
                    peer.overrideByIndex[index] = true;
                    peer.overrides.Add(index);
                    peer.SetAdaptiveAt(index, g.adaptiveByIndex[index]);
                }

                peer.baselines[index] = baseline ?? g.baselines[index];
                if (!peer.pendingByIndex[index])
                    AddPending(peer, nt);
            }

            public static void RemoveException(NTUnreliableSendStream peer, int index, NetworkID nid)
            {
                if (!peer.IsOverridden(index))
                    return;

                int slot = peer.overrides.IndexOf(index);
                if (slot < 0)
                    return;

                peer.overrides[slot] = peer.overrides[peer.overrides.Count - 1];
                peer.overrides.RemoveAt(peer.overrides.Count - 1);
                peer.overrideByIndex[index] = false;
                if (peer.pendingByIndex[index] && !RemovePending(peer, nid))
                    peer.pendingByIndex[index] = false;
            }

            private void ConvergeExceptions(NTUnreliableSendStream peer)
            {
                var g = _module._global;
                bool compact = false;
                for (int o = peer.overrides.Count - 1; o >= 0; o--)
                {
                    int i = peer.overrides[o];
                    if (i >= g.baselines.Length || i >= _module._byIndex.Count || _module._byIndex[i] is not { } nt)
                        continue;

                    ref var x = ref peer.baselines[i];
                    ref var y = ref g.baselines[i];
                    if (!x.has || !y.has || x.tick != y.tick || x.gen != y.gen || x.genEpoch != y.genEpoch ||
                        x.revision != y.revision || !VelocityEquals(x.velocity, y.velocity) || !x.state.Equals(y.state))
                        continue;
                    if (peer.generationOverrides.Count > 0 && peer.generationOverrides.ContainsKey(nt.registration.id))
                        continue;
                    if (peer.pendingByIndex[i] && !g.pendingByIndex[i])
                        continue;

                    int last = peer.overrides.Count - 1;
                    peer.overrides[o] = peer.overrides[last];
                    peer.overrides.RemoveAt(last);
                    peer.overrideByIndex[i] = false;
                    if (peer.pendingByIndex[i])
                    {
                        peer.pendingByIndex[i] = false;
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
                    if (!_module.IsLive(nt) || !peer.IsPending(nt))
                        continue;
                    if (write != read)
                        pending[write] = nt;
                    write++;
                }
                pending.RemoveRange(write, pending.Count - write);
            }

            // A demoted transform is every candidate peer's own until it can be shared again or who
            // controls it changes; until then its changes are queued by QueueChangedExceptions alone.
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

            // Exceptions are the peer's own transforms: their changes are its own pending work.
            public void QueueChangedExceptions(List<NetworkTransform> changed)
            {
                bool any = false;
                foreach (var peer in _module._global.followers)
                {
                    if (peer.overrides.Count > 0)
                    {
                        any = true;
                        break;
                    }
                }

                if (!any)
                    return;

                if (_changed.Length < _module._byIndex.Count)
                    System.Array.Resize(ref _changed, _module._byIndex.Count);
                for (int i = 0; i < changed.Count; i++)
                {
                    int index = changed[i].registration.GetIndex(_module._asServer);
                    if (index >= 0 && index < _changed.Length)
                        _changed[index] = true;
                }

                foreach (var peer in _module._global.followers)
                {
                    var overrides = peer.overrides;
                    if (overrides.Count == 0)
                        continue;

                    if (overrides.Count <= changed.Count)
                    {
                        for (int o = 0; o < overrides.Count; o++)
                        {
                            int index = overrides[o];
                            if (index < _changed.Length && _changed[index] && !peer.pendingByIndex[index] &&
                                _module._byIndex[index] is { } nt)
                                AddPending(peer, nt);
                        }
                    }
                    else
                    {
                        for (int i = 0; i < changed.Count; i++)
                        {
                            var nt = changed[i];
                            int index = nt.registration.GetIndex(_module._asServer);
                            if (peer.IsOverridden(index) && !peer.pendingByIndex[index])
                                AddPending(peer, nt);
                        }
                    }
                }

                for (int i = 0; i < changed.Count; i++)
                {
                    int index = changed[i].registration.GetIndex(_module._asServer);
                    if (index >= 0 && index < _changed.Length)
                        _changed[index] = false;
                }
            }

            private bool ObservedByAllPeers(NetworkTransform nt, PlayerID localPlayer, int peerCount)
            {
                if (nt.HasRemoteController || !nt.id.HasValue || !nt.IsSpawned(_module._asServer))
                    return false;

                var observers = nt.observers;
                int count = observers?.Count ?? 0;
                if (_botCount > 0)
                {
                    if (count == peerCount + _botCount + (localPlayer != PlayerID.Server ? 1 : 0))
                        return true;

                    for (int i = count; i-- > 0;)
                    {
                        if (observers[i].isBot)
                            count--;
                    }
                }

                if (count != peerCount && localPlayer != PlayerID.Server)
                {
                    for (int i = 0; i < count; i++)
                    {
                        if (observers[i] == localPlayer)
                        {
                            count--;
                            break;
                        }
                    }
                }

                return count == peerCount;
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
                        if (peer.leader != g)
                            continue;
                        if (!_module.IsSendCandidate(nt, player, localPlayer))
                        {
                            RemoveException(peer, index, nt.registration.id);
                            continue;
                        }

                        if (!peer.IsOverridden(index))
                            AddException(peer, index);
                        else if (!peer.pendingByIndex[index])
                            AddPending(peer, nt);
                    }

                    RemovePending(g, nt.registration.id);
                    if (index < g.baselines.Length)
                    {
                        g.baselines[index] = default;
                        g.prevBaselines[index] = default;
                        g.SetAdaptiveAt(index, null);
                    }

                    if (_mixed.Length < _module._byIndex.Count)
                        System.Array.Resize(ref _mixed, _module._byIndex.Count);
                    if (index >= 0)
                        _mixed[index] = true;
                }

                _demoted.Clear();
            }

            private NTUnreliableSendStream PrepareGlobalPeer(PlayerID player, PlayerID localPlayer)
            {
                var g = _module._global;
                var peer = _module.GetSendStream(player);
                if (peer.leader == g)
                    return peer;

                if (peer.leader != null)
                    _module.MaterializeFollower(peer);
                for (int i = peer.followers.Count - 1; i >= 0; i--)
                    _module.MaterializeFollower(peer.followers[i]);

                // A new peer has no baseline of its own yet: everything it observes starts as its own
                // and joins the shared stream as its anchors are acknowledged.
                peer.pending.Clear();
                peer.EnsureBaselineCapacity(_module._byIndex.Count);
                for (int i = 0; i < peer.baselines.Length; i++)
                {
                    peer.pendingByIndex[i] = false;
                    peer.overrideByIndex[i] = false;
                }
                peer.overrides.Clear();

                bool hadState = peer.pendingInitialized;
                peer.pendingInitialized = true;
                peer.leader = g;
                g.followers.Add(peer);

                for (int i = 0; i < _module._networkTransforms.Count; i++)
                {
                    var nt = _module._networkTransforms[i];
                    if (!_module.IsSendCandidate(nt, player, localPlayer))
                        continue;
                    int index = nt.registration.GetIndex(_module._asServer);
                    AddException(peer, index, hadState ? peer.baselines[index] : default(NTBaselineSlot));
                }

                return peer;
            }

            // Due anchors of a peer: its own patch packets carry its exceptions' baselines; a shared
            // anchor it lost leaves it on the baseline the shared stream had before adopting it.
            private void ProcessGlobalPeerAnchors(PlayerID player, NTUnreliableSendStream peer, PlayerID localPlayer)
            {
                var g = _module._global;
                var deferred = peer.deferredAnchors;
                List<int> completed = null;
                int writeIndex = 0;
                for (int i = 0; i < deferred.Count; i++)
                {
                    var anchor = deferred[i];
                    if ((short)(_module._currentTick - anchor.tick) < _module._anchorAdoptDelay)
                    {
                        deferred[writeIndex++] = anchor;
                        continue;
                    }

                    var decision = DecideAnchor(peer, anchor);
                    if (decision == NTAnchorDecision.Optimistic)
                        peer.ring[anchor.seq % NTUnreliable.RING_SIZE].optimistic = true;

                    if (anchor.patch)
                    {
                        if (decision != NTAnchorDecision.Lost)
                            _module.AdoptEntries(peer, anchor.entries, anchor.order, true, decision == NTAnchorDecision.Acked,
                                ref completed);
                        else
                            NTSharedEntries.Release(anchor.entries);
                    }
                    else
                    {
                        if (decision == NTAnchorDecision.Optimistic)
                        {
                            deferred[writeIndex++] = anchor;
                            continue;
                        }

                        if (decision == NTAnchorDecision.Lost && TrySendRepair(player, peer, anchor))
                        {
                            if (anchor.excluded != null)
                                ListPool<NetworkID>.Destroy(anchor.excluded);
                            _module._repairs.Return(anchor.bytes);
                            continue;
                        }

                        _module._repairs.Return(anchor.bytes);

                        if (decision == NTAnchorDecision.Lost)
                        {
                            var entries = anchor.entries;
                            for (int e = 0; e < entries.Count; e++)
                            {
                                var nt = entries[e].transform;
                                if (!_module.IsLive(nt) || !nt.registration.id.Equals(entries[e].nid) || entries[e].life != nt.registration.life ||
                                    (anchor.excluded != null && anchor.excluded.Contains(entries[e].nid)))
                                    continue;
                                int index = nt.registration.GetIndex(_module._asServer);
                                if (peer.IsOverridden(index) || index >= g.baselines.Length ||
                                    !_module.IsSendCandidate(nt, player, localPlayer))
                                    continue;
                                var current = g.baselines[index];
                                if (current.has && current.tick == anchor.tick)
                                    AddException(peer, index, g.prevBaselines[index]);
                                else if (current.has && (short)(current.tick - anchor.tick) < 0)
                                    AddException(peer, index, current);
                                else
                                    AddException(peer, index, default(NTBaselineSlot));
                            }
                        }

                        NTSharedEntries.Release(anchor.entries);
                    }

                    if (anchor.excluded != null)
                        ListPool<NetworkID>.Destroy(anchor.excluded);
                }

                deferred.RemoveRange(writeIndex, deferred.Count - writeIndex);

                if (completed != null)
                {
                    RemovePendingCompleted(peer, completed);
                    ListPool<int>.Destroy(completed);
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
                    if (peer.leader != g || peer.tickInvalidations.Count == 0)
                        continue;

                    for (int i = 0; i < peer.tickInvalidations.Count; i++)
                    {
                        var nid = peer.tickInvalidations[i];
                        if (!_module.TryGetRegisteredTransform(nid, out var nt))
                            continue;
                        int index = nt.registration.GetIndex(_module._asServer);
                        if (_module.IsSendCandidate(nt, player, localPlayer))
                        {
                            // The registry lookup above already resolved the observer change.
                            AddException(peer, index, new NTBaselineSlot { hasFloor = true, floorTick = _module._currentTick });
                            peer.SetAdaptiveAt(index, null);
                        }
                        else
                        {
                            RemoveException(peer, index, nid);
                        }
                    }

                    peer.tickInvalidations.Clear();
                }
            }

            public void SendGlobalFanout(IReadOnlyList<PlayerID> players, PlayerID localPlayer)
            {
                var g = GetGlobalStream();
                PreparePeers(g, players, localPlayer);
                if (g.budgetBits == 0)
                    return;

                ApplyObserverChanges(g, localPlayer);

                DemoteMixedTransforms(localPlayer);

                // The shared encode.
                g.tickPackets.Clear();
                g.lastSendTick = _module._currentTick;
                g.hasSent = true;
                _module.AdoptDeferredAnchors(g);

                if (g.pending.Count > 0)
                {
                    _shareKeysMarker.Begin();
                    bool shareable = _module._sharedPackets.TryBuildShareKeys(g, _module._currentTick, out int keyCount);
                    _shareKeysMarker.End();

                    if (shareable)
                    {
                        for (int i = 0; i < keyCount;)
                            i = _module.EncodeSharePacket(default, g, i, keyCount);
                    }
                }

                if (NTUnreliable.IsAnchorTick(_module._currentTick))
                    KeepRepairs(g);

                _peerSlots.BeginPass();
                for (var i = 0; i < players.Count; i++)
                {
                    var player = players[i];
                    if (player == localPlayer || !_module._sendStreams.TryGetValue(player, out var peer) || peer.leader != g)
                        continue;

                    _peerSlots.Add(player);
                }

                int peerCount = g.followers.Count;
                for (int p = 0; p < g.tickPackets.Count; p++)
                    MarkObservers(_module._sharedPackets[g.tickPackets[p]], localPlayer, peerCount);

                for (var i = 0; i < players.Count; i++)
                {
                    var player = players[i];
                    if (player == localPlayer || !_module._sendStreams.TryGetValue(player, out var peer) || peer.leader != g)
                        continue;

                    SendGlobalPeer(player, peer, localPlayer, _peerSlots[player]);
                }
            }

            // Which peers observe which entries of a shared packet. Packets whose transforms every
            // peer observes (the common case) are left unmarked and replayed as they are.
            private void MarkObservers(NTSharePacket record, PlayerID localPlayer, int peerCount)
            {
                var refs = record.refs;
                int count = record.entries.Count;
                record.mixed = false;
                for (int e = 0; e < count; e++)
                {
                    if (!ObservedByAllPeers(refs[e].transform, localPlayer, peerCount))
                    {
                        record.mixed = true;
                        break;
                    }
                }

                if (!record.mixed)
                    return;

                int slots = _peerSlots.Count;
                int words = (count + 63) >> 6;
                record.words = words;
                if (record.rows.Length < slots * words)
                    record.rows = new ulong[slots * words];
                else
                    System.Array.Clear(record.rows, 0, slots * words);
                if (record.all.Length < words)
                    record.all = new ulong[words];
                else
                    System.Array.Clear(record.all, 0, words);
                if (record.visible.Length < slots)
                    record.visible = new int[slots];
                else
                    System.Array.Clear(record.visible, 0, slots);
                record.allCount = 0;

                for (int e = 0; e < count; e++)
                {
                    var nt = refs[e].transform;
                    ulong bit = 1UL << (e & 63);
                    if (ObservedByAllPeers(nt, localPlayer, peerCount))
                    {
                        record.all[e >> 6] |= bit;
                        record.allCount++;
                        continue;
                    }

                    var observers = nt.observers;
                    int observerCount = observers?.Count ?? 0;
                    for (int o = 0; o < observerCount; o++)
                    {
                        if (!_peerSlots.TryGetSlot(observers[o], out int slot))
                            continue;
                        record.rows[slot * words + (e >> 6)] |= bit;
                        record.visible[slot]++;
                    }
                }
            }

            private void SendGlobalPeer(PlayerID player, NTUnreliableSendStream peer, PlayerID localPlayer, int slot)
            {
                var g = _module._global;
                ProcessGlobalPeerAnchors(player, peer, localPlayer);
                if (peer.overrides.Count > 0)
                    ConvergeExceptions(peer);

                peer.tickPackets.Clear();
                peer.lastSendTick = _module._currentTick;
                peer.hasSent = true;

                var observed = new ObservedPacketWriter(_module, player, peer);
                _forced.Clear();
                _forcedSet.Clear();
                for (int p = 0; p < g.tickPackets.Count; p++)
                {
                    var record = _module._sharedPackets[g.tickPackets[p]];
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
                    for (int e = 0; e < entries.Count && peer.overrides.Count > 0; e++)
                    {
                        ref var entry = ref record.refs[e];
                        int index = entry.index;
                        if (peer.IsOverridden(index))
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

                if (peer.overrides.Count > 0)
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
                    if (!peer.IsOverridden(index))
                        continue;
                    _patches.Add((nt, _forcedSet.Remove(index)));
                }

                for (int f = 0; f < _forced.Count; f++)
                {
                    int index = _forced[f];
                    if (_forcedSet.Contains(index) && index < _module._byIndex.Count && _module._byIndex[index] is { } nt)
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
                    BitPacker packer = null;
                    List<NTUnreliableEntry> pending = null;
                    int countPos = 0;
                    int writtenCount = 0;
                    int lastDist = 0;
                    NetworkID lastNid = default;
                    PackedInt lastLen = default;

                    for (; p < _patches.Count; p++)
                    {
                        var (nt, force) = _patches[p];
                        if (!_module.IsSendCandidate(nt, player, localPlayer))
                            continue;

                        var nid = nt.registration.id;
                        var writeResult = TryWriteEntry(nt, peer, _module._currentTick, lastDist, out var plan,
                            out var newLastDist, out var velocity, out var wireGen, out var wireGenEpoch, force);

                        if (writeResult == NTWriteResult.SkipAcked)
                        {
                            RemovePending(peer, nid);
                            continue;
                        }

                        if (writeResult != NTWriteResult.Written)
                            continue;

                        int entryBits = plan.bits;
                        if (writtenCount > 0 && packer!.positionInBits + entryBits + ENTRY_HEADER_BITS > budgetBits)
                            break;

                        entriesWrittenCount++;

                        if (packer == null)
                        {
                            packer = BitPackerPool.Get();
                            pending = NTSharedEntries.Rent();
                            countPos = packer.positionInBits;
                            Packer<int>.Write(packer, 0);
                        }

                        PackedInt length = entryBits;
                        DeltaPacker<PackedInt>.Write(packer, lastLen, length);
                        lastLen = length;
                        DeltaPacker<NetworkID>.Write(packer, lastNid, nid);
                        WriteEntry(packer, plan);

                        lastNid = nid;
                        lastDist = newLastDist;
                        writtenCount += 1;
                        if (plan.absolute)
                            ((NTSharedEntries)pending).hasAbsolute = true;
                        pending.Add(new NTUnreliableEntry
                        {
                            nid = lastNid,
                            state = nt.capturedState,
                            velocity = velocity,
                            tick = _module._currentTick,
                            gen = wireGen,
                            genEpoch = wireGenEpoch,
                            revision = nt.capturedRevision,
                            life = nt.registration.life,
                            transform = nt
                        });
                    }

                    if (writtenCount == 0)
                        break;

                    var lastPos = packer.positionInBits;
                    packer.SetBitPosition(countPos);
                    Packer<int>.Write(packer, writtenCount);
                    packer.SetBitPosition(lastPos);

                    _module.CommitPacket(player, peer, packer, pending, null, true);
                    packer.Dispose();
                }

                _patches.Clear();
                _prepareUnreliableMarker.End();
            }
        }
    }
}
