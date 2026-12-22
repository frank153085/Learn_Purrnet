using PurrNet.Logging;
using Unity.Mathematics;
using UnityEngine;

namespace PurrNet
{
    public abstract partial class NetworkRigidbodyBase
    {
        /// <summary>
        /// Incoming snapshots whose linear speed (units per second) exceeds this are rejected as corrupt;
        /// a local velocity above it is synced as zero.
        /// </summary>
        public static float maxPlausibleLinearSpeed = 10000f;

        /// <summary>
        /// Incoming snapshots whose angular speed exceeds this are rejected as corrupt (radians per second in 3D, degrees per second in 2D);
        /// a local angular velocity above it is synced as zero.
        /// </summary>
        public static float maxPlausibleAngularSpeed = 10000f;

        [System.NonSerialized] private RigidbodyStateValidator _validator;
        private bool _invalidCorrectionStateReported;

        private bool IsCurrentRigidbodyStateFinite()
        {
            return IsFinite(bodyPosition)
                   && IsFinite(bodyRotation)
                   && IsFinite(GetLinearVelocity())
                   && IsFinite(bodyAngularVelocity);
        }

        private bool ValidateLocalStateForSync(string source, out bool zeroVelocities)
        {
            zeroVelocities = false;
            var parentIdentity = GetSyncParentIdentity(out var isSoftParent);
            var parent = parentIdentity ? parentIdentity.transform : null;
            var localPosition = bodyPosition;
            var localRotation = bodyRotation;
            var localLinearVelocity = GetLinearVelocity();
            var localAngularVelocity = bodyAngularVelocity;
            var syncPosition = ReadSyncPosition(parent);
            var syncRotation = ReadRotation(parent);
            var syncLinearVelocity = ReadLinearVelocity(parent);
            var syncAngularVelocity = ReadAngularVelocity(parent);

            bool finite = IsFinite(localPosition)
                          && IsFinite(localRotation)
                          && IsFinite(localLinearVelocity)
                          && IsFinite(localAngularVelocity)
                          && IsFinite(syncPosition)
                          && IsFinite(syncRotation)
                          && IsFinite(syncLinearVelocity)
                          && IsFinite(syncAngularVelocity);
            bool packable = RigidbodyStateValidator.IsHalfPackable(syncLinearVelocity) && RigidbodyStateValidator.IsHalfPackable(syncAngularVelocity);

            if (finite && !packable && bodyIsKinematic)
            {
                zeroVelocities = true;
                packable = true;
            }

            if (!finite || !packable)
            {
                if (_validator.CanReportLocalError)
                {
                    string reason = finite
                        ? "velocity exceeds HalfVector3 range"
                        : "state contains NaN or Infinity";
                    PurrLogger.LogError(
                        $"Rejected {GetType().Name} state before sync because {reason}.\n" +
                        $"source={source} {GetNetworkContext(parentIdentity, isSoftParent)}\n" +
                        $"local: pos={localPosition} rot={localRotation} velocity={localLinearVelocity} angularVelocity={localAngularVelocity}\n" +
                        $"sync: pos={syncPosition} rot={syncRotation} velocity={syncLinearVelocity} angularVelocity={syncAngularVelocity}\n" +
                        _validator.GetPreviousControllerSample(), this);
                }

                _validator.MarkLocalError();
                return false;
            }

            if (_validator.BeginValidLocalSample(syncLinearVelocity, syncAngularVelocity, out bool largePackedVelocity))
            {
                PurrLogger.LogWarning(
                    $"{GetType().Name} velocity is approaching HalfVector3 range.\n" +
                    $"source={source} {GetNetworkContext(parentIdentity, isSoftParent)}\n" +
                    $"local: pos={localPosition} velocity={localLinearVelocity} angularVelocity={localAngularVelocity}\n" +
                    $"sync: pos={syncPosition} velocity={syncLinearVelocity} angularVelocity={syncAngularVelocity}\n" +
                    _validator.GetPreviousControllerSample(), this);
            }

            _validator.RememberLocal(localPosition, syncPosition, localLinearVelocity, localAngularVelocity,
                largePackedVelocity);
            return true;
        }

        internal bool TryGetCorrectionErrors(
            Vector3 worldTargetPosition,
            Quaternion worldTargetRotation,
            Vector3 worldTargetLinearVelocity,
            Vector3 worldTargetAngularVelocity,
            out float positionError,
            out float rotationError)
        {
            positionError = 0f;
            rotationError = 0f;

            bool valid = IsFinite(_target.position)
                         && IsFinite(_target.rotation)
                         && IsFinite(_target.linearVelocity)
                         && IsFinite(_target.angularVelocity)
                         && IsFinite(worldTargetPosition)
                         && IsFinite(worldTargetRotation)
                         && IsFinite(worldTargetLinearVelocity)
                         && IsFinite(worldTargetAngularVelocity)
                         && IsFinite(bodyPosition)
                         && IsFinite(bodyRotation)
                         && IsFinite(GetLinearVelocity())
                         && IsFinite(bodyAngularVelocity);

            if (valid)
            {
                positionError = GetPositionError(worldTargetPosition);
                rotationError = Quaternion.Angle(bodyRotation, NormalizeQuaternion(worldTargetRotation));
                valid = IsFinite(positionError) && IsFinite(rotationError);
            }

            if (valid)
            {
                _invalidCorrectionStateReported = false;
                return true;
            }

            if (!_invalidCorrectionStateReported)
            {
                PurrLogger.LogError(
                    $"Rejected {GetType().Name} correction because its state contains NaN or Infinity.\n" +
                    $"{GetNetworkContext(_target.parent ? _target.parent.GetComponent<NetworkIdentity>() : null, _softParent != null)}\n" +
                    $"target sync: pos={_target.position} rot={_target.rotation} velocity={_target.linearVelocity} angularVelocity={_target.angularVelocity}\n" +
                    $"target world: pos={worldTargetPosition} rot={worldTargetRotation} velocity={worldTargetLinearVelocity} angularVelocity={worldTargetAngularVelocity}\n" +
                    $"buffer={_snapshots.count}/{RigidbodySnapshotBuffer.Capacity} sample={FormatBufferSampleMode()} latestRaw={_latestRawSnapshotPos}\n" +
                    GetCurrentRigidbodyState(), this);
            }

            _invalidCorrectionStateReported = true;
            ResetCorrectionTargetToRigidbody();
            return false;
        }

        private void ResetCorrectionTargetToRigidbody()
        {
            ClearBuffer();

            var parentIdentity = GetSyncParentIdentity(out _);
            var parent = parentIdentity ? parentIdentity.transform : null;
            _target.position = ReadSyncPosition(parent);
            _target.rotation = ReadRotation(parent);
            _target.linearVelocity = ReadLinearVelocity(parent);
            _target.angularVelocity = ReadAngularVelocity(parent);
            _target.parent = parent;
            _target.positionFrame = GetPositionFrame(parent);
            _latestRawSnapshotPos = _target.position;
            _latestRawSnapshotParent = parent;
            _latestRawSnapshotFrame = _target.positionFrame;
            _prePredictionTarget = _target.position;
            _predictionOffset = 0f;
            _bufferSampleModeKind = BufferSampleModeKind.InvalidStateRejected;
            _correction.lastReason = "Invalid state rejected";
        }

        internal string GetNetworkContext(NetworkIdentity parent, bool isSoftParent)
        {
            string networkId = id.HasValue ? id.Value.ToString() : "<null>";
            string ownerId = owner.HasValue ? owner.Value.ToString() : "<null>";
            string localId = localPlayer.HasValue ? localPlayer.Value.ToString() : "<null>";
            string positionTransformName = _positionTransform?.GetType().FullName ?? "<null>";
            string parentName = parent ? parent.name : "<null>";
            return $"object={name} scene={sceneId} networkId={networkId} objectId={objectId} owner={ownerId} local={localId} server={isServer} controller={IsController(_ownerAuth)} ownerAuth={_ownerAuth} parent={parentName} softParent={isSoftParent} positionTransform={positionTransformName} frame={Time.frameCount} fixedTime={Time.fixedTime:F3}";
        }

        internal string GetCurrentRigidbodyState()
        {
            if (!hasBody)
                return "rigidbody=<null>";

            return $"rigidbody: pos={bodyPosition} rot={bodyRotation} velocity={GetLinearVelocity()} angularVelocity={bodyAngularVelocity} kinematic={bodyIsKinematic} sleeping={bodyIsSleeping}";
        }

        private static Vector3 PlausibleOrZero(Vector3 velocity, float maxSpeed)
        {
            return velocity.sqrMagnitude > maxSpeed * maxSpeed ? Vector3.zero : velocity;
        }

        internal static bool IsFinite(Vector3 value)
        {
            return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        }

        internal static bool IsFinite(Quaternion value)
        {
            return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z) && IsFinite(value.w);
        }

        internal static bool IsFinite(double3 value)
        {
            return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        }

        internal static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        internal static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
