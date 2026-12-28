using PurrNet.Packing;

namespace PurrNet.Modules
{
    [DontPack]
    internal struct NTEntryPlan
    {
        public NTUnreliableGeneration generation;
        public NetworkTransformVelocity velocity;
        public BitPacker body;
        // Only deltas have a positive distance. Absolute entries leave the
        // previous distance intact for the next delta in the packet.
        public int distance;
        public readonly int bodyBits => body.positionInBits;

        // Schedule before testing MTU. Retrying in a fresh packet reuses both the
        // history and the encoded body, but never the packet's framing state.
        public static NTWriteResult Prepare(NetworkTransform nt, NTUnreliableSendStream stream,
            ushort tick, out NTEntryPlan plan, bool force = false)
        {
            plan = default;
            int index = nt.registration.GetIndex(stream.asServer);
            ref readonly var baseline = ref stream.slots.baselines[index];
            var generation = stream.GenerationFor(nt);
            bool acked = baseline.has && baseline.genEpoch == generation.epoch;
            var result = stream.slots.Schedule(nt, index, tick, acked, force);
            if (result != NTWriteResult.Written)
                return result;

            var cache = nt.unreliableEncodeCache ??= new NTEncodeCache();
            cache.BeginTick(tick);
            int distance = acked ? (short)(tick - baseline.tick) : 0;
            if (distance > 0 && distance < NTUnreliable.MAX_BASELINE_AGE && nt.CanDeltaAgainst(baseline.state))
            {
                plan.distance = distance;
                plan.generation = new NTUnreliableGeneration { gen = baseline.gen, epoch = baseline.genEpoch };
                plan.body = cache.GetDelta(nt, in baseline, distance, out plan.velocity);
            }
            else
            {
                plan.generation = generation;
                plan.body = cache.GetAbsolute(nt);
                if (nt.hasSyncStrategy)
                    stream.slots.ResetAbsolute(nt, index, tick);
            }
            return NTWriteResult.Written;
        }
    }

    internal sealed class NTEncodeCache
    {
        private struct Slot
        {
            public ushort baselineTick;
            public NetworkTransformVelocity baselineVelocity;
            public NetworkTransformVelocity derivedVelocity;
            public BitPacker bits;
        }

        private readonly Slot[] _slots = new Slot[3];
        private int _slotCount;
        private int _lastClaimed;
        private BitPacker _absolute;
        private bool _absoluteValid;
        private int _cachedTick = -1;

        public void BeginTick(ushort tick)
        {
            if (_cachedTick == tick)
                return;

            _cachedTick = tick;
            _slotCount = 0;
            _absoluteValid = false;
        }

        public BitPacker GetDelta(NetworkTransform nt, in NTBaselineSlot baseline, int distance,
            out NetworkTransformVelocity velocity)
        {
            if (TryGetDelta(baseline.tick, baseline.velocity, out var bits, out velocity))
                return bits;

            var predicted = NTUnreliable.GetDeltaPrediction(baseline.state, baseline.velocity, distance);
            bits = ClaimDeltaSlot(baseline.tick, baseline.velocity);
            nt.WriteDeltaState(bits, baseline.state, predicted);
            velocity = NetworkTransformVelocity.Derive(baseline.state, nt.capturedState, distance);
            CompleteDeltaSlot(velocity);
            return bits;
        }

        public bool TryGetDelta(ushort baselineTick, in NetworkTransformVelocity baselineVelocity,
            out BitPacker bits, out NetworkTransformVelocity derivedVelocity)
        {
            for (int i = 0; i < _slotCount; i++)
            {
                ref var slot = ref _slots[i];
                if (slot.baselineTick != baselineTick || !VelocityEquals(slot.baselineVelocity, baselineVelocity))
                    continue;

                bits = slot.bits;
                derivedVelocity = slot.derivedVelocity;
                return true;
            }

            bits = null;
            derivedVelocity = default;
            return false;
        }

        public BitPacker ClaimDeltaSlot(ushort baselineTick, in NetworkTransformVelocity baselineVelocity)
        {
            _lastClaimed = _slotCount < _slots.Length ? _slotCount++ : _slots.Length - 1;
            ref var slot = ref _slots[_lastClaimed];
            slot.baselineTick = baselineTick;
            slot.baselineVelocity = baselineVelocity;
            slot.bits ??= BitPackerPool.Get();
            slot.bits.ResetPositionAndMode(false);
            return slot.bits;
        }

        public void CompleteDeltaSlot(in NetworkTransformVelocity derivedVelocity)
        {
            _slots[_lastClaimed].derivedVelocity = derivedVelocity;
        }

        public BitPacker GetAbsolute(NetworkTransform nt)
        {
            if (!_absoluteValid)
            {
                _absolute ??= BitPackerPool.Get();
                _absolute.ResetPositionAndMode(false);
                nt.WriteAbsoluteState(_absolute);
                _absoluteValid = true;
            }

            return _absolute;
        }

        public void Dispose()
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i].bits?.Dispose();
                _slots[i].bits = null;
            }

            _absolute?.Dispose();
            _absolute = null;
            _slotCount = 0;
            _absoluteValid = false;
            _cachedTick = -1;
        }

        internal static bool VelocityEquals(in NetworkTransformVelocity a, in NetworkTransformVelocity b)
        {
            return a.posX == b.posX && a.posY == b.posY && a.posZ == b.posZ &&
                   a.rotX == b.rotX && a.rotY == b.rotY && a.rotZ == b.rotZ && a.rotW == b.rotW &&
                   a.scaleX == b.scaleX && a.scaleY == b.scaleY && a.scaleZ == b.scaleZ;
        }
    }
}
