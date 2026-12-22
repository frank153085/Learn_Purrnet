using UnityEngine;

namespace PurrNet
{
    [DontPack]
    internal struct ServerFrameRateWindow
    {
        private const float SEND_INTERVAL = 1f;
        private const float STATS_HISTORY_TIME = 2.5f;
        private const int MAX_FPS_SAMPLES = 256;

        private float[] _fpsTimes;
        private float[] _fpsValues;
        private int _fpsHead;
        private int _fpsCount;

        private float _lastStatsSendTime;

        public static ServerFrameRateWindow Create() => new ServerFrameRateWindow
        {
            _fpsTimes = new float[MAX_FPS_SAMPLES],
            _fpsValues = new float[MAX_FPS_SAMPLES]
        };

        public void Reset()
        {
            // Clearing the history does not restart the server's send interval.
            _fpsHead = 0;
            _fpsCount = 0;

            for (int i = 0; i < MAX_FPS_SAMPLES; i++)
            {
                _fpsTimes[i] = 0;
                _fpsValues[i] = 0;
            }
        }

        public bool TrySample(float now, float fps, out int average, out int maximum, out int minimum)
        {
            average = maximum = minimum = 0;
            _fpsTimes[_fpsHead] = now;
            _fpsValues[_fpsHead] = fps;
            _fpsHead = (_fpsHead + 1) % MAX_FPS_SAMPLES;
            if (_fpsCount < MAX_FPS_SAMPLES)
                _fpsCount++;

            if (now - _lastStatsSendTime < SEND_INTERVAL || _fpsCount == 0)
                return false;

            _lastStatsSendTime = now;

            float cutoff = now - STATS_HISTORY_TIME;
            float sum = 0f;
            float min = float.MaxValue;
            float max = float.MinValue;
            int validCount = 0;

            for (int i = 0; i < _fpsCount; i++)
            {
                if (_fpsTimes[i] >= cutoff)
                {
                    float val = _fpsValues[i];
                    sum += val;
                    if (val < min) min = val;
                    if (val > max) max = val;
                    validCount++;
                }
            }

            if (validCount == 0)
                return false;

            average = Mathf.RoundToInt(sum / validCount);
            maximum = Mathf.RoundToInt(max);
            minimum = Mathf.RoundToInt(min);
            return true;
        }
    }
}
