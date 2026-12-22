using UnityEngine;

namespace PurrNet
{
    [DontPack]
    internal struct PacketLossWindow
    {
        private const int MAX_SEQUENCE_TRACKING = 256;
        private const float PACKET_LOSS_WINDOW = 5f;
        private const float MIN_INFLIGHT_GRACE = 0.5f;
        private const float PACKET_LOSS_WARMUP = 3f;

        private uint[] _seqIds;
        private float[] _seqSendTimes;
        private bool[] _seqAcked;
        private int _seqHead;
        private int _seqCount;
        private uint _packetSequence;

        public static PacketLossWindow Create() => new PacketLossWindow
        {
            _seqIds = new uint[MAX_SEQUENCE_TRACKING],
            _seqSendTimes = new float[MAX_SEQUENCE_TRACKING],
            _seqAcked = new bool[MAX_SEQUENCE_TRACKING]
        };

        public void Reset()
        {
            _seqHead = 0;
            _seqCount = 0;
            _packetSequence = 0;

            for (int i = 0; i < MAX_SEQUENCE_TRACKING; i++)
            {
                _seqSendTimes[i] = 0;
                _seqAcked[i] = false;
            }
        }

        public uint RecordSent(float now)
        {
            int idx = _seqHead;
            _seqIds[idx] = _packetSequence;
            _seqSendTimes[idx] = now;
            _seqAcked[idx] = false;
            _seqHead = (_seqHead + 1) % MAX_SEQUENCE_TRACKING;
            if (_seqCount < MAX_SEQUENCE_TRACKING)
                _seqCount++;

            return _packetSequence++;
        }

        public void Acknowledge(uint sequenceId)
        {
            for (int i = 0; i < _seqCount; i++)
            {
                if (_seqIds[i] == sequenceId)
                {
                    _seqAcked[i] = true;
                    break;
                }
            }
        }

        public int Calculate(float now, float connectionTime, float smoothedPing)
        {
            float gracePeriod = Mathf.Max(MIN_INFLIGHT_GRACE, (smoothedPing / 1000f) * 3f);
            float graceThreshold = now - gracePeriod;
            float windowStart = now - PACKET_LOSS_WINDOW;

            if (now - connectionTime < PACKET_LOSS_WARMUP)
                return 0;

            int totalSettled = 0;
            int totalLost = 0;

            for (int i = 0; i < _seqCount; i++)
            {
                float sendTime = _seqSendTimes[i];

                if (sendTime < windowStart || sendTime > graceThreshold)
                    continue;

                totalSettled++;
                if (!_seqAcked[i])
                    totalLost++;
            }

            return totalSettled > 0 ? Mathf.Clamp(totalLost * 100 / totalSettled, 0, 100) : 0;
        }
    }
}
