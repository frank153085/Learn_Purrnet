using System;
using System.Runtime.CompilerServices;
using PurrNet.Transports;

namespace PurrNet.Modules
{
    // Kept inline in RPCModule so a local delivery that re-enters the module sees the same flags.
    [DontPack]
    internal struct RPCDispatch
    {
        public RPCBatch regular { get; private set; }
        private RPCBatch _immediate;
        private bool _pendingSend;
        public bool receivingImmediate { get; private set; }

        public bool hasPending =>
            (regular != null && regular.hasPending) || (_immediate != null && _immediate.hasPending);

        public void Bind(RPCBatch ordinary, RPCBatch immediate)
        {
            regular = ordinary;
            _immediate = immediate;
        }

        public void RouteLocally(Func<PlayerID, bool> isLocal, RPCBatch.LocalBatchDelivery deliver)
        {
            regular.isLocalClient = _immediate.isLocalClient = isLocal;
            regular.deliverLocally = _immediate.deliverLocally = deliver;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RPCBatch Select(Channel channel, bool immediate) =>
            immediate && channel == Channel.Unreliable ? _immediate : regular;

        public void ReceiveImmediate(PlayerID player, ImmediateRPCBatchPacket packet, bool asServer)
        {
            receivingImmediate = true;
            try
            {
                _immediate.ProcessReceivedBatch(player, packet.count, packet.data, asServer);
            }
            finally
            {
                receivingImmediate = false;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Flush()
        {
            regular.Flush();
            if (!_immediate.hasPending)
                return;

            _pendingSend = true;
            _immediate.Flush();
        }

        public void MarkImmediateContentPending() => _pendingSend = true;

        public bool FlushImmediate()
        {
            // Consume the old request first. A send callback can request another flush.
            bool flushed = _pendingSend;
            _pendingSend = false;
            if (_immediate != null && _immediate.hasPending)
            {
                _immediate.Flush();
                flushed = true;
            }

            return flushed;
        }

        public void Clear()
        {
            regular.Clear();
            _immediate.Clear();
            _pendingSend = false;
        }

        public void Dispose()
        {
            regular.Dispose();
            _immediate.Dispose();
            _pendingSend = false;
        }
    }
}
