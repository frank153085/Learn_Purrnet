using UnityEngine;

namespace PurrNet
{
    // One client connection owns its probe times and the sequence numbers they produce.
    [DontPack]
    internal struct ClientProbeSchedule
    {
        private const int DefaultPacketsPerSecond = 20;

        private PacketLossWindow _loss;
        private float _packetInterval;
        private float _lastPacket;
        private float _lastPing;

        public float connectedAt { get; private set; }

        public static ClientProbeSchedule Create() => new ClientProbeSchedule
        {
            _loss = PacketLossWindow.Create(),
            _packetInterval = 1f / DefaultPacketsPerSecond
        };

        public void SetTickRate(int tickRate)
        {
            int rate = tickRate < DefaultPacketsPerSecond
                ? Mathf.Max(5, tickRate / 2)
                : DefaultPacketsPerSecond;
            _packetInterval = 1f / rate;
        }

        public void Reset(float now)
        {
            connectedAt = now;
            _lastPacket = 0f;
            _lastPing = 0f;
            _loss.Reset();
        }

        public bool IsPingDue(float now, float interval) => now - _lastPing >= interval;
        public void RecordPingSent(float now) => _lastPing = now;

        public bool IsPacketDue(float now) => now - _lastPacket >= _packetInterval;

        public uint RecordPacketSent(float now)
        {
            _lastPacket = now;
            return _loss.RecordSent(now);
        }

        public void Acknowledge(uint sequence) => _loss.Acknowledge(sequence);
        public int CalculateLoss(float now, float smoothedPing) => _loss.Calculate(now, connectedAt, smoothedPing);
    }
}
