namespace PurrNet.Modules
{
    // Each peer has one receive window. Only a fully decoded packet advances
    // the flush cadence. A reverse-direction ACK is independent of this window.
    [DontPack]
    internal struct NTReceiveAcks
    {
        [DontPack]
        public struct Window
        {
            public bool initialized;
            public ushort latestSeq;
            public long latestOrder;
            public uint ackBits;
            public bool dirty;

            public bool MarkReceived(ushort seq, out long packetOrder)
            {
                if (!initialized)
                {
                    initialized = true;
                    latestSeq = seq;
                    latestOrder = 0;
                    ackBits = 0;
                    packetOrder = 0;
                    return true;
                }

                var diff = (short)(seq - latestSeq);

                switch (diff)
                {
                    case > 0:
                    {
                        ackBits = diff switch
                        {
                            >= 33 => 0,
                            32 => 1u << 31,
                            _ => (ackBits << diff) | (1u << (diff - 1))
                        };

                        latestOrder += diff;
                        latestSeq = seq;
                        packetOrder = latestOrder;
                        return true;
                    }
                    case 0:
                        packetOrder = latestOrder;
                        return false;
                }

                int d = -diff;
                if (d > 32)
                {
                    packetOrder = latestOrder - d;
                    return false;
                }

                uint mask = 1u << (d - 1);
                if ((ackBits & mask) != 0)
                {
                    packetOrder = latestOrder - d;
                    return false;
                }

                ackBits |= mask;
                packetOrder = latestOrder - d;
                return true;
            }
        }

        public Window window;
        public byte packetsSinceAck;
        private bool _anchorUnacked;
        private byte _delayTicks;

        public void Commit(ushort tick)
        {
            window.dirty = true;
            packetsSinceAck++;
            if (NTUnreliable.IsAnchorTick(tick))
                _anchorUnacked = true;
        }

        // Guard the selective ACK window mid-tick. Lower volume streams can
        // wait until the end of the tick so peers adopt anchors together.
        public bool ShouldFlushAfterPacket() =>
            window.dirty && packetsSinceAck >= NTUnreliable.ACK_WINDOW / 2;

        public bool ShouldFlushAfterTick()
        {
            if (!window.dirty)
                return false;

            _delayTicks++;
            return _anchorUnacked || packetsSinceAck >= NTUnreliable.ACK_PACKET_THRESHOLD ||
                   _delayTicks >= NTUnreliable.ACK_INTERVAL_TICKS;
        }

        public bool hasPending => window.initialized && window.dirty;

        // A piggybacked ACK consumes the same pending work as a standalone one.
        public NetworkTransformUnreliableAckHeader TakeHeader()
        {
            window.dirty = false;
            _anchorUnacked = false;
            _delayTicks = 0;
            packetsSinceAck = 0;
            return new NetworkTransformUnreliableAckHeader { seq = window.latestSeq, ackBits = window.ackBits };
        }

        public void RetryAfterFailure(in NetworkTransformUnreliableAckHeader failed)
        {
            // Keep any packets received during Send. If a nested send has already
            // consumed that newer window, there is nothing left to acknowledge.
            if (!window.dirty && (window.latestSeq != failed.seq || window.ackBits != failed.ackBits))
                return;

            window.dirty = true;
            _delayTicks = NTUnreliable.ACK_INTERVAL_TICKS - 1;
        }
    }
}
