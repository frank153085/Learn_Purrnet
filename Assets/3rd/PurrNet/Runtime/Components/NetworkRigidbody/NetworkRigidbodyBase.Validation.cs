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
                   && IsFinite(bodyLinearVelocity)
                   && IsFinite(bodyAngularVelocity);
        }

        // One controller decision uses one pose, including the parent motion and converter output.
        // Keep full precision for the baseline. Quantization only happens after local validation.
        [DontPack]
        internal readonly struct ControllerSample
        {
            public readonly NetworkIdentity identity;
            public readonly bool soft;
            public readonly Vector3 position;
            public readonly Quaternion rotation;
            public readonly Vector3 linear;
            public readonly Vector3 angular;
            public readonly RigidbodySyncTarget sync;

            public bool finite => IsFinite(position) && HasFiniteRotationAndVelocities(rotation, linear, angular);

            public bool ShouldSend(NetworkRigidbodyBase body, bool forceReliable, out bool reliable, out bool settled)
            {
                bool slow = sync.IsSettled(body._thresholds.velocityStopThreshold);
                bool sleeping = body.bodyIsSleeping;
                settled = body.bodyIsKinematic || sleeping || slow;
                reliable = forceReliable || (settled && !body._send.wasSettled);
                return reliable || body.isInForceSyncWindow || (slow && !sleeping)
                    || body._send.HasChanged(in sync, in body._thresholds);
            }

            public ControllerSample(NetworkRigidbodyBase body)
            {
                identity = body.GetSyncParentIdentity(out soft);
                bool present = body.hasBody;
                position = present ? body.bodyPosition : body.transform.position;
                rotation = present ? body.bodyRotation : body.transform.rotation;
                linear = present ? body.bodyLinearVelocity : Vector3.zero;
                angular = present ? body.bodyAngularVelocity : Vector3.zero;
                var parent = identity ? identity.transform : null;
                var frame = body.GetPositionFrame(parent);
                var velocity = linear;
                var spin = angular;
                var orientation = rotation;
                double3 point;
                if (parent)
                {
                    body.GetParentPose(parent, out var origin, out var basis);
                    var scale = parent.lossyScale;
                    var inverse = Quaternion.Inverse(basis);
                    point = ToD3(NetworkRigidbodyFrameMath.InverseScale(inverse * (position - origin), scale));
                    orientation = inverse * rotation;
                    if (present)
                    {
                        Vector3 pointVelocity = default, parentSpin = default;
                        if (body.TryGetParentBodyMotion(parent, out var speed, out var parentAngular, out var center))
                        {
                            pointVelocity = NetworkRigidbodyFrameMath.GetPointVelocity(speed, parentAngular, center, position);
                            parentSpin = parentAngular;
                        }
                        velocity = NetworkRigidbodyFrameMath.ToParentLinearVelocity(linear, pointVelocity, basis, scale);
                        spin = NetworkRigidbodyFrameMath.ToParentAngularVelocity(angular, parentSpin, basis);
                    }
                }
                else
                {
                    point = body.WorldToSyncNoParent(position);
                }

                sync = new RigidbodySyncTarget
                {
                    parent = parent, positionFrame = frame, position = point, rotation = orientation,
                    linearVelocity = PlausibleOrZero(velocity, maxPlausibleLinearSpeed),
                    angularVelocity = PlausibleOrZero(spin, maxPlausibleAngularSpeed)
                };
            }
        }

        internal bool TryGetCorrectionErrors(ref RigidbodyCorrectionData ctx)
        {
            bool valid = IsFinite(_target.position)
                         && HasFiniteRotationAndVelocities(_target.rotation, _target.linearVelocity, _target.angularVelocity)
                         && IsFinite(ctx.targetPosition)
                         && HasFiniteRotationAndVelocities(ctx.targetRotation, ctx.targetLinearVelocity, ctx.targetAngularVelocity)
                         && IsCurrentRigidbodyStateFinite();

            if (valid)
            {
                ctx.positionError = GetPositionError(ctx.targetPosition);
                ctx.rotationError = Quaternion.Angle(bodyRotation, NormalizeQuaternion(ctx.targetRotation));
                valid = IsFinite(ctx.positionError) && IsFinite(ctx.rotationError);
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
                    $"{GetNetworkContext(_target.parent ? _target.parent.GetComponent<NetworkIdentity>() : null, _parentBinding.soft != null)}\n" +
                    $"target sync: pos={_target.position} rot={_target.rotation} velocity={_target.linearVelocity} angularVelocity={_target.angularVelocity}\n" +
                    $"target world: pos={ctx.targetPosition} rot={ctx.targetRotation} velocity={ctx.targetLinearVelocity} angularVelocity={ctx.targetAngularVelocity}\n" +
                    $"buffer={_playback.count}/{RigidbodySnapshotBuffer.Capacity} sample={_playback.diagnostics.FormatMode()} latestRaw={_playback.diagnostics.rawPosition}\n" +
                    GetCurrentRigidbodyState(), this);
            }

            _invalidCorrectionStateReported = true;
            ResetCorrectionTargetToRigidbody();
            return false;
        }

        private void ResetCorrectionTargetToRigidbody()
        {
            ClearBuffer();

            _target = new ControllerSample(this).sync;
            _playback.diagnostics.Reject(_target.position, _target.parent, _target.positionFrame);
            _correction.lastReason = "Invalid state rejected";
        }

        internal string GetNetworkContext(NetworkIdentity parent, bool isSoftParent)
        {
            string networkId = id.HasValue ? id.Value.ToString() : "<null>";
            string ownerId = owner.HasValue ? owner.Value.ToString() : "<null>";
            string localId = localPlayer.HasValue ? localPlayer.Value.ToString() : "<null>";
            string positionTransformName = _positionTransform?.GetType().FullName ?? "<null>";
            string parentName = parent ? parent.name : "<null>";
            return $"object={name} scene={sceneId} networkId={networkId} objectId={objectId} owner={ownerId} local={localId} server={isServer} controller={IsController(_authority.ownerAuth)} ownerAuth={_authority.ownerAuth} parent={parentName} softParent={isSoftParent} positionTransform={positionTransformName} frame={Time.frameCount} fixedTime={Time.fixedTime:F3}";
        }

        internal string GetCurrentRigidbodyState()
        {
            if (!hasBody)
                return "rigidbody=<null>";

            return $"rigidbody: pos={bodyPosition} rot={bodyRotation} velocity={bodyLinearVelocity} angularVelocity={bodyAngularVelocity} kinematic={bodyIsKinematic} sleeping={bodyIsSleeping}";
        }

        private static Vector3 PlausibleOrZero(Vector3 velocity, float maxSpeed)
        {
            return velocity.sqrMagnitude > maxSpeed * maxSpeed ? Vector3.zero : velocity;
        }

        // Position is checked in its original precision (Vector3 locally, double3 in a sync frame).
        internal static bool HasFiniteRotationAndVelocities(Quaternion rotation, Vector3 linear, Vector3 angular) =>
            IsFinite(rotation) && IsFinite(linear) && IsFinite(angular);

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
