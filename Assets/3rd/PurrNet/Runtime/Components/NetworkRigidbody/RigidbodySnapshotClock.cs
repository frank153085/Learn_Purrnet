using System;

namespace PurrNet
{
    // Receiver timebase. Unlike server restamping, a large offset change here
    // moves the entire buffered timeline to keep capture intervals intact.
    [DontPack]
    internal struct RigidbodySnapshotClock
    {
        private double _offset;
        public bool hasOffset { get; private set; }

        public void Reset() => hasOffset = false;

        public double MapToLocalTimeline(double senderTime, double now, out double adjustment)
        {
            adjustment = 0;
            if (senderTime <= 0)
                return now;

            bool hadOffset = hasOffset;
            double previous = _offset;
            double sample = now - senderTime;

            if (!hadOffset || Math.Abs(sample - _offset) > 0.5)
            {
                _offset = sample;
                hasOffset = true;
            }
            else if (sample < _offset)
            {
                _offset = sample;
            }
            else
            {
                _offset += (sample - _offset) * 0.02;
            }

            if (hadOffset && _offset != previous)
                adjustment = _offset - previous;

            return senderTime + _offset;
        }
    }
}
