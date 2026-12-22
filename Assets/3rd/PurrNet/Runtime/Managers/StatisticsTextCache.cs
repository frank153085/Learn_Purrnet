using UnityEngine;

namespace PurrNet
{
    [DontPack]
    internal struct StatisticsTextCache
    {
        private struct IntegerLabel
        {
            public int value;
            public string text;

            public IntegerLabel(string text)
            {
                value = -1;
                this.text = text;
            }
        }

        private struct UsageLabel
        {
            public float value;
            public string text;

            public UsageLabel(string text)
            {
                value = -1f;
                this.text = text;
            }
        }

        private char[] _charBuffer;
        private IntegerLabel _ping, _jitter, _packetLoss;
        private UsageLabel _upload, _download;
        private IntegerLabel _maxFps, _avgFps, _minFps;
        private (int min, int avg, int max) _lastServerStats;
        private bool _dirtyServerStats;
        private string _version, _versionText;

        public string ping => _ping.text;
        public string jitter => _jitter.text;
        public string packetLoss => _packetLoss.text;
        public string upload => _upload.text;
        public string download => _download.text;
        public string maxFps => _maxFps.text;
        public string avgFps => _avgFps.text;
        public string minFps => _minFps.text;

        public static StatisticsTextCache Create() => new StatisticsTextCache
        {
            _charBuffer = new char[64],
            _ping = new IntegerLabel("Ping: 0ms"),
            _jitter = new IntegerLabel("Jitter: 0ms"),
            _packetLoss = new IntegerLabel("Packet Loss: 0%"),
            _upload = new UsageLabel("Upload: 0.000KB/s"),
            _download = new UsageLabel("Download: 0.000KB/s"),
            _avgFps = new IntegerLabel("Avg FPS: 0"),
            _maxFps = new IntegerLabel("Max FPS: 0"),
            _minFps = new IntegerLabel("Min FPS: 0")
        };

        public void ResetSamples()
        {
            _ping.value = _jitter.value = _packetLoss.value = -1;
            _upload.value = _download.value = -1f;
        }

        public void ResetFrameRate()
        {
            // Keep the current labels and any packet still waiting for a draw.
            _maxFps.value = _avgFps.value = _minFps.value = -1;
        }

        public void SetFrameRate(int average, int maximum, int minimum)
        {
            _lastServerStats.avg = average;
            _lastServerStats.max = maximum;
            _lastServerStats.min = minimum;
            _dirtyServerStats = true;
        }

        public string GetVersion(string version)
        {
            if (_versionText == null || _version != version)
            {
                _version = version;
                _versionText = "Version: " + version;
            }

            return _versionText;
        }

        public void Update(int ping, int jitter, int packetLoss, float upload, float download)
        {
            UpdateInteger(ref _ping, "Ping: ", ping, "ms");
            UpdateInteger(ref _jitter, "Jitter: ", jitter, "ms");
            UpdateInteger(ref _packetLoss, "Packet Loss: ", packetLoss, "%");
            UpdateUsage(ref _upload, "Upload: ", upload);
            UpdateUsage(ref _download, "Download: ", download);

            if (!_dirtyServerStats)
                return;

            _dirtyServerStats = false;
            UpdateInteger(ref _maxFps, "Max FPS: ", _lastServerStats.max, "");
            UpdateInteger(ref _avgFps, "Avg FPS: ", _lastServerStats.avg, "");
            UpdateInteger(ref _minFps, "Min FPS: ", _lastServerStats.min, "");
        }

        private void UpdateInteger(ref IntegerLabel label, string prefix, int value, string suffix)
        {
            if (label.value == value)
                return;

            label.value = value;
            label.text = FormatStat(prefix, value, suffix);
        }

        private void UpdateUsage(ref UsageLabel label, string prefix, float value)
        {
            if (Mathf.Approximately(value, label.value))
                return;

            label.value = value;
            label.text = FormatStatFloat(prefix, value, "KB/s");
        }

        private string FormatStat(string prefix, int value, string suffix)
        {
            int pos = 0;

            for (int i = 0; i < prefix.Length; i++)
                _charBuffer[pos++] = prefix[i];

            pos = WriteInt(_charBuffer, pos, value);

            for (int i = 0; i < suffix.Length; i++)
                _charBuffer[pos++] = suffix[i];

            return new string(_charBuffer, 0, pos);
        }

        private string FormatStatFloat(string prefix, float value, string suffix)
        {
            int pos = 0;

            for (int i = 0; i < prefix.Length; i++)
                _charBuffer[pos++] = prefix[i];

            int intPart = (int)value;
            int fracPart = Mathf.Abs((int)((value - intPart) * 1000));

            pos = WriteInt(_charBuffer, pos, intPart);
            _charBuffer[pos++] = '.';

            if (fracPart < 100) _charBuffer[pos++] = '0';
            if (fracPart < 10) _charBuffer[pos++] = '0';
            pos = WriteInt(_charBuffer, pos, fracPart);

            for (int i = 0; i < suffix.Length; i++)
                _charBuffer[pos++] = suffix[i];

            return new string(_charBuffer, 0, pos);
        }

        private static int WriteInt(char[] buffer, int pos, int value)
        {
            if (value < 0)
            {
                buffer[pos++] = '-';
                value = -value;
            }

            if (value == 0)
            {
                buffer[pos++] = '0';
                return pos;
            }

            int start = pos;
            while (value > 0)
            {
                buffer[pos++] = (char)('0' + value % 10);
                value /= 10;
            }

            for (int i = start, j = pos - 1; i < j; i++, j--)
                (buffer[i], buffer[j]) = (buffer[j], buffer[i]);

            return pos;
        }
    }
}
