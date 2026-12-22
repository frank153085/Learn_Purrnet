namespace PurrNet
{
    [DontPack]
    internal struct TrafficCounter
    {
        private float _totalDataReceived;
        private float _totalDataSent;
        private float _lastDataCheckTime;

        public void RecordReceived(int bytes) => _totalDataReceived += bytes;
        public void RecordSent(int bytes) => _totalDataSent += bytes;

        public bool IsDue(float now) => now - _lastDataCheckTime >= 1f;

        public void Sample(float now, out float download, out float upload)
        {
            download = _totalDataReceived / 1024f;
            upload = _totalDataSent / 1024f;
            _totalDataReceived = 0;
            _totalDataSent = 0;
            _lastDataCheckTime = now;
        }
    }
}
