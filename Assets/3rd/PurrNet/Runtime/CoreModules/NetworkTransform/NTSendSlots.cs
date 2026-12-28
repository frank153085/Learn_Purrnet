using System;
using System.Collections.Generic;
using PurrNet.Packing;

namespace PurrNet.Modules
{
    // Indexed by the role's registration slot. Arrays stay contiguous and share one capacity.
    [DontPack]
    internal struct NTSendSlots
    {
        public NTBaselineSlot[] baselines;
        public bool[] pendingByIndex;
        public bool[] ackCompleted;
        private NTLastAdaptiveWrite[] _adaptive;
        public ReadOnlySpan<NTLastAdaptiveWrite> adaptiveByIndex => _adaptive;
        // Only the shared stream tracks the state before its latest adoption.
        public NTBaselineSlot[] prevBaselines;
        // Peers own individual slots until they converge with the shared stream.
        private bool[] _overridden;
        private List<int> _overrides;

        public int overrideCapacity => _overridden.Length;
        public int overrideCount => _overrides.Count;
        public int OverrideAt(int position) => _overrides[position];

        public static NTSendSlots Create() => new()
        {
            baselines = Array.Empty<NTBaselineSlot>(),
            pendingByIndex = Array.Empty<bool>(),
            ackCompleted = Array.Empty<bool>(),
            _adaptive = Array.Empty<NTLastAdaptiveWrite>(),
            _overridden = Array.Empty<bool>(),
            _overrides = new List<int>()
        };

        public void TrackPrevious() => prevBaselines ??= new NTBaselineSlot[baselines.Length];

        public void EnsureCapacity(int count)
        {
            if (baselines.Length >= count)
                return;

            int size = Math.Max(count, Math.Max(16, baselines.Length * 2));
            Array.Resize(ref baselines, size);
            Array.Resize(ref pendingByIndex, size);
            Array.Resize(ref ackCompleted, size);
            Array.Resize(ref _adaptive, size);
            Array.Resize(ref _overridden, size);
            if (prevBaselines != null)
                Array.Resize(ref prevBaselines, size);
        }

        public void SetAdaptiveAt(int index, NTLastAdaptiveWrite value)
        {
            var current = _adaptive[index];
            if (ReferenceEquals(current, value))
                return;

            if (value != null)
                value.refs++;
            _adaptive[index] = value;
            NTLastAdaptiveWrite.Release(current);
        }

        // All copy-on-write and reference accounting belongs to this slot.
        private NTLastAdaptiveWrite Writable(int index)
        {
            var current = _adaptive[index];
            if (current is { refs: 1 })
                return current;

            var owned = NTLastAdaptiveWrite.Rent();
            if (current != null)
                owned.CopyFrom(current);
            SetAdaptiveAt(index, owned);
            return owned;
        }

        public bool IsSettled(int index, bool adaptive) =>
            !adaptive || _adaptive[index] == null || _adaptive[index].settled;

        public NTWriteResult Schedule(NetworkTransform nt, int index, ushort now, bool acked, bool force)
        {
            ref readonly var baseline = ref baselines[index];
            // Age alone must not wake a stationary transform whose last revision is confirmed.
            if (!force && acked && baseline.revision == nt.capturedRevision && IsSettled(index, nt.hasSyncStrategy))
                return NTWriteResult.SkipAcked;
            if (!nt.hasSyncStrategy)
                return NTWriteResult.Written;

            var last = _adaptive[index];
            if (last == null)
            {
                Writable(index).Start(nt, now, false);
                return NTWriteResult.Written;
            }
            if (last.tick == now)
                return NTWriteResult.Written;

            int spacing = nt.adaptiveSendSpacing;
            byte redundancy = nt.activeStrategy?.breakRedundancy ?? NTUnreliable.BREAK_REDUNDANCY;
            var step = last.Plan(nt, now, in baseline, acked, force, spacing, redundancy);
            if (step == NTLastAdaptiveWrite.Step.Hold)
                return NTWriteResult.Hold;

            Writable(index).Advance(nt, now, step, spacing, redundancy);
            return NTWriteResult.Written;
        }

        // An absolute establishes fresh history even on a same-tick retry.
        public void ResetAbsolute(NetworkTransform nt, int index, ushort now) =>
            Writable(index).Start(nt, now, true);

        public void ReleaseAdaptive()
        {
            for (int i = 0; i < _adaptive.Length; i++)
                SetAdaptiveAt(i, null);
        }

        // Once established, a baseline only moves on an anchor. Packet order breaks
        // ties within one tick; a reset floor also rejects the tick of the reset.
        public bool TryAdopt(int index, in NTUnreliableEntry entry, uint order, bool anchor)
        {
            ref var current = ref baselines[index];
            if (current.has && (!anchor || (short)(entry.tick - current.tick) < 0 ||
                                (entry.tick == current.tick && order <= current.order)))
                return false;
            if (current.hasFloor && (short)(entry.tick - current.floorTick) <= 0)
                return false;

            if (prevBaselines != null)
                prevBaselines[index] = current;

            current.has = true;
            current.hasFloor = false;
            current.state = entry.state;
            current.velocity = entry.velocity;
            current.tick = entry.tick;
            current.gen = entry.gen;
            current.genEpoch = entry.genEpoch;
            current.revision = entry.revision;
            current.order = order;
            return true;
        }

        public NTBaselineSlot BeforeLoss(int index, ushort lostTick)
        {
            ref readonly var current = ref baselines[index];
            if (!current.has)
                return default;
            if (current.tick == lostTick)
                return prevBaselines[index];
            return (short)(current.tick - lostTick) < 0 ? current : default;
        }

        public bool MatchesShared(int index, in NTSendSlots shared)
        {
            if (pendingByIndex[index] && !shared.pendingByIndex[index])
                return false;

            ref readonly var local = ref baselines[index];
            ref readonly var other = ref shared.baselines[index];
            return local.has && other.has && local.tick == other.tick && local.gen == other.gen &&
                   local.genEpoch == other.genEpoch && local.revision == other.revision &&
                   NTEncodeCache.VelocityEquals(local.velocity, other.velocity) && local.state.Equals(other.state);
        }

        public void ForgetBaseline(int index)
        {
            if (index >= baselines.Length)
                return;

            baselines[index] = default;
            if (prevBaselines != null)
                prevBaselines[index] = default;
            SetAdaptiveAt(index, null);
        }

        public bool IsOverridden(int index) => (uint)index < (uint)_overridden.Length && _overridden[index];

        public void BeginOverride(int index, NTLastAdaptiveWrite sharedWrite)
        {
            if (_overridden[index])
                return;

            _overridden[index] = true;
            _overrides.Add(index);
            SetAdaptiveAt(index, sharedWrite);
        }

        public bool RemoveOverride(int index)
        {
            if (!IsOverridden(index))
                return false;

            int position = _overrides.IndexOf(index);
            if (position < 0)
                return false;

            RemoveOverrideAt(position);
            return true;
        }

        public void RemoveOverrideAt(int position)
        {
            _overridden[_overrides[position]] = false;
            int last = _overrides.Count - 1;
            _overrides[position] = _overrides[last];
            _overrides.RemoveAt(last);
        }

        public void ResetPeerMembership()
        {
            Array.Clear(pendingByIndex, 0, pendingByIndex.Length);
            Array.Clear(_overridden, 0, _overridden.Length);
            _overrides.Clear();
        }
    }
}
