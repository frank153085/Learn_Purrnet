using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using PurrNet.Modules;
using UnityEngine;

namespace PurrNet
{
    // Sender samples are indexed by their exact tick, including idle ticks. A missed tick
    // must not resolve to a stale sample from the same slot in an earlier lap.
    internal struct NetworkTransformCaptureHistory
    {
        public const int Capacity = 32;

        private NetworkTransformState[] _states;
        // -1 marks an unused slot. Both 0 and 65535 are valid wire ticks.
        private int[] _ticks;

        private void Rent()
        {
            _states = ArrayPool<NetworkTransformState>.Shared.Rent(Capacity);
            _ticks = ArrayPool<int>.Shared.Rent(Capacity);
            Array.Fill(_ticks, -1, 0, Capacity);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Record(ushort tick, in NetworkTransformState state)
        {
            if (_states == null)
                Rent();

            int slot = tick % Capacity;
            _states[slot] = state;
            _ticks[slot] = tick;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet(ushort tick, out NetworkTransformState state)
        {
            int slot = tick % Capacity;
            if (_ticks != null && _ticks[slot] == tick)
            {
                state = _states[slot];
                return true;
            }

            state = default;
            return false;
        }

        public bool IsChordInterpolable(in NetworkTransformState from, ushort fromTick, ushort currentTick,
            in NetworkTransformState current, NetworkTransformSyncStrategy strategy)
        {
            int gap = (short)(currentTick - fromTick);
            if (gap <= 1)
                return true;

            if (!current.SameFrame(from))
                return false;

            var chord = NetworkTransformVelocity.Derive(from, current, gap);
            int shift = strategy?.toleranceVelocityShift ?? 2;
            long cap = strategy?.toleranceCapMultiplier ?? 64;

            for (int step = 1; step < gap; step++)
            {
                if (!TryGet((ushort)(fromTick + step), out var actual))
                    return false;

                if (!actual.SameFrame(from))
                    return false;

                var expected = NetworkTransformVelocity.Predict(from, chord, step);
                if (!NTUnreliable.PredictionMatches(expected, actual, chord, shift, cap,
                        Mathf.Min(step, gap - step)))
                    return false;
            }

            return true;
        }

        public void Release()
        {
            if (_states == null)
                return;

            ArrayPool<NetworkTransformState>.Shared.Return(_states);
            ArrayPool<int>.Shared.Return(_ticks);
            this = default;
        }
    }
}
