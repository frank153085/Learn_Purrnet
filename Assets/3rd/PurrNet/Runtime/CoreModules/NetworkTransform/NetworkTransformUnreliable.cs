using System;
using System.Collections.Generic;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;

namespace PurrNet.Modules
{
    /// <summary>
    /// Legacy NetworkTransform packet retained for source and binary compatibility.
    /// The built-in NetworkTransform module now uses the acknowledged unreliable stream below.
    /// </summary>
    public struct NetworkTransformDelta : IPackedAuto
    {
        public SceneID scene;
        public readonly ByteData packet;

        public NetworkTransformDelta(SceneID context, BitPacker packer)
        {
            scene = context;
            packet = packer.ToByteData();
        }
    }

    internal struct NetworkTransformUnreliableDelta : IPacked
    {
        public SceneID scene;
        public ushort seq;
        public ushort tick;
        public NetworkTransformUnreliableAckHeader? ack;
        public bool patch;
        public bool repair;
        public ByteData packet;

        public NetworkTransformUnreliableDelta(SceneID context, ushort seq, ushort tick, BitPacker packer)
        {
            scene = context;
            this.seq = seq;
            this.tick = tick;
            ack = null;
            patch = false;
            repair = false;
            packet = packer.ToByteData();
        }

        public void Write(BitPacker packer)
        {
            Packer<SceneID>.Write(packer, scene);
            Packer<ushort>.Write(packer, seq);
            Packer<ushort>.Write(packer, tick);
            packer.WriteBit(ack.HasValue);
            if (ack.HasValue)
            {
                Packer<ushort>.Write(packer, ack.Value.seq);
                Packer<uint>.Write(packer, ack.Value.ackBits);
            }

            packer.WriteBit(patch);
            packer.WriteBit(repair);
            Packer<Size>.Write(packer, packet.length);
            int pad = (8 - ((packer.positionInBits + 3) & 7)) & 7;
            packer.WriteBits((ulong)pad, 3);
            if (pad > 0)
                packer.WriteBits(0, (byte)pad);
            packer.WriteBytes(packet.span);
        }

        public void Read(BitPacker packer)
        {
            Packer<SceneID>.Read(packer, ref scene);
            Packer<ushort>.Read(packer, ref seq);
            Packer<ushort>.Read(packer, ref tick);
            if (packer.ReadBit())
            {
                var header = new NetworkTransformUnreliableAckHeader();
                Packer<ushort>.Read(packer, ref header.seq);
                Packer<uint>.Read(packer, ref header.ackBits);
                ack = header;
            }
            else ack = null;

            patch = packer.ReadBit();
            repair = packer.ReadBit();
            Size length = default;
            Packer<Size>.Read(packer, ref length);
            int pad = (int)packer.ReadBits(3);
            if (pad > 0)
                packer.SkipBits(pad);

            if (length.value == 0)
            {
                packet = new ByteData(Array.Empty<byte>(), 0, 0);
                return;
            }

            int byteLength = DeserializationLimits.ValidateByteLength(packer, length.value);
            packet = packer.ReadByteDataViewOrCopy(byteLength);
        }
    }

    internal struct NetworkTransformUnreliableAckHeader : IPackedAuto
    {
        public ushort seq;
        public uint ackBits;
    }

    internal struct NetworkTransformUnreliableAck : IPackedAuto
    {
        public SceneID scene;
        public ushort seq;
        public uint ackBits;
    }

    // Every transform the receiver could not record this tick, sent once per tick.
    internal struct NetworkTransformUnreliableNack : IPackedAuto
    {
        public SceneID scene;
        public DisposableList<NetworkID> ids;
        public DisposableList<ushort> ticks;
    }

    internal struct NetworkTransformInitialState : IPackedAuto
    {
        public SceneID scene;
        public NetworkID id;
        public NetworkTransformState state;
        public byte gen;
    }

    internal struct NTUnreliableEntry
    {
        public NetworkID nid;
        public NetworkTransformState state;
        public NetworkTransformVelocity velocity;
        public ushort tick;
        public byte gen;
        // Send-side only: non-wrapping epoch behind the byte gen.
        public uint genEpoch;
        // Send-side only: revision of the captured state, used for a cheap unchanged check.
        public uint revision;
        // Send-side only: the transform that wrote this entry, so ack adoption skips the registry search.
        public NetworkTransform transform;
        // Send-side only: the transform's registration count when this entry was written.
        public uint life;
    }

    internal sealed class NTSharedEntries : List<NTUnreliableEntry>
    {
        public int refs;
        public bool hasAbsolute;

        private static readonly Stack<NTSharedEntries> _pool = new();

        public static NTSharedEntries Rent() => _pool.Count > 0 ? _pool.Pop() : new NTSharedEntries();

        public static void Retain(List<NTUnreliableEntry> entries)
        {
            if (entries is NTSharedEntries shared)
                shared.refs++;
        }

        public static void Release(List<NTUnreliableEntry> entries)
        {
            if (entries == null)
                return;

            if (entries is not NTSharedEntries shared)
            {
                ListPool<NTUnreliableEntry>.Destroy(entries);
                return;
            }

            if (--shared.refs > 0)
                return;

            shared.refs = 0;
            shared.hasAbsolute = false;
            shared.Clear();
            _pool.Push(shared);
        }
    }

    internal struct NTBaselineSlot
    {
        public bool has;
        public NetworkTransformState state;
        public NetworkTransformVelocity velocity;
        public ushort tick;
        public byte gen;
        public uint genEpoch;
        public uint revision;
        // Monotonic packet order — ushort seq wraps, so age math uses this instead.
        public uint order;
        // Set when the baseline was dropped (NACK, observer change): only entries sent after
        // floorTick may establish a new one, so a late ack cannot resurrect the dropped state.
        public bool hasFloor;
        public ushort floorTick;
    }

    internal enum NTWriteResult
    {
        Written,
        SkipAcked,
        Hold
    }

    internal class NTLastAdaptiveWrite
    {
        public ushort tick;
        public ushort prevTick;
        public ushort prevPrevTick;
        public uint revision;
        public NetworkTransformState state;
        public NetworkTransformState prevState;
        public NetworkTransformState prevPrevState;
        public byte refreshInterval;
        public bool hasPrev;
        public bool hasPrevPrev;
        public bool restConfirmed;
        public byte redundancy;
        public int refs;

        private static readonly Stack<NTLastAdaptiveWrite> _pool = new();

        public static NTLastAdaptiveWrite Rent() => _pool.Count > 0 ? _pool.Pop() : new NTLastAdaptiveWrite();

        public static void Release(NTLastAdaptiveWrite write)
        {
            if (write == null || --write.refs > 0)
                return;

            write.tick = 0;
            write.prevTick = 0;
            write.prevPrevTick = 0;
            write.revision = 0;
            write.state = default;
            write.prevState = default;
            write.prevPrevState = default;
            write.refreshInterval = 0;
            write.hasPrev = false;
            write.hasPrevPrev = false;
            write.restConfirmed = false;
            write.redundancy = 0;
            write.refs = 0;
            _pool.Push(write);
        }

        public bool ContentEquals(NTLastAdaptiveWrite other)
        {
            return tick == other.tick && prevTick == other.prevTick && prevPrevTick == other.prevPrevTick &&
                   revision == other.revision && refreshInterval == other.refreshInterval &&
                   hasPrev == other.hasPrev && hasPrevPrev == other.hasPrevPrev &&
                   restConfirmed == other.restConfirmed && redundancy == other.redundancy &&
                   state.Equals(other.state) && prevState.Equals(other.prevState) &&
                   prevPrevState.Equals(other.prevPrevState);
        }

        public void CopyFrom(NTLastAdaptiveWrite other)
        {
            tick = other.tick;
            prevTick = other.prevTick;
            prevPrevTick = other.prevPrevTick;
            revision = other.revision;
            state = other.state;
            prevState = other.prevState;
            prevPrevState = other.prevPrevState;
            refreshInterval = other.refreshInterval;
            hasPrev = other.hasPrev;
            hasPrevPrev = other.hasPrevPrev;
            restConfirmed = other.restConfirmed;
            redundancy = other.redundancy;
        }
    }

    internal struct NTUnreliableGeneration
    {
        public byte gen;
        public uint epoch;
    }

    internal struct NTUnreliableSlot
    {
        public bool used;
        public bool acked;
        public bool anchor;
        // Server fan-out: adopted at the common tick before its ack arrived.
        public bool optimistic;
        public ushort seq;
        public ushort tick;
        public uint order;
        public List<NTUnreliableEntry> entries;
        public bool patch;
    }

    internal class NTUnreliableSendStream
    {
        public bool asServer;
        public NTDeliveryHistory delivery = NTDeliveryHistory.Create();
        public long budgetBits;
        // Sorted by NetworkID. Once initialized, only transforms with an unacknowledged
        // revision remain here, avoiding a full visible-transform scan every tick.
        public bool pendingInitialized;
        public readonly List<NetworkTransform> pending = new();
        public NTSendSlots slots = NTSendSlots.Create();

        public NTLastAdaptiveWrite GetAdaptive(NetworkTransform nt)
        {
            int index = nt.registration.GetIndex(asServer);
            return index >= 0 && index < slots.adaptiveByIndex.Length ? slots.adaptiveByIndex[index] : null;
        }

        public void SetAdaptive(NetworkTransform nt, NTLastAdaptiveWrite value)
        {
            int index = nt.registration.GetIndex(asServer);
            if (index >= 0 && index < slots.adaptiveByIndex.Length)
                slots.SetAdaptiveAt(index, value);
        }

        public bool IsPending(NetworkTransform nt)
        {
            int index = nt.registration.GetIndex(asServer);
            return index >= 0 && index < slots.pendingByIndex.Length && slots.pendingByIndex[index];
        }

        public void SetPending(NetworkTransform nt, bool value)
        {
            int index = nt.registration.GetIndex(asServer);
            if (index >= 0 && index < slots.pendingByIndex.Length)
                slots.pendingByIndex[index] = value;
        }

        // A targeted reliable reset advances the NetworkTransform's global generation, while
        // unaffected peers remain on their existing wire generation until the next global reset.
        public readonly Dictionary<NetworkID, NTUnreliableGeneration> generationOverrides = new();

        // Follower state (see NetworkTransformModule): while leader is set, this stream's
        // per-transform arrays are stale and the leader's are authoritative.
        private readonly List<NTUnreliableSendStream> _followers = new();
        public NTUnreliableSendStream leader { get; private set; }
        public Followers followers => new(_followers);

        // Keep both sides of a relationship together. The view retains List's struct enumerator.
        [DontPack]
        public readonly struct Followers
        {
            private readonly List<NTUnreliableSendStream> _items;

            internal Followers(List<NTUnreliableSendStream> items) => _items = items;

            public int Count => _items.Count;
            public NTUnreliableSendStream this[int index] => _items[index];
            public List<NTUnreliableSendStream>.Enumerator GetEnumerator() => _items.GetEnumerator();
        }

        public void Follow(NTUnreliableSendStream next)
        {
            leader = next;
            next._followers.Add(this);
        }

        public void StopFollowing()
        {
            leader._followers.Remove(this);
            leader = null;
        }

        public void HandOffFollowers(NTUnreliableSendStream heir)
        {
            for (int i = _followers.Count - 1; i >= 0; i--)
                _followers[i].Follow(heir);
            _followers.Clear();
        }

        public ushort followRetryTick;
        public ushort lastSendTick;
        public bool hasSent;
        // This tick's packets, as indices into the module's share records.
        public readonly List<int> tickPackets = new();
        // Transforms invalidated since the last send pass (followers and leaders with followers).
        public readonly List<NetworkID> tickInvalidations = new();
        public bool tickFresh;
        public bool tickMixed;
        public bool tickShareable;
        public NTUnreliableSendStream tickOrigin;
    }

    internal struct NTReceiveSample
    {
        public ushort tick;
        public byte gen;
        public long order;
        public bool absolute;
        public int dist;
        public int start;
        public int length;

        // The receive window expands the packet sequence into a signed order,
        // including packets that arrived before the first packet we saw.
        public readonly int CompareTo(in NTReceiveSample other) =>
            tick == other.tick ? order.CompareTo(other.order) : (short)(tick - other.tick);
    }

    internal sealed class NTUnknownWait
    {
        internal const int MAX_ENTRIES = 12;
        internal const int MAX_BITS = 16384;

        // Metadata stays in replay order. Payloads append in arrival order until
        // the physical buffer needs compaction. Only the first entry can be absolute.
        public readonly List<NTReceiveSample> entries = new();
        public BitPacker body;
        // Arrived since the last flush (spawns are created after it), and flushes without news.
        public bool fresh;
        public int idle;

        public void Remember(BitPacker packet, NTReceiveSample sample)
        {
            int index = entries.Count;
            while (index > 0 && sample.CompareTo(entries[index - 1]) < 0)
                --index;

            if (index == 0 && entries.Count > 0 && entries[0].absolute)
                return;

            // A late anchor replaces only its predecessors, never later deltas.
            if (sample.absolute && index > 0)
            {
                entries.RemoveRange(0, index);
                index = 0;
            }

            body ??= BitPackerPool.Get();
            if (entries.Count == 0)
                body.ResetPositionAndMode(false);
            else if (entries.Count >= MAX_ENTRIES || body.positionInBits + sample.length > MAX_BITS)
            {
                if (!MakeRoom(sample, ref index))
                    return;
            }

            sample.start = body.positionInBits;
            body.WriteBitsFrom(packet, packet.positionInBits, sample.length);
            entries.Insert(index, sample);
            fresh = true;
            idle = 0;
        }

        private bool MakeRoom(in NTReceiveSample sample, ref int index)
        {
            // Keep the anchor and the most recent deltas, regardless of arrival order.
            int bits = sample.length;
            foreach (var entry in entries)
                bits += entry.length;

            int firstDelta = entries[0].absolute ? 1 : 0;
            int remove = 0;
            while (entries.Count - remove >= MAX_ENTRIES || bits > MAX_BITS)
            {
                if (!sample.absolute && firstDelta + remove >= index)
                    return false;
                bits -= entries[firstDelta + remove].length;
                ++remove;
            }

            entries.RemoveRange(firstDelta, remove);
            if (!sample.absolute)
                index -= remove;
            if (body.positionInBits + sample.length > MAX_BITS)
                Compact();
            return true;
        }

        private void Compact()
        {
            var previous = body;
            body = BitPackerPool.Get();
            for (int i = 0; i < entries.Count; ++i)
            {
                var entry = entries[i];
                int start = body.positionInBits;
                body.WriteBitsFrom(previous, entry.start, entry.length);
                entry.start = start;
                entries[i] = entry;
            }
            previous.Dispose();
        }
    }

    internal struct NTDeferredAnchor
    {
        public List<NTUnreliableEntry> entries;
        public bool patch;
        public List<NetworkID> excluded;
        public uint order;
        public ushort seq;
        public ushort tick;
        public bool repaired;
        // A peer's own copy of shared entries: its bytes, kept to resend the packet once if lost.
        public byte[] bytes;
        public int length;

        // A repair transfers the entries to a new anchor, but never these two rentals.
        public readonly void ReleasePayload(NTRepairCache repairs)
        {
            if (excluded != null)
                ListPool<NetworkID>.Destroy(excluded);
            repairs?.Return(bytes);
        }
    }

    // Receive-side baseline history, one state per sender tick. Entries name their baseline by
    // tick distance, so every peer that acknowledged the same tick decodes the same bytes.
    internal sealed class NTRecvHistory
    {
        private readonly ushort[] _ticks = new ushort[NTUnreliable.MAX_BASELINE_AGE];
        private readonly bool[] _valid = new bool[NTUnreliable.MAX_BASELINE_AGE];
        private readonly NetworkTransformState[] _states = new NetworkTransformState[NTUnreliable.MAX_BASELINE_AGE];
        private readonly NetworkTransformVelocity[] _velocities = new NetworkTransformVelocity[NTUnreliable.MAX_BASELINE_AGE];
        private readonly byte[] _gens = new byte[NTUnreliable.MAX_BASELINE_AGE];
        private readonly bool[] _patched = new bool[NTUnreliable.MAX_BASELINE_AGE];

        // The sender adopts a patch entry over the shared packet's copy of the same tick.
        public void Store(ushort tick, in NetworkTransformState state, in NetworkTransformVelocity velocity, byte gen,
            bool patched = false)
        {
            int i = tick % NTUnreliable.MAX_BASELINE_AGE;
            if (!patched && IsPatched(tick))
                return;

            _ticks[i] = tick;
            _valid[i] = true;
            _states[i] = state;
            _velocities[i] = velocity;
            _gens[i] = gen;
            _patched[i] = patched;
        }

        public bool IsPatched(ushort tick)
        {
            int i = tick % NTUnreliable.MAX_BASELINE_AGE;
            return _valid[i] && _patched[i] && _ticks[i] == tick;
        }

        public void Invalidate(ushort tick)
        {
            int i = tick % NTUnreliable.MAX_BASELINE_AGE;
            if (_ticks[i] == tick && !_patched[i])
                _valid[i] = false;
        }

        public bool TryGet(ushort tick, out NetworkTransformState state, out NetworkTransformVelocity velocity,
            out byte gen)
        {
            int i = tick % NTUnreliable.MAX_BASELINE_AGE;
            if (!_valid[i] || _ticks[i] != tick)
            {
                state = default;
                velocity = default;
                gen = default;
                return false;
            }

            state = _states[i];
            velocity = _velocities[i];
            gen = _gens[i];
            return true;
        }

        public bool HasNewer(ushort tick)
        {
            for (int i = 0; i < _valid.Length; i++)
            {
                if (_valid[i] && (short)(_ticks[i] - tick) > 0)
                    return true;
            }

            return false;
        }

        public void Clear()
        {
            System.Array.Clear(_valid, 0, _valid.Length);
        }
    }

    internal class NTUnreliableRecvStream
    {
        // A pose converter can synchronously leave and rejoin with the same player ID.
        public bool retired;
        public NTReceiveAcks acks;
        public NTReceiveClock clock = NTReceiveClock.Empty;
        public bool hasPatches;
        public ushort lastPatchTick;
        // Transforms that entries arrived for before they were spawned here.
        public readonly Dictionary<NetworkID, NTUnknownWait> unknownWaiting = new();
        // Transforms whose deltas name a baseline that a repair may still bring.
        public readonly Dictionary<NetworkID, NTUnknownWait> baselineWaiting = new();
        public bool sendsRepairs;
        // Transforms to NACK at the end of this tick.
        public readonly Dictionary<NetworkID, ushort> pendingNacks = new();
        public bool nackQueuedSinceSnapshot;
        public readonly NTUnreliableSlot[] ring = new NTUnreliableSlot[NTUnreliable.RING_SIZE];
    }

    internal static class NTUnreliable
    {
        public const int RING_SIZE = 1024;
        // Entries reference their baseline by sender tick distance (1..MAX_BASELINE_AGE - 1), and
        // receivers keep one state per tick for MAX_BASELINE_AGE ticks. Prediction has a smaller bound:
        // beyond it, rotation extrapolation can overflow NormalizedFloat's delta prefix budget, so
        // both peers deterministically encode against the raw baseline instead.
        public const int DISTANCE_BITS = 6;
        public const int MAX_BASELINE_AGE = 1 << DISTANCE_BITS;
        public const int MAX_PREDICTED_BASELINE_AGE = 48;
        // Low-volume streams do not need an application-level ACK every network tick. High-volume
        // streams flush before the 32-packet selective-ACK window can leave a permanent blind spot.
        public const int ACK_INTERVAL_TICKS = 4;
        public const int ACK_PACKET_THRESHOLD = 24;
        public const int ACK_WINDOW = 32;

        /// <summary>
        /// Packets sent on ticks that are a multiple of this become the only ones that move a
        /// peer's delta baseline forward once it has one. Every peer therefore converges on the
        /// same baseline packet for every transform, so the per-peer share keys match and one
        /// encode serves the whole audience instead of one encode per peer. Acks arrive at
        /// most one ack interval after an anchor, so this equals the ack cadence.
        /// </summary>
        public const int BASELINE_ANCHOR_TICKS = ACK_INTERVAL_TICKS;

        public static bool IsAnchorTick(ushort tick) => tick % BASELINE_ANCHOR_TICKS == 0;

        // Held adaptive transforms still write on an anchor once their baseline is this old, so it
        // keeps moving forward and stays well inside MAX_BASELINE_AGE.
        public const int ANCHOR_REFRESH_AGE = 16;

        public const int ADAPTIVE_MAX_BACKFILL = 34;
        public const int ADAPTIVE_POS_TOLERANCE = 2;
        public const int ADAPTIVE_ROT_TOLERANCE = 4;
        public const int ADAPTIVE_SCALE_TOLERANCE = 2;

        public const byte BREAK_REDUNDANCY = 2;
        public const int REDUNDANCY_INTERVAL = 2;
        public const int VOUCH_SLACK_TICKS = 1;

        public static NetworkTransformState GetDeltaPrediction(in NetworkTransformState baseline,
            in NetworkTransformVelocity velocity, int distance)
        {
            return distance <= MAX_PREDICTED_BASELINE_AGE
                ? NetworkTransformVelocity.Predict(baseline, velocity, distance)
                : baseline;
        }

        public static bool ShouldApplyOrder(bool hasApplied, long lastApplied, long incoming)
        {
            return !hasApplied || incoming > lastApplied;
        }

        private static long ScaledTolerance(long baseTolerance, long velocityComponent, int shift, long capMultiplier,
            int driftSteps)
        {
            long scaled = (Math.Abs(velocityComponent) >> (NetworkTransformVelocity.FRACTION_BITS + shift)) *
                          driftSteps;

            if (capMultiplier > 0)
            {
                long cap = baseTolerance * capMultiplier;
                if (scaled > cap)
                    scaled = cap;
            }

            return scaled > baseTolerance ? scaled : baseTolerance;
        }

        public static bool PredictionMatches(in NetworkTransformState predicted, in NetworkTransformState current,
            in NetworkTransformVelocity velocity, int toleranceShift, long toleranceCap, int driftSteps = 1)
        {
            if (driftSteps < 1)
                driftSteps = 1;

            var p = predicted.data;
            var c = current.data;

            if (p.absolutePosition.HasValue || c.absolutePosition.HasValue)
            {
                if (!p.absolutePosition.HasValue || !c.absolutePosition.HasValue)
                    return false;
                if (!p.absolutePosition.Value.Equals(c.absolutePosition.Value))
                    return false;
            }
            else
            {
                if (p.position.HasValue != c.position.HasValue)
                    return false;

                if (p.position.HasValue)
                {
                    var pp = p.position.Value;
                    var cp = c.position.Value;
                    if (Math.Abs(pp.x.rounded - (long)cp.x.rounded) > ScaledTolerance(ADAPTIVE_POS_TOLERANCE, velocity.posX, toleranceShift, toleranceCap, driftSteps) ||
                        Math.Abs(pp.y.rounded - (long)cp.y.rounded) > ScaledTolerance(ADAPTIVE_POS_TOLERANCE, velocity.posY, toleranceShift, toleranceCap, driftSteps) ||
                        Math.Abs(pp.z.rounded - (long)cp.z.rounded) > ScaledTolerance(ADAPTIVE_POS_TOLERANCE, velocity.posZ, toleranceShift, toleranceCap, driftSteps))
                        return false;
                }
            }

            if (Math.Abs(p.rotation.x.value - (long)c.rotation.x.value) > ScaledTolerance(ADAPTIVE_ROT_TOLERANCE, velocity.rotX, toleranceShift, toleranceCap, driftSteps) ||
                Math.Abs(p.rotation.y.value - (long)c.rotation.y.value) > ScaledTolerance(ADAPTIVE_ROT_TOLERANCE, velocity.rotY, toleranceShift, toleranceCap, driftSteps) ||
                Math.Abs(p.rotation.z.value - (long)c.rotation.z.value) > ScaledTolerance(ADAPTIVE_ROT_TOLERANCE, velocity.rotZ, toleranceShift, toleranceCap, driftSteps) ||
                Math.Abs(p.rotation.w.value - (long)c.rotation.w.value) > ScaledTolerance(ADAPTIVE_ROT_TOLERANCE, velocity.rotW, toleranceShift, toleranceCap, driftSteps))
                return false;

            if (Math.Abs(p.scale.x.rounded - (long)c.scale.x.rounded) > ScaledTolerance(ADAPTIVE_SCALE_TOLERANCE, velocity.scaleX, toleranceShift, toleranceCap, driftSteps) ||
                Math.Abs(p.scale.y.rounded - (long)c.scale.y.rounded) > ScaledTolerance(ADAPTIVE_SCALE_TOLERANCE, velocity.scaleY, toleranceShift, toleranceCap, driftSteps) ||
                Math.Abs(p.scale.z.rounded - (long)c.scale.z.rounded) > ScaledTolerance(ADAPTIVE_SCALE_TOLERANCE, velocity.scaleZ, toleranceShift, toleranceCap, driftSteps))
                return false;

            return true;
        }

        public static void Release(NTUnreliableSlot[] ring)
        {
            for (int i = 0; i < ring.Length; i++)
            {
                if (ring[i].entries != null)
                    NTSharedEntries.Release(ring[i].entries);
                ring[i] = default;
            }
        }
    }
}
