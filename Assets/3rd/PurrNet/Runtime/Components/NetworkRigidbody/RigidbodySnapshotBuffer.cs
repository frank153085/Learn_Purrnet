using System;
using System.Runtime.CompilerServices;
using Unity.Mathematics;
using UnityEngine;

namespace PurrNet
{
    internal struct TimestampedSnapshot
    {
        public double time;
        /// <summary>Position in the parent-local, absolute or world frame indicated by positionFrame.</summary>
        public double3 position;
        public RigidbodyPositionFrame positionFrame;
        public Quaternion rotation;
        public Vector3 linearVelocity;
        public Vector3 angularVelocity;
        public Transform parent;
    }

    // Owned by one receiver. Logical index zero is the oldest live snapshot.
    [DontPack]
    internal struct RigidbodySnapshotBuffer
    {
        public const int Capacity = 32;

        private TimestampedSnapshot[] _entries;
        private int _head;
        private int _count;
        private RigidbodySnapshotClock _clock;
        public int count => _count;

        public static RigidbodySnapshotBuffer Create() =>
            new RigidbodySnapshotBuffer { _entries = new TimestampedSnapshot[Capacity] };

        public ref readonly TimestampedSnapshot this[int index]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => ref _entries[(_head - _count + index + Capacity) % Capacity];
        }

        public void Clear()
        {
            _head = 0;
            _count = 0;
            _clock.Reset();
        }

        public void DiscardThrough(int index)
        {
            _count -= index + 1;
            if (_count == 0)
                Clear();
        }

        // An unstamped sender uses arrival time, which cannot be rebased with sender time.
        public bool StartsNewTimeline(double senderTime, double now, float interpolationDelay)
        {
            if (_count == 0)
                return false;

            double maxGap = Math.Max(0.5, interpolationDelay * 4.0);
            return now - _entries[(_head - 1 + Capacity) % Capacity].time > maxGap ||
                   (senderTime > 0) != _clock.hasOffset;
        }

        public double MapToLocalTimeline(double senderTime, double now)
        {
            double time = _clock.MapToLocalTimeline(senderTime, now, out double adjustment);
            int head = _head;
            int length = _count;
            var entries = _entries;
            if (adjustment != 0)
            {
                // Rebase oldest to newest before clamping. Handle the wrapped part
                // first so neither loop needs a modulo for each timestamp.
                int first = head - length;
                if (first < 0)
                {
                    for (int i = first + Capacity; i < Capacity; i++)
                        entries[i].time += adjustment;
                    first = 0;
                }
                for (int i = first; i < head; i++)
                    entries[i].time += adjustment;
            }

            if (length > 0)
            {
                double lastTime = entries[(head - 1 + Capacity) % Capacity].time;
                if (time <= lastTime)
                    time = lastTime + 0.0001;
            }

            return time;
        }

        public void Push(in TimestampedSnapshot snapshot)
        {
            _entries[_head] = snapshot;
            _head = (_head + 1) % Capacity;
            if (_count < Capacity)
                _count++;
        }
    }
}
