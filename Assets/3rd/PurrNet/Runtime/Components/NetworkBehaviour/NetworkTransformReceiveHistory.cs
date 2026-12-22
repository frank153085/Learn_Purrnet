using System.Buffers;

namespace PurrNet
{
    // Arrival order is significant. Sender ticks can skip and wrap at ushort.MaxValue.
    // Owned by one playback instance; never copy a live history with rented arrays.
    internal struct NetworkTransformReceiveHistory
    {
        private const int Capacity = 32;
        private NetworkTransformState[] _states;
        private ushort[] _ticks;
        private int _head;

        public int count { get; private set; }
        public ushort newestTick => _ticks[_head];

        public void Push(ushort tick, in NetworkTransformState state)
        {
            if (_states == null)
            {
                _states = ArrayPool<NetworkTransformState>.Shared.Rent(Capacity);
                _ticks = ArrayPool<ushort>.Shared.Rent(Capacity);
            }

            _head = (_head + 1) % Capacity;
            _states[_head] = state;
            _ticks[_head] = tick;
            if (count < Capacity)
                count++;
        }

        // Keep storage on a stream reset. Despawn returns it, potentially twice on a host.
        public void Clear() => count = 0;

        public void Release()
        {
            if (_states == null)
                return;

            ArrayPool<NetworkTransformState>.Shared.Return(_states);
            ArrayPool<ushort>.Shared.Return(_ticks);
            this = default;
        }

        private int IndexFromNewest(int back) => (_head - back + Capacity) % Capacity;

        public NetworkTransformState Sample(ushort tick, int spacing, NetworkTransformSyncStrategy strategy,
            in NetworkTransformState fallback)
        {
            if (count == 0)
                return fallback;

            int back = 0;
            while (back < count && (short)(_ticks[IndexFromNewest(back)] - tick) > 0)
                back++;

            if (back == count)
                return _states[IndexFromNewest(count - 1)];

            int lower = IndexFromNewest(back);
            if (back == 0)
                return _states[lower];

            int upper = IndexFromNewest(back - 1);
            int span = (short)(_ticks[upper] - _ticks[lower]);
            if (span == 0)
                return _states[lower];
            if (span < 0)
                return _states[upper];

            int into = (short)(tick - _ticks[lower]);
            bool hasPrevious = back + 1 < count;
            int previous = IndexFromNewest(back + 1);

            // Don't interpolate across a long pause or a change of reference frame.
            if (span > spacing || !_states[lower].SameFrame(_states[upper]))
            {
                if (!hasPrevious || !_states[previous].SameFrame(_states[lower]))
                    return _states[lower];

                int gap = (short)(_ticks[lower] - _ticks[previous]);
                if (gap < 1)
                    return _states[lower];

                var velocity = NetworkTransformVelocity.Derive(_states[previous], _states[lower], gap);
                int steps = span > spacing && into > spacing ? spacing : into;
                return NetworkTransformVelocity.Predict(_states[lower], velocity, steps);
            }

            float t = into / (float)span;
            if (hasPrevious && strategy != null &&
                strategy.TryReconstructState(_states[previous], _states[lower], _states[upper], t, out var shaped))
                return shaped;

            return NetworkTransformVelocity.Lerp(_states[lower], _states[upper], t);
        }

        public bool TryExtrapolate(int back, ushort tick, NetworkTransformSyncStrategy strategy,
            out NetworkTransformState result)
        {
            result = default;
            if (count < back + 3)
                return false;

            int latest = IndexFromNewest(back);
            int previous = IndexFromNewest(back + 1);
            int span = (short)(_ticks[latest] - _ticks[previous]);
            int ahead = (short)(tick - _ticks[latest]);
            if (span < 2 || ahead <= 0)
                return false;

            return strategy.TryReconstructState(_states[IndexFromNewest(back + 2)], _states[previous], _states[latest],
                (span + ahead) / (float)span, out result);
        }
    }
}
