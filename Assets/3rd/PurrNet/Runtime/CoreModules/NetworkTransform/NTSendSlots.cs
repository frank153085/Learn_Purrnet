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
        public NTLastAdaptiveWrite[] adaptiveByIndex;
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
            adaptiveByIndex = Array.Empty<NTLastAdaptiveWrite>(),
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
            Array.Resize(ref adaptiveByIndex, size);
            Array.Resize(ref _overridden, size);
            if (prevBaselines != null)
                Array.Resize(ref prevBaselines, size);
        }

        public void SetAdaptiveAt(int index, NTLastAdaptiveWrite value)
        {
            var current = adaptiveByIndex[index];
            if (ReferenceEquals(current, value))
                return;

            if (value != null)
                value.refs++;
            adaptiveByIndex[index] = value;
            NTLastAdaptiveWrite.Release(current);
        }

        public void ReleaseAdaptive()
        {
            for (int i = 0; i < adaptiveByIndex.Length; i++)
                SetAdaptiveAt(i, null);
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

        // Detaching a follower copies send state, never the leader's ACK scratch space.
        public void CopySendState(in NTSendSlots source)
        {
            int count = source.baselines.Length;
            EnsureCapacity(count);
            Array.Copy(source.baselines, baselines, count);
            Array.Copy(source.pendingByIndex, pendingByIndex, count);
            for (int i = count; i < baselines.Length; i++)
            {
                baselines[i] = default;
                pendingByIndex[i] = false;
            }

            for (int i = 0; i < adaptiveByIndex.Length; i++)
                SetAdaptiveAt(i, i < count ? source.adaptiveByIndex[i] : null);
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
