namespace PurrNet
{
    public abstract partial class NetworkRigidbodyBase
    {
        [System.NonSerialized] private RigidbodyStateOrdering _ordering;

        private PlayerID? connectedController => hasConnectedOwner && owner.HasValue ? owner : null;

        private bool TryStampAndCacheServerAuthorityAnchor(ref RigidbodyStateData data, string source)
        {
            _ordering.StampAnchor(ref data);
            if (!_validator.ValidateSnapshot(this, in data, source, incoming: false))
                return false;

            _ordering.CacheLatest(in data);
            return true;
        }

        private bool IsCurrentControllerSender(in RPCInfo info)
        {
            return _authority.ownerAuth
                   && hasConnectedOwner
                   && owner.HasValue
                   && info.sender == owner.Value;
        }

        private bool TryRelayControllerState(ref RigidbodyStateData data, in RPCInfo info, string source)
        {
            if (!_validator.ValidateSnapshot(this, in data, source, incoming: true) || !IsCurrentControllerSender(info))
                return false;

            // Even a stale packet contributes to the clock estimate. Unstamped packets use arrival time.
            if (data.time > 0)
                data.time = _ordering.ToServerClock(info.sender, data.time, clockNow);

            return _ordering.TryRelay(ref data);
        }

        private bool TryAcceptStateOrder(uint authorityEpoch, uint sequence)
        {
            bool accepted = _ordering.TryAccept(authorityEpoch, sequence, out bool epochChanged);
            if (accepted && epochChanged)
                ClearBuffer();
            return accepted;
        }

        private RigidbodyStateData CaptureServerAuthorityAnchor()
        {
            // Auto-ownership can change before OnSpawned initializes the interpolation target.
            return !isFullySpawned || IsController(_authority.ownerAuth)
                ? CaptureCurrentState()
                : CaptureTargetState();
        }

        private void BroadcastServerAuthorityTransition(PlayerID? primaryTarget, PlayerID? secondaryTarget)
        {
            if (!isServer || !_authority.ownerAuth || !isSpawned || !hasBody)
                return;

            if (!_ordering.TryBeginAuthority(connectedController))
                return;

            var anchor = CaptureServerAuthorityAnchor();
            if (!TryStampAndCacheServerAuthorityAnchor(ref anchor, "authority transition"))
                return;

            SyncReliableState(anchor);

            if (primaryTarget.HasValue && TryGetSendTarget(primaryTarget.Value, false, out var primary))
                SendHandoffState(primary, anchor);

            if (secondaryTarget.HasValue &&
                secondaryTarget != primaryTarget &&
                TryGetSendTarget(secondaryTarget.Value, false, out var secondary))
                SendHandoffState(secondary, anchor);
        }
    }
}
