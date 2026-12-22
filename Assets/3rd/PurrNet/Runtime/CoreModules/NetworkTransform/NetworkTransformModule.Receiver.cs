using System.Collections.Generic;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;

namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
        // A receive stream lives for one peer's stay in this scene. Keep its
        // sequence window, deferred entries and feedback on the same lifetime.
        private sealed class Receiver
        {
            private readonly NetworkTransformModule _module;
            private readonly Dictionary<PlayerID, NTUnreliableRecvStream> _streams = new();
            private readonly List<NetworkID> _unknownKeys = new();
            private int _vouchBucketTicks;

            public Receiver(NetworkTransformModule module) => _module = module;

            public NTUnreliableRecvStream GetStream(PlayerID player)
            {
                if (!_streams.TryGetValue(player, out var stream))
                {
                    stream = new NTUnreliableRecvStream();
                    _streams.Add(player, stream);
                }

                return stream;
            }

            public void Release(PlayerID player)
            {
                if (_streams.Remove(player, out var stream))
                    NTUnreliable.Release(stream.ring);
            }

            public void ReleaseAll()
            {
                foreach (var stream in _streams.Values)
                    NTUnreliable.Release(stream.ring);
                _streams.Clear();
            }

            public void AttachAck(PlayerID player, ref NetworkTransformUnreliableDelta delta)
            {
                if (_streams.TryGetValue(player, out var stream) && stream.acks.hasPending)
                    delta.ack = stream.acks.TakeHeader();
            }

            public void Decode(PlayerID sender, NTUnreliableRecvStream stream,
                in NetworkTransformUnreliableDelta data, bool asServer)
            {
                using var decodeScope = _decodeUnreliableMarker.Auto();

                var window = stream.acks.window;

                if (!stream.acks.window.MarkReceived(data.seq, out var packetOrder))
                    return;

                bool committed = false;
                var decoded = ListPool<NTUnreliableEntry>.Instantiate();

                try
                {
                    using var packet = BitPackerPool.Get(data.packet);
                    packet.ResetPositionAndMode(true);

                    long packetEndLong = packet.positionInBits + data.packet.length * 8L;
                    if (packetEndLong > int.MaxValue)
                        return;
                    var reader = new DeltaReader(packet, (int)packetEndLong);
                    if (!reader.TryReadCount(out int ntCount))
                        return;

                    for (int i = 0; i < ntCount; i++)
                    {
                        if (!reader.TryReadHeader(out var lastNid, out int bodyEnd, out bool isAbsolute,
                                out byte gen, out int dist))
                            return;

                        bool recorded = false;

                        bool found = _module._factory.TryGetIdentity(_module._scene, lastNid, out var identity);
                        if (!data.patch && stream.hasPatches &&
                            (short)(data.tick - stream.lastPatchTick) < NTUnreliable.MAX_BASELINE_AGE &&
                            found && identity is NetworkTransform patchedNt &&
                            patchedNt.unreliableRecvHistory != null && patchedNt.unreliableRecvHistory.IsPatched(data.tick))
                        {
                            packet.SetBitPosition(bodyEnd);
                            continue;
                        }

                        if (found && identity is NetworkTransform nt &&
                            (!asServer || nt.IsControlling(sender, false)))
                        {
                            NetworkTransformState state = default;
                            NetworkTransformVelocity velocity = default;
                            bool ok;

                            if (isAbsolute)
                            {
                                state = nt.ReadAbsoluteState(packet);
                                ok = true;
                            }
                            else if (dist > 0 && nt.unreliableRecvHistory != null &&
                                     nt.unreliableRecvHistory.TryGet((ushort)(data.tick - dist), out var baseline,
                                         out var baseVel, out gen))
                            {
                                int tickDist = dist;
                                var predicted = NTUnreliable.GetDeltaPrediction(baseline, baseVel, tickDist);
                                state = nt.ReadDeltaState(packet, baseline, predicted);
                                velocity = NetworkTransformVelocity.Derive(baseline, state, tickDist);
                                ok = true;
                            }
                            else
                            {
                                ok = false;
                            }

                            if (packet.positionInBits > bodyEnd)
                                return;

                            if (ok)
                            {
                                NetworkIdentity frameParent = null;
                                if (state.frame == NetworkTransformFrame.LocalIdentity)
                                    _module._factory.TryGetIdentity(_module._scene, state.parentId, out frameParent);

                                if (data.repair ||
                                    nt.TryApplyUnreliableState(state, gen, packetOrder, data.tick, frameParent, isAbsolute))
                                {
                                    decoded.Add(new NTUnreliableEntry
                                    {
                                        nid = lastNid,
                                        state = state,
                                        velocity = velocity,
                                        tick = data.tick,
                                        gen = gen,
                                        transform = nt
                                    });
                                    recorded = true;
                                }
                            }
                        }

                        // Anything not recorded must not become an acked baseline on the sender —
                        // acks are packet-granular, so a NACK is the only per-entry signal.
                        if (!recorded)
                        {
                            if (identity is NetworkTransform missed)
                            {
                                bool controls = !asServer || missed.IsControlling(sender, false);
                                if (controls)
                                    missed.unreliableRecvHistory?.Invalidate(data.tick);
                                if (stream.sendsRepairs && !data.repair && !isAbsolute && dist > 0 && controls)
                                    RememberUnknown(stream, packet, bodyEnd, lastNid, false, gen, dist, packetOrder,
                                        data.tick, stream.baselineWaiting);
                                else
                                    SendNack(sender, lastNid, data.tick);
                            }
                            else if (asServer)
                            {
                                SendNack(sender, lastNid, data.tick);
                            }
                            else
                            {
                                // Not spawned here yet: reliable spawns can trail this stream. Keep the
                                // newest absolute (so the transform can take it once it exists) and
                                // the newest delta it misses.
                                RememberUnknown(stream, packet, bodyEnd, lastNid, isAbsolute, gen, dist, packetOrder,
                                    data.tick);
                            }
                        }

                        packet.SetBitPosition(bodyEnd);
                    }

                    CommitDecodedPacket(stream, data, decoded);
                    committed = true;
                }
                catch (System.Exception exception) when (exception is System.IndexOutOfRangeException or
                                                          System.ArgumentOutOfRangeException or
                                                          System.OverflowException)
                {
                    // A short or otherwise malformed packet is equivalent to packet loss. The finally
                    // block restores the receive window so a corrupt datagram cannot be acknowledged.
                }
                finally
                {
                    if (decoded != null)
                        ListPool<NTUnreliableEntry>.Destroy(decoded);

                    if (!committed)
                        stream.acks.window = window;
                }

                // Only sample the clock offset from packets that decoded cleanly — the
                // rollback above doesn't cover offset state, so a malformed packet must
                // not touch it.
                if (committed)
                    UpdateOffsetEstimate(stream, data.tick);

                if (committed && stream.acks.ShouldFlushAfterPacket())
                    SendStandaloneAck(sender, stream);
            }

            private static void CommitDecodedPacket(NTUnreliableRecvStream stream,
                in NetworkTransformUnreliableDelta data, List<NTUnreliableEntry> decoded)
            {
                if (data.patch)
                {
                    stream.hasPatches = true;
                    stream.lastPatchTick = data.tick;
                }

                if (data.repair)
                    stream.sendsRepairs = true;

                for (int i = 0; i < decoded.Count; i++)
                {
                    var entry = decoded[i];
                    var history = entry.transform.unreliableRecvHistory ??= new NTRecvHistory();
                    history.Store(entry.tick, entry.state, entry.velocity, entry.gen, data.patch);

                    if (data.patch && stream.pendingNacks.TryGetValue(entry.nid, out var nackTick) &&
                        nackTick == entry.tick)
                        stream.pendingNacks.Remove(entry.nid);
                }

                ref var slot = ref stream.ring[data.seq % NTUnreliable.RING_SIZE];
                slot = new NTUnreliableSlot { used = true, seq = data.seq };
                stream.acks.Commit(data.tick);
            }

            // NACKs are collected per sender and sent once per tick: a spawn burst can leave a
            // receiver missing thousands of transforms at once.
            private void SendNack(PlayerID sender, NetworkID nid, ushort tick)
            {
                var pending = GetStream(sender).pendingNacks;
                if (!pending.TryGetValue(nid, out var queued) || (short)(tick - queued) > 0)
                    pending[nid] = tick;
            }

            private void FlushNacks(PlayerID sender, NTUnreliableRecvStream stream)
            {
                if (stream.pendingNacks.Count == 0)
                    return;

                var ids = DisposableList<NetworkID>.Create(stream.pendingNacks.Count);
                var ticks = DisposableList<ushort>.Create(stream.pendingNacks.Count);
                foreach (var (id, tick) in stream.pendingNacks)
                {
                    ids.Add(id);
                    ticks.Add(tick);
                }
                stream.pendingNacks.Clear();

                // Reliable: the NACK is the only per-entry correction against packet-granular acks;
                // losing it while the ack lands wedges a resting object on a phantom baseline.
                var nack = new NetworkTransformUnreliableNack { scene = _module._scene, ids = ids, ticks = ticks };
                _module._broadcaster.Send(sender, nack, Channel.ReliableUnordered);
                ids.Dispose();
                ticks.Dispose();
            }

            private void SendStandaloneAck(PlayerID sender, NTUnreliableRecvStream stream)
            {
                using var _ = _flushAckMarker.Auto();

                var header = stream.acks.TakeHeader();
                var ack = new NetworkTransformUnreliableAck
                {
                    scene = _module._scene,
                    seq = header.seq,
                    ackBits = header.ackBits
                };
                _module._broadcaster.Send(sender, ack, Channel.Unreliable);
            }

            public void FlushAcks()
            {
                foreach (var (sender, stream) in _streams)
                {
                    FlushUnknownNacks(sender, stream);
                    FlushBaselineWaits(sender, stream);
                    FlushNacks(sender, stream);

                    if (!stream.acks.ShouldFlushAfterTick())
                        continue;

                    SendStandaloneAck(sender, stream);
                }
            }

            // A transform that never appears (despawned before it was spawned here) is forgotten
            // after this many flushes without news; the sender has stopped writing it by then.
            private const int UNKNOWN_IDLE_FLUSHES = 900;

            private const int UNKNOWN_KEPT_ENTRIES = 12;
            private const int UNKNOWN_KEPT_BITS = 16384;

            private static readonly System.Comparison<NTUnknownEntry> _unknownOrder = (a, b) =>
                a.tick == b.tick ? a.order.CompareTo(b.order) : (short)(a.tick - b.tick);

            private static void RememberUnknown(NTUnreliableRecvStream stream, BitPacker packet, int bodyEnd,
                NetworkID nid, bool isAbsolute, byte gen, int dist, long order, ushort tick,
                Dictionary<NetworkID, NTUnknownWait> waiting = null)
            {
                waiting ??= stream.unknownWaiting;
                if (!waiting.TryGetValue(nid, out var wait))
                {
                    wait = new NTUnknownWait();
                    waiting.Add(nid, wait);
                }

                wait.fresh = true;
                wait.idle = 0;

                var body = wait.body ??= BitPackerPool.Get();

                // An absolute supersedes everything before it; older entries are only kept while
                // there is no newer absolute to start the replay from.
                if (isAbsolute)
                {
                    wait.entries.Clear();
                    body.ResetPositionAndMode(false);
                }
                else if (body.positionInBits > UNKNOWN_KEPT_BITS)
                {
                    wait.entries.Clear();
                    body.ResetPositionAndMode(false);
                }
                else if (wait.entries.Count >= UNKNOWN_KEPT_ENTRIES)
                {
                    wait.entries.RemoveAt(0);
                }

                int start = body.positionInBits;
                for (int left = bodyEnd - packet.positionInBits; left > 0;)
                {
                    int n = left > 64 ? 64 : left;
                    body.WriteBits(packet.ReadBits((byte)n), (byte)n);
                    left -= n;
                }

                wait.entries.Add(new NTUnknownEntry
                {
                    tick = tick,
                    gen = gen,
                    order = order,
                    absolute = isAbsolute,
                    dist = dist,
                    start = start
                });
            }

            // Transforms that were not spawned yet when entries for them arrived. Once one exists, the
            // kept entries are replayed in tick order, as if they had arrived after the spawn; it is
            // NACKed only if the newest of them still cannot be recorded. Undecided in the tick the
            // entries arrived, since spawns are created after this flush.
            private void FlushUnknownNacks(PlayerID sender, NTUnreliableRecvStream stream)
            {
                var waiting = stream.unknownWaiting;
                if (waiting.Count == 0)
                    return;

                _unknownKeys.Clear();
                foreach (var key in waiting.Keys)
                    _unknownKeys.Add(key);

                for (int i = 0; i < _unknownKeys.Count; i++)
                {
                    var nid = _unknownKeys[i];
                    var wait = waiting[nid];

                    if (_module._factory.TryGetIdentity(_module._scene, nid, out var identity) && identity is NetworkTransform nt)
                    {
                        ReplayUnknown(sender, nid, nt, wait);
                        wait.body?.Dispose();
                        waiting.Remove(nid);
                        continue;
                    }

                    if (wait.fresh)
                    {
                        wait.fresh = false;
                        continue;
                    }

                    if (++wait.idle > UNKNOWN_IDLE_FLUSHES)
                    {
                        wait.body?.Dispose();
                        waiting.Remove(nid);
                    }
                }
            }

            // A shared anchor the receiver lost is resent once the sender sees the loss; deltas against it
            // wait for that repair for a few flushes and are replayed then, and only NACKed if it
            // never comes.
            private const int BASELINE_WAIT_FLUSHES = 8;

            private void FlushBaselineWaits(PlayerID sender, NTUnreliableRecvStream stream)
            {
                var waiting = stream.baselineWaiting;
                if (waiting.Count == 0)
                    return;

                _unknownKeys.Clear();
                foreach (var key in waiting.Keys)
                    _unknownKeys.Add(key);

                for (int i = 0; i < _unknownKeys.Count; i++)
                {
                    var nid = _unknownKeys[i];
                    var wait = waiting[nid];
                    var entries = wait.entries;

                    if (entries.Count == 0 || !_module._factory.TryGetIdentity(_module._scene, nid, out var identity) ||
                        identity is not NetworkTransform nt)
                    {
                        wait.body?.Dispose();
                        waiting.Remove(nid);
                        continue;
                    }

                    entries.Sort(_unknownOrder);
                    bool newestRecorded = false;
                    bool controls = !_module._asServer || nt.IsControlling(sender, false);
                    for (int e = 0; controls && e < entries.Count; e++)
                        newestRecorded = TryApplyLateEntry(nt, wait.body, entries[e]);

                    if (controls && !newestRecorded && ++wait.idle <= BASELINE_WAIT_FLUSHES)
                        continue;

                    var newest = entries[entries.Count - 1].tick;
                    if (!newestRecorded && !(nt.unreliableRecvHistory?.HasNewer(newest) ?? false))
                        SendNack(sender, nid, newest);

                    wait.body?.Dispose();
                    waiting.Remove(nid);
                }
            }

            private void ReplayUnknown(PlayerID sender, NetworkID nid, NetworkTransform nt, NTUnknownWait wait)
            {
                var entries = wait.entries;
                if (entries.Count == 0)
                    return;

                entries.Sort(_unknownOrder);

                bool newestRecorded = false;
                if (!_module._asServer || nt.IsControlling(sender, false))
                {
                    for (int e = 0; e < entries.Count; e++)
                        newestRecorded = TryApplyLateEntry(nt, wait.body, entries[e]);
                }

                if (!newestRecorded)
                    SendNack(sender, nid, entries[entries.Count - 1].tick);
            }

            private bool TryApplyLateEntry(NetworkTransform nt, BitPacker body, in NTUnknownEntry entry)
            {
                try
                {
                    body.ResetPositionAndMode(true);
                    body.SetBitPosition(entry.start);

                    NetworkTransformState state;
                    NetworkTransformVelocity velocity = default;
                    byte gen = entry.gen;
                    var history = nt.unreliableRecvHistory ??= new NTRecvHistory();

                    if (entry.absolute)
                    {
                        state = nt.ReadAbsoluteState(body);
                    }
                    else
                    {
                        if (entry.dist <= 0 || !history.TryGet((ushort)(entry.tick - entry.dist), out var baseline,
                                out var baseVel, out gen))
                            return false;

                        var predicted = NTUnreliable.GetDeltaPrediction(baseline, baseVel, entry.dist);
                        state = nt.ReadDeltaState(body, baseline, predicted);
                        velocity = NetworkTransformVelocity.Derive(baseline, state, entry.dist);
                    }

                    NetworkIdentity frameParent = null;
                    if (state.frame == NetworkTransformFrame.LocalIdentity)
                        _module._factory.TryGetIdentity(_module._scene, state.parentId, out frameParent);

                    if (!nt.TryApplyUnreliableState(state, gen, entry.order, entry.tick, frameParent, entry.absolute))
                        return false;

                    history.Store(entry.tick, state, velocity, gen);
                    return true;
                }
                catch (System.Exception exception) when (exception is System.IndexOutOfRangeException or
                                                          System.ArgumentOutOfRangeException or
                                                          System.OverflowException)
                {
                    return false;
                }
            }

            private void UpdateOffsetEstimate(NTUnreliableRecvStream stream, ushort senderTick)
            {
                var tickManager = _module._manager ? _module._manager.tickModule : null;
                if (tickManager == null)
                    return;

                stream.clock.Sample(tickManager.localTick, senderTick);
            }

            public void RenderAdaptiveStates(uint localTick)
            {
                foreach (var stream in _streams.Values)
                {
                    if (stream.clock.initialized && _vouchBucketTicks == 0)
                        _vouchBucketTicks = System.Math.Max(_module._manager.tickModule.tickRate, 16);
                    stream.clock.UpdateVouchedTick(localTick, _vouchBucketTicks);
                }

                ushort clientVouchedTick = 0;
                bool clientHasVouched = false;
                if (!_module._asServer && _streams.TryGetValue(PlayerID.Server, out var serverStream) &&
                    serverStream.clock.vouchedValid)
                {
                    clientVouchedTick = serverStream.clock.vouchedTick;
                    clientHasVouched = true;
                }

                for (var i = 0; i < _module._networkTransforms.Count; i++)
                {
                    var nt = _module._networkTransforms[i];
                    if (!_module.IsLive(nt) || !nt.needsAdaptiveRender)
                        continue;

                    ushort vouchedTick;
                    bool hasVouched;
                    if (_module._asServer)
                    {
                        var sender = nt.owner.GetValueOrDefault();
                        if (_streams.TryGetValue(sender, out var stream) && stream.clock.vouchedValid)
                        {
                            vouchedTick = stream.clock.vouchedTick;
                            hasVouched = true;
                        }
                        else
                        {
                            vouchedTick = 0;
                            hasVouched = false;
                        }
                    }
                    else
                    {
                        vouchedTick = clientVouchedTick;
                        hasVouched = clientHasVouched;
                    }

                    if (!nt.TryTickAdaptiveRender(localTick, vouchedTick, hasVouched, out var state))
                        continue;

                    NetworkIdentity frameParent = null;
                    if (state.frame == NetworkTransformFrame.LocalIdentity &&
                        (!_module._factory.TryGetIdentity(_module._scene, state.parentId, out frameParent) || !frameParent))
                        continue;

                    nt.ApplyAdaptiveSample(state, frameParent);
                }
            }
        }
    }
}
