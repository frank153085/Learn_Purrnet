using System.Collections.Generic;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;

namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
        internal static bool HasPreferredPatch(NTUnreliableRecvStream stream, bool patch, ushort tick,
            NTRecvHistory history) =>
            !patch && stream.hasPatches && (short)(tick - stream.lastPatchTick) < NTUnreliable.MAX_BASELINE_AGE &&
            history != null && history.IsPatched(tick);

        internal static bool ShouldAwaitRepair(bool sendsRepairs, bool repair, in NTReceiveSample sample) =>
            sendsRepairs && !repair && !sample.absolute && sample.dist > 0;

        // A receive stream lives for one peer's stay in this scene. Keep its
        // sequence window, deferred entries and feedback on the same lifetime.
        private sealed class Receiver
        {
            private readonly NetworkTransformModule _module;
            private readonly Dictionary<PlayerID, NTUnreliableRecvStream> _streams = new();
            private readonly List<NetworkID> _unknownKeys = new();
            private int _vouchBucketTicks;
            private NTUnreliableRecvStream _flushing;
            private bool _streamsChanged;

            public Receiver(NetworkTransformModule module) => _module = module;

            public NTUnreliableRecvStream GetStream(PlayerID player)
            {
                if (!_streams.TryGetValue(player, out var stream))
                {
                    stream = new NTUnreliableRecvStream();
                    _streams.Add(player, stream);
                    _streamsChanged = true;
                }

                return stream;
            }

            public void Release(PlayerID player)
            {
                if (_streams.Remove(player, out var stream))
                    Retire(stream);
            }

            public void ReleaseAll()
            {
                foreach (var stream in _streams.Values)
                    Retire(stream);
                _streams.Clear();
            }

            private void Retire(NTUnreliableRecvStream stream)
            {
                stream.retired = true;
                _streamsChanged = true;
                NTUnreliable.Release(stream.ring);
                // A replay can call user code. Its BitPacker is borrowed until the flush exits.
                if (stream != _flushing)
                    ReleaseWaiting(stream);
            }

            private static void ReleaseWaiting(NTUnreliableRecvStream stream)
            {
                foreach (var wait in stream.unknownWaiting.Values)
                    wait.body?.Dispose();
                stream.unknownWaiting.Clear();
                foreach (var wait in stream.baselineWaiting.Values)
                    wait.body?.Dispose();
                stream.baselineWaiting.Clear();
            }

            public void AttachAck(PlayerID player, ref NetworkTransformUnreliableDelta delta)
            {
                if (_streams.TryGetValue(player, out var stream) && stream.acks.hasPending)
                    delta.ack = stream.acks.TakeHeader();
            }

            // Only the enclosing Decode owns the packet and the scratch list.
            private ref struct DecodeContext
            {
                public PlayerID sender;
                public bool asServer;
                public bool repair;
                public bool patch;
                public NTUnreliableRecvStream stream;
                public BitPacker packet;
                public List<NTUnreliableEntry> decoded;

                public readonly bool Controls(NetworkTransform nt) => !asServer || nt.IsControlling(sender, false);
            }

            public void Decode(PlayerID sender, NTUnreliableRecvStream stream,
                in NetworkTransformUnreliableDelta data, bool asServer)
            {
                using var decodeScope = _decodeUnreliableMarker.Auto();

                var window = stream.acks.window;

                if (stream.retired || !stream.acks.window.MarkReceived(data.seq, out var packetOrder))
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
                    if (!reader.TryReadCount(out int ntCount) || stream.retired)
                        return;

                    // Live and deferred samples share the same tick, order and delta header.
                    var context = new DecodeContext
                    {
                        sender = sender, asServer = asServer, repair = data.repair, patch = data.patch,
                        stream = stream, packet = packet, decoded = decoded
                    };
                    var sample = new NTReceiveSample { tick = data.tick, order = packetOrder };
                    for (int i = 0; i < ntCount; i++)
                    {
                        if (!reader.TryReadHeader(out var nid, out int bodyEnd, out sample.absolute,
                                out sample.gen, out sample.dist))
                            return;

                        if (stream.retired || !DecodeEntry(context, nid, bodyEnd, ref sample))
                            return;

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

            // A missing sample can be acknowledged at packet level, but crossing the
            // declared entry boundary invalidates the entire packet.
            private bool DecodeEntry(in DecodeContext context, NetworkID nid, int bodyEnd, ref NTReceiveSample sample)
            {
                var stream = context.stream;
                bool found = _module._factory.TryGetIdentity(_module._scene, nid, out var identity);
                if (identity is not NetworkTransform nt)
                {
                    if (context.asServer)
                        SendNack(stream, nid, sample.tick);
                    else
                        RememberUnknown(stream.unknownWaiting, context.packet, bodyEnd, nid, sample);
                    return true;
                }

                if (found && HasPreferredPatch(stream, context.patch, sample.tick, nt.unreliableRecvHistory))
                    return true;

                if (found && context.Controls(nt))
                {
                    bool read = TryReadPose(nt, context.packet, ref sample, out var state, out var velocity);
                    if (stream.retired || context.packet.positionInBits > bodyEnd)
                        return false;

                    bool applied = read && TryApplyPose(nt, sample, state, context.repair);
                    if (stream.retired)
                        return false;
                    if (applied)
                    {
                        context.decoded.Add(new NTUnreliableEntry
                        {
                            nid = nid, state = state, velocity = velocity,
                            tick = sample.tick, gen = sample.gen, transform = nt
                        });
                        return true;
                    }
                }

                // Applying a pose can call into game code. Recheck authority before
                // invalidating a baseline or retaining a delta for a later repair.
                bool controls = context.Controls(nt);
                if (controls)
                    nt.unreliableRecvHistory?.Invalidate(sample.tick);
                if (controls && ShouldAwaitRepair(stream.sendsRepairs, context.repair, sample))
                    RememberUnknown(stream.baselineWaiting, context.packet, bodyEnd, nid, sample);
                else
                    SendNack(stream, nid, sample.tick);
                return true;
            }

            private static bool TryReadPose(NetworkTransform nt, BitPacker body, ref NTReceiveSample sample,
                out NetworkTransformState state, out NetworkTransformVelocity velocity)
            {
                velocity = default;
                if (sample.absolute)
                {
                    state = nt.ReadAbsoluteState(body);
                    return true;
                }

                var history = nt.unreliableRecvHistory;
                int distance = sample.dist;
                if (distance <= 0 || history == null || !history.TryGet((ushort)(sample.tick - distance),
                        out var baseline, out var baseVel, out sample.gen))
                {
                    state = default;
                    return false;
                }

                var predicted = NTUnreliable.GetDeltaPrediction(baseline, baseVel, distance);
                state = nt.ReadDeltaState(body, baseline, predicted);
                velocity = NetworkTransformVelocity.Derive(baseline, state, distance);
                return true;
            }

            private bool TryApplyPose(NetworkTransform nt, in NTReceiveSample sample, in NetworkTransformState state,
                bool repair)
            {
                NetworkIdentity frameParent = null;
                if (state.frame == NetworkTransformFrame.LocalIdentity)
                    _module._factory.TryGetIdentity(_module._scene, state.parentId, out frameParent);

                return repair || nt.TryApplyUnreliableState(state, sample.gen, sample.order, sample.tick, frameParent,
                    sample.absolute);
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
            private static void SendNack(NTUnreliableRecvStream stream, NetworkID nid, ushort tick)
            {
                var pending = stream.pendingNacks;
                if (!pending.TryGetValue(nid, out var queued) || (short)(tick - queued) > 0)
                {
                    pending[nid] = tick;
                    stream.nackQueuedSinceSnapshot = true;
                }
            }

            private void FlushNacks(PlayerID sender, NTUnreliableRecvStream stream)
            {
                if (stream.pendingNacks.Count == 0)
                    return;

                using var ids = DisposableList<NetworkID>.Create(stream.pendingNacks.Count);
                using var ticks = DisposableList<ushort>.Create(stream.pendingNacks.Count);
                var idList = ids.list;
                var tickList = ticks.list;
                foreach (var (id, tick) in stream.pendingNacks)
                {
                    idList.Add(id);
                    tickList.Add(tick);
                }

                // Reliable: the NACK is the only per-entry correction against packet-granular acks;
                // losing it while the ack lands wedges a resting object on a phantom baseline.
                var nack = new NetworkTransformUnreliableNack { scene = _module._scene, ids = ids, ticks = ticks };
                stream.nackQueuedSinceSnapshot = false;
                _module._broadcaster.Send(sender, nack, Channel.ReliableUnordered);

                // Removing repaired entries during Send only shrinks this snapshot.
                // Only a new NACK from a synchronous callback needs per-entry checks.
                if (!stream.nackQueuedSinceSnapshot)
                {
                    stream.pendingNacks.Clear();
                    return;
                }

                for (int i = 0; i < idList.Count; i++)
                {
                    var id = idList[i];
                    if (stream.pendingNacks.TryGetValue(id, out var tick) && tick == tickList[i])
                        stream.pendingNacks.Remove(id);
                }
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
                try
                {
                    _module._broadcaster.Send(sender, ack, Channel.Unreliable);
                }
                catch
                {
                    if (!stream.retired)
                        stream.acks.RetryAfterFailure(header);
                    throw;
                }
            }

            public void FlushAcks()
            {
                if (_flushing != null)
                    return;

                _streamsChanged = false;
                foreach (var (sender, stream) in _streams)
                {
                    _flushing = stream;
                    try
                    {
                        FlushUnknownNacks(sender, stream);
                        if (stream.retired) return;
                        FlushBaselineWaits(sender, stream);
                        if (stream.retired) return;
                        FlushNacks(sender, stream);
                        if (stream.retired) return;
                        if (stream.acks.ShouldFlushAfterTick())
                            SendStandaloneAck(sender, stream);
                    }
                    finally
                    {
                        _flushing = null;
                        if (stream.retired)
                            ReleaseWaiting(stream);
                    }

                    // Another player may have joined or left in a callback. Finish this
                    // player's work but never advance an invalidated enumerator.
                    if (_streamsChanged) return;
                }
            }

            // A transform that never appears (despawned before it was spawned here) is forgotten
            // after this many flushes without news; the sender has stopped writing it by then.
            private const int UNKNOWN_IDLE_FLUSHES = 900;

            private const int UNKNOWN_KEPT_ENTRIES = 12;
            private const int UNKNOWN_KEPT_BITS = 16384;

            private static readonly System.Comparison<NTReceiveSample> _unknownOrder = (a, b) =>
                a.tick == b.tick ? a.order.CompareTo(b.order) : (short)(a.tick - b.tick);

            private static void RememberUnknown(Dictionary<NetworkID, NTUnknownWait> waiting, BitPacker packet,
                int bodyEnd, NetworkID nid, NTReceiveSample sample)
            {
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
                if (sample.absolute)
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

                sample.start = start;
                wait.entries.Add(sample);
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
                        ReplayUnknown(sender, stream, nid, nt, wait);
                        if (stream.retired) return;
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
                    {
                        newestRecorded = TryApplyLateEntry(stream, nt, wait.body, entries[e]);
                        if (stream.retired) return;
                    }

                    if (controls && !newestRecorded && ++wait.idle <= BASELINE_WAIT_FLUSHES)
                        continue;

                    var newest = entries[entries.Count - 1].tick;
                    if (!newestRecorded && !(nt.unreliableRecvHistory?.HasNewer(newest) ?? false))
                        SendNack(stream, nid, newest);

                    wait.body?.Dispose();
                    waiting.Remove(nid);
                }
            }

            private void ReplayUnknown(PlayerID sender, NTUnreliableRecvStream stream, NetworkID nid, NetworkTransform nt, NTUnknownWait wait)
            {
                var entries = wait.entries;
                if (entries.Count == 0)
                    return;

                entries.Sort(_unknownOrder);

                bool newestRecorded = false;
                if (!_module._asServer || nt.IsControlling(sender, false))
                {
                    for (int e = 0; e < entries.Count; e++)
                    {
                        newestRecorded = TryApplyLateEntry(stream, nt, wait.body, entries[e]);
                        if (stream.retired) return;
                    }
                }

                if (!newestRecorded)
                    SendNack(stream, nid, entries[entries.Count - 1].tick);
            }

            private bool TryApplyLateEntry(NTUnreliableRecvStream stream, NetworkTransform nt, BitPacker body,
                in NTReceiveSample entry)
            {
                try
                {
                    body.ResetPositionAndMode(true);
                    body.SetBitPosition(entry.start);

                    var history = nt.unreliableRecvHistory ??= new NTRecvHistory();
                    var sample = entry;
                    if (!TryReadPose(nt, body, ref sample, out var state, out var velocity) || stream.retired ||
                        !TryApplyPose(nt, sample, state, false) || stream.retired)
                        return false;

                    history.Store(sample.tick, state, velocity, sample.gen);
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

                for (var i = 0; i < _module._registry.Count; i++)
                {
                    var nt = _module._registry[i];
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
