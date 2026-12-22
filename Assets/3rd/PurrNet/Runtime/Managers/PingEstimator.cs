using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace PurrNet
{
    [DontPack]
    internal struct PingEstimator
    {
        private const float PING_EMA_RISE_ALPHA = 0.15f;
        private const float PING_EMA_FALL_ALPHA = 0.1f;
        private const float JITTER_EMA_ALPHA = 0.0625f;
        private const float WARMUP_DURATION = 1.0f;

        private const int PING_WARMUP_SAMPLES = 5;
        private const float STALL_FRAME_SECONDS = 0.25f;

        private int[] _warmupSamples;
        private int[] _warmupScratch;
        private int _warmupWrites;
        private int _lastRawPing;
        private float _lastFrameRealtime;
        private float _lastStallRealtime;

        public float smoothedPing { get; private set; }
        public float smoothedJitter { get; private set; }

        public static PingEstimator Create() => new PingEstimator
        {
            _warmupSamples = new int[PING_WARMUP_SAMPLES],
            _warmupScratch = new int[PING_WARMUP_SAMPLES],
            _lastFrameRealtime = -1f,
            _lastStallRealtime = -1f
        };

        public void Reset()
        {
            // Frame stalls belong to the local process and survive a reconnect.
            smoothedPing = 0;
            smoothedJitter = 0;
            _warmupWrites = 0;
            _lastRawPing = 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void TrackFrame(float realtime)
        {
            if (_lastFrameRealtime >= 0f && realtime - _lastFrameRealtime >= STALL_FRAME_SECONDS)
                _lastStallRealtime = realtime;

            _lastFrameRealtime = realtime;
        }

        public bool CrossedStall(float sentAt) => _lastStallRealtime >= sentAt;

        public bool TryWarmUp(int currentPing, float connectionTime)
        {
            _warmupSamples[_warmupWrites % PING_WARMUP_SAMPLES] = currentPing;
            _warmupWrites++;

            if (_warmupWrites < PING_WARMUP_SAMPLES ||
                Time.unscaledTime - connectionTime < WARMUP_DURATION)
            {
                return false;
            }

            smoothedPing = MedianWarmupSample();
            _lastRawPing = Mathf.RoundToInt(smoothedPing);
            smoothedJitter = 0f;
            return true;
        }

        public void Sample(int currentPing)
        {
            int diff = Mathf.Abs(currentPing - _lastRawPing);
            smoothedJitter += JITTER_EMA_ALPHA * (diff - smoothedJitter);
            _lastRawPing = currentPing;

            float alpha = currentPing > smoothedPing ? PING_EMA_RISE_ALPHA : PING_EMA_FALL_ALPHA;
            smoothedPing = alpha * currentPing + (1f - alpha) * smoothedPing;
        }

        private int MedianWarmupSample()
        {
            Array.Copy(_warmupSamples, _warmupScratch, PING_WARMUP_SAMPLES);

            for (int i = 1; i < PING_WARMUP_SAMPLES; i++)
            {
                int value = _warmupScratch[i];
                int j = i - 1;

                while (j >= 0 && _warmupScratch[j] > value)
                {
                    _warmupScratch[j + 1] = _warmupScratch[j];
                    j--;
                }

                _warmupScratch[j + 1] = value;
            }

            return _warmupScratch[PING_WARMUP_SAMPLES / 2];
        }
    }
}
