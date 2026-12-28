using System.Collections.Generic;

namespace PurrNet.Modules
{
    internal sealed class NTLastAdaptiveWrite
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

        // Holding a sample must never detach its history from another peer. The caller
        // only needs a writable record for advances, never for a hold or same-tick retry.
        internal enum Step { Hold, Advance, Refresh, Early, Break }

        internal bool settled => restConfirmed && redundancy == 0;

        internal Step Plan(NetworkTransform nt, ushort now, in NTBaselineSlot baseline, bool acked, bool force,
            int spacing, byte breakRedundancy)
        {
            int elapsed = (short)(now - tick);
            bool resting = revision == nt.capturedRevision;
            if (elapsed < 1 || (resting && !restConfirmed) || elapsed >= spacing)
                return Step.Advance;
            if (!nt.CanSkipCached(this, now, nt.capturedState))
                return redundancy == 0 && elapsed > breakRedundancy ? Step.Break : Step.Early;

            int interval = refreshInterval >= 2 && refreshInterval < spacing ? refreshInterval : spacing;
            if (((uint)now + (uint)nt.registration.id.GetHashCode()) % (uint)interval == 0)
                return Step.Refresh;

            bool anchorDue = NTUnreliable.IsAnchorTick(now) &&
                (!acked || resting || (short)(now - baseline.tick) >= NTUnreliable.ANCHOR_REFRESH_AGE);
            return CanHold(force, anchorDue, elapsed) ? Step.Hold : Step.Advance;
        }

        internal bool CanHold(bool force, bool anchorDue, int elapsed) =>
            !force && !anchorDue && (redundancy == 0 || elapsed < NTUnreliable.REDUNDANCY_INTERVAL);

        internal void Start(NetworkTransform nt, ushort now, bool absolute)
        {
            tick = now;
            state = nt.capturedState;
            revision = nt.capturedRevision;
            hasPrev = hasPrevPrev = false;
            restConfirmed = absolute;
            redundancy = refreshInterval = 0;
        }

        internal void Advance(NetworkTransform nt, ushort now, Step step, int spacing, byte breakRedundancy)
        {
            if (step == Step.Early || step == Step.Break)
            {
                int observed = (short)(now - tick) - 1;
                refreshInterval = (byte)(observed < 2 ? 2 : observed > spacing ? spacing : observed);
            }
            else if (step == Step.Refresh && refreshInterval >= 2 && refreshInterval < spacing)
                refreshInterval++;

            prevPrevTick = prevTick;
            prevPrevState = prevState;
            hasPrevPrev = hasPrev;
            prevTick = tick;
            prevState = state;
            hasPrev = true;

            bool resting = revision == nt.capturedRevision;
            if (step == Step.Break || (resting && !restConfirmed))
                redundancy = breakRedundancy;
            else if (redundancy > 0)
                redundancy--;

            restConfirmed = resting;
            tick = now;
            state = nt.capturedState;
            revision = nt.capturedRevision;
        }
    }
}
