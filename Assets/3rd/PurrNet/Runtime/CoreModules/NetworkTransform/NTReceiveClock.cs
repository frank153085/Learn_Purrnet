namespace PurrNet.Modules
{
    // Track the largest observed sender offset across two time buckets. During
    // silence, retain the last measured deviation until a fresh packet arrives.
    [DontPack]
    internal struct NTReceiveClock
    {
        private ushort _offsetRef;
        private short _devMaxA;
        private short _devMaxB;
        private uint _bucketStart;
        private short _frozenDevMax;
        private bool _hasFrozenDev;

        public static NTReceiveClock Empty => new NTReceiveClock
        {
            _devMaxA = short.MinValue,
            _devMaxB = short.MinValue
        };

        public bool initialized { get; private set; }
        public ushort vouchedTick { get; private set; }
        public bool vouchedValid { get; private set; }

        public void Sample(uint localTick, ushort senderTick)
        {
            ushort off = (ushort)((ushort)localTick - senderTick);

            if (!initialized)
            {
                initialized = true;
                _offsetRef = off;
                _devMaxA = 0;
                _devMaxB = short.MinValue;
                _bucketStart = localTick;
                return;
            }

            short dev = (short)(off - _offsetRef);
            if (_devMaxA == short.MinValue || dev > _devMaxA)
                _devMaxA = dev;
        }

        public void UpdateVouchedTick(uint localTick, int bucketTicks)
        {
            if (!initialized)
            {
                vouchedValid = false;
                return;
            }

            uint elapsed = localTick - _bucketStart;
            if (elapsed >= (uint)(bucketTicks * 2))
            {
                _devMaxA = short.MinValue;
                _devMaxB = short.MinValue;
                _bucketStart = localTick;
            }
            else if (elapsed >= (uint)bucketTicks)
            {
                _devMaxB = _devMaxA;
                _devMaxA = short.MinValue;
                _bucketStart += (uint)bucketTicks;
            }

            int devMax = _devMaxA == short.MinValue ? int.MinValue : _devMaxA;
            if (_devMaxB != short.MinValue && _devMaxB > devMax)
                devMax = _devMaxB;

            if (devMax == int.MinValue)
            {
                if (!_hasFrozenDev)
                {
                    vouchedValid = false;
                    return;
                }

                devMax = _frozenDevMax;
            }
            else
            {
                _frozenDevMax = (short)devMax;
                _hasFrozenDev = true;
            }

            vouchedTick = (ushort)((ushort)localTick -
                                    (ushort)(_offsetRef + devMax + NTUnreliable.VOUCH_SLACK_TICKS));
            vouchedValid = true;
        }
    }
}
