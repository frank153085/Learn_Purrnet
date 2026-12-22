using System.Runtime.CompilerServices;

namespace PurrNet
{
    // Source, relay and observer order have different lifetimes. Only despawn resets all three.
    [DontPack]
    internal struct RigidbodyStateOrdering
    {
        private uint _sourceSequence;
        private PlayerID? _clockSender;
        private double _clockOffset;
        private bool _hasClockOffset;

        private PlayerID? _authorityOwner;
        private bool _authorityInitialized;
        private uint _authorityEpoch;
        private uint _serverReceivedSequence;
        private bool _serverHasReceivedSequence;
        private uint _relaySequence;
        private RigidbodyStateData _latest;
        private bool _hasLatest;

        private uint _receivedEpoch;
        private uint _receivedSequence;
        private bool _hasReceivedOrder;

        public void Reset() => this = default;

        // Client initialization on a host must leave the server's latest state and epoch intact.
        public void ResetPeer()
        {
            _sourceSequence = 0;
            _receivedEpoch = 0;
            _receivedSequence = 0;
            _hasReceivedOrder = false;
            _clockOffset = 0;
            _hasClockOffset = false;
            _clockSender = null;
        }

        public void InitializeServer(PlayerID? connectedOwner)
        {
            EnsureEpoch();
            _authorityOwner = connectedOwner;
            _authorityInitialized = true;
            ResetRelay();
        }

        public bool TryBeginAuthority(PlayerID? connectedOwner)
        {
            if (_authorityInitialized && _authorityOwner == connectedOwner)
                return false;

            _authorityOwner = connectedOwner;
            _authorityInitialized = true;
            EnsureEpoch();
            _authorityEpoch = NetworkRigidbodySequenceMath.IncrementNonZero(_authorityEpoch);
            ResetRelay();
            return true;
        }

        private void EnsureEpoch()
        {
            if (_authorityEpoch == 0)
                _authorityEpoch = 1;
        }

        private void ResetRelay()
        {
            _serverReceivedSequence = 0;
            _serverHasReceivedSequence = false;
            _relaySequence = 0;
            _latest = default;
            _hasLatest = false;
        }

        // Re-acquiring authority must not let packets from an earlier stint overtake this controller.
        public uint NextSourceSequence()
        {
            _sourceSequence = NetworkRigidbodySequenceMath.IncrementNonZero(_sourceSequence);
            return _sourceSequence;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double ToServerClock(PlayerID sender, double senderTime, double serverNow)
        {
            if (_clockSender != sender)
            {
                _clockSender = sender;
                _hasClockOffset = false;
            }

            return NetworkRigidbodyClockMath.ToServerClock(senderTime, serverNow, ref _hasClockOffset, ref _clockOffset);
        }

        public void StampAnchor(ref RigidbodyStateData data)
        {
            EnsureEpoch();
            data.authorityEpoch = _authorityEpoch;
            data.sequence = 0;
        }

        public void CacheLatest(in RigidbodyStateData data)
        {
            _latest = data;
            _hasLatest = true;
        }

        public bool TryGetLatest(out RigidbodyStateData data)
        {
            data = _latest;
            return _hasLatest;
        }

        private bool TryAcceptSource(uint sequence, out uint epoch)
        {
            EnsureEpoch();
            epoch = _authorityEpoch;
            return NetworkRigidbodySequenceMath.TryAcceptSourceSequence(
                sequence, ref _serverHasReceivedSequence, ref _serverReceivedSequence);
        }

        private uint NextRelaySequence()
        {
            _relaySequence = NetworkRigidbodySequenceMath.IncrementNonZero(_relaySequence);
            return _relaySequence;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryRelay(ref RigidbodyStateData data)
        {
            if (!TryAcceptSource(data.sequence, out data.authorityEpoch))
                return false;

            data.sequence = NextRelaySequence();
            CacheLatest(in data);
            return true;
        }

        public void StampTeleport(ref RigidbodyTeleportData data)
        {
            // Teleports always relay, even if a later motion sample already advanced the source order.
            TryAcceptSource(data.sequence, out data.authorityEpoch);
            data.sequence = NextRelaySequence();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryAccept(uint epoch, uint sequence, out bool epochChanged)
        {
            return NetworkRigidbodySequenceMath.TryAccept(
                epoch, sequence, ref _hasReceivedOrder, ref _receivedEpoch, ref _receivedSequence, out epochChanged);
        }
    }

    internal static class NetworkRigidbodyClockMath
    {
        internal const double LATE_ARRIVAL_THRESHOLD = 0.5;
        internal const double DRIFT_RATE = 0.02;

        internal static double ToServerClock(double senderTime, double serverNow, ref bool hasOffset, ref double offset)
        {
            double sample = serverNow - senderTime;

            if (!hasOffset || sample < offset)
            {
                offset = sample;
                hasOffset = true;
            }
            else if (sample - offset <= LATE_ARRIVAL_THRESHOLD)
            {
                offset += (sample - offset) * DRIFT_RATE;
            }

            return senderTime + offset;
        }
    }

    internal static class NetworkRigidbodySequenceMath
    {
        internal static bool IsNewer(uint incoming, uint current)
        {
            return incoming != current && unchecked((int)(incoming - current)) > 0;
        }

        internal static bool TryAcceptSourceSequence(
            uint incoming,
            ref bool hasSequence,
            ref uint current)
        {
            if (incoming == 0)
                return false;

            if (hasSequence && !IsNewer(incoming, current))
                return false;

            current = incoming;
            hasSequence = true;
            return true;
        }

        internal static bool TryAccept(
            uint incomingEpoch,
            uint incomingSequence,
            ref bool hasOrder,
            ref uint currentEpoch,
            ref uint currentSequence,
            out bool epochChanged)
        {
            epochChanged = false;

            // Observer data must have passed through the server's canonical epoch stamp.
            if (incomingEpoch == 0)
                return false;

            if (!hasOrder)
            {
                currentEpoch = incomingEpoch;
                currentSequence = incomingSequence;
                hasOrder = true;
                return true;
            }

            if (incomingEpoch == currentEpoch)
            {
                if (!IsNewer(incomingSequence, currentSequence))
                    return false;

                currentSequence = incomingSequence;
                return true;
            }

            if (!IsNewer(incomingEpoch, currentEpoch))
                return false;

            currentEpoch = incomingEpoch;
            currentSequence = incomingSequence;
            epochChanged = true;
            return true;
        }

        internal static uint IncrementNonZero(uint value)
        {
            unchecked
            {
                value++;
                return value == 0 ? 1u : value;
            }
        }
    }
}
