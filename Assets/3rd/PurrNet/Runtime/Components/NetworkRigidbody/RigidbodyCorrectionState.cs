using UnityEngine;

namespace PurrNet
{
    [DontPack]
    internal struct RigidbodyCorrectionState
    {
        private const float ROTATION_STALL_MIN_ERROR = 20f;
        private const float ROTATION_RECOVERY_MAX_DURATION = 2f;
        public const float SETTLE_SERVO_MAX_SPEED = 1.5f;
        public const float SETTLE_SERVO_MAX_ANGULAR = 4f;
        private const float SETTLE_SERVO_ENGAGE_SPEED = 0.75f;
        private const float SETTLE_SERVO_ENGAGE_ANGULAR = 3f;

        public string lastReason;
        public bool hasPendingTeleport;
        public float stallSettledTimer;
        public float rotationStallTimer;
        public float rotationRecoveryRemaining;
        public bool settleServoActive;

        private UnityEngine.Object _settingsSource;
        public IRigidbodyCorrectionInstance settingsInstance { get; private set; }

        public static RigidbodyCorrectionState Create() => new RigidbodyCorrectionState { lastReason = "No" };

        // The asset can be shared. Each body keeps its own instance across snapshot
        // and timer resets until its owner, override or spawn changes.
        public void EnsureSettings(NetworkRigidbodyBase body, UnityEngine.Object asset)
        {
            if (!asset)
            {
                if (settingsInstance != null)
                    ReleaseSettings();
                return;
            }

            if (settingsInstance != null && _settingsSource == asset)
                return;

            ReleaseSettings();
            settingsInstance = body.CreateSettingsInstance();
            _settingsSource = asset;
        }

        public void ReleaseSettings()
        {
            if (settingsInstance == null)
                return;

            settingsInstance.OnDespawned();
            settingsInstance = null;
            _settingsSource = null;
        }

        // A teleport clears history while its guard and diagnostic reason still need to be visible.
        public void ResetTimers()
        {
            stallSettledTimer = 0f;
            ResetRotationRecovery();
            settleServoActive = false;
        }

        public void ResetRotationRecovery()
        {
            rotationStallTimer = 0f;
            rotationRecoveryRemaining = 0f;
        }

        // Rest ends the settled snap countdown and the servo, but leaves rotation recovery intact.
        public void MarkResting()
        {
            lastReason = "No (Settled)";
            stallSettledTimer = 0f;
            settleServoActive = false;
        }

        public bool UpdateSettledSnap(bool stalled, float delay)
        {
            if (!stalled)
            {
                stallSettledTimer = 0f;
                return false;
            }

            if (!TickSettledStall(Time.fixedDeltaTime, delay))
                return false;

            lastReason = "Hard (Settled Stall)";
            return true;
        }

        public void StopSettleServo() => settleServoActive = false;

        public bool TryEngageSettleServo(bool reachedTarget, Vector3 relativeVelocity, Vector3 relativeAngularVelocity)
        {
            // Once engaged, allow the additional velocity produced by the servo itself.
            float speedLimit = settleServoActive
                ? SETTLE_SERVO_ENGAGE_SPEED + SETTLE_SERVO_MAX_SPEED
                : SETTLE_SERVO_ENGAGE_SPEED;
            float angularLimit = settleServoActive
                ? SETTLE_SERVO_ENGAGE_ANGULAR + SETTLE_SERVO_MAX_ANGULAR
                : SETTLE_SERVO_ENGAGE_ANGULAR;
            if (reachedTarget || relativeVelocity.magnitude > speedLimit || relativeAngularVelocity.magnitude > angularLimit)
            {
                settleServoActive = false;
                return false;
            }

            settleServoActive = true;
            return true;
        }

        // Do not sample the body's angular velocity during an active recovery.
        public bool NeedsRotationStallCheck(float rotationError) =>
            rotationRecoveryRemaining <= 0f && rotationError > ROTATION_STALL_MIN_ERROR;

        public bool UpdateRotationRecovery(bool stalled, float delay, float rotationError, float acceptableRotationError)
        {
            if (rotationRecoveryRemaining <= 0f)
            {
                if (!stalled)
                {
                    rotationStallTimer = 0f;
                    return false;
                }

                if (!TickRotationStall(Time.fixedDeltaTime, delay))
                    return false;
            }

            return TickRotationRecovery(Time.fixedDeltaTime, rotationError, acceptableRotationError);
        }

        public bool TickSettledStall(float deltaTime, float delay)
        {
            stallSettledTimer += deltaTime;
            if (stallSettledTimer < delay)
                return false;

            ResetTimers();
            return true;
        }

        public bool TickRotationStall(float deltaTime, float delay)
        {
            rotationStallTimer += deltaTime;
            if (rotationStallTimer < delay)
                return false;

            rotationStallTimer = 0f;
            rotationRecoveryRemaining = ROTATION_RECOVERY_MAX_DURATION;
            return true;
        }

        // The first step already spends one fixed interval of the recovery budget.
        public bool TickRotationRecovery(float deltaTime, float rotationError, float acceptableRotationError)
        {
            rotationRecoveryRemaining -= deltaTime;

            float rotationEpsilon = Mathf.Max(acceptableRotationError, 1f);
            if (rotationError <= rotationEpsilon || rotationRecoveryRemaining <= 0f)
            {
                rotationRecoveryRemaining = 0f;
                return false;
            }

            return true;
        }
    }

    public abstract partial class NetworkRigidbodyBase
    {
        // Run against the live adapter so override callbacks and teleport listeners see
        // the correct state. Playback owns no copy of the body's recovery timers.
        internal static class CorrectionSolver
        {
            private const float SETTLED_LINEAR_SPEED_SQR = 0.0004f;
            private const float SETTLED_ANGULAR_SPEED_SQR = 0.01f;
            private const float ROTATION_RECOVERY_DEGREES_PER_SECOND = 540f;
            private const float SETTLE_SERVO_CLOSING_TIME = 0.5f;
            private const float SETTLE_SERVO_RESPONSE = 0.1f;
            private const float SETTLE_SERVO_ROTATION_EPSILON = 0.25f;

            public static void Step(NetworkRigidbodyBase body, in RigidbodyCorrectionData ctx)
            {
                if (TryFinishSettledStep(body, in ctx))
                    return;

                bool rotationRecovery = UpdateRotationStallRecovery(body, in ctx);

                bool useOverride = body._correction.settingsInstance != null;
                bool teleport = useOverride
                    ? body._correction.settingsInstance.ShouldTeleport(in ctx)
                    : ctx.positionError >= ctx.hardSnapDistance;
                if (teleport)
                {
                    body._correction.lastReason = "Hard (Distance)";
                    ApplyTeleportCorrection(body, in ctx);
                    return;
                }

                if (useOverride)
                    ApplyOverrideCorrection(body, in ctx, rotationRecovery);
                else
                    ApplyDefaultCorrection(body, in ctx, rotationRecovery);

                ApplySettleServo(body, in ctx, rotationRecovery);
            }

            public static void ApplyOverrideCorrection(NetworkRigidbodyBase body, in RigidbodyCorrectionData ctx, bool rotationRecovery)
            {
                bool snap = !rotationRecovery && body._correction.settingsInstance.ShouldSnapRotation(in ctx);
                if (snap)
                {
                    body._correction.lastReason = "Hard (Rotation)";
                    body.MoveBodyRotation(NormalizeQuaternion(ctx.targetRotation));
                    body.bodyAngularVelocity = ctx.targetAngularVelocity;
                    body._correction.settingsInstance.OnReset(in ctx);
                }

                body._correction.settingsInstance.ApplyPositionCorrection(in ctx);

                if (rotationRecovery)
                {
                    body._correction.lastReason = "Rotation (Stall Recovery)";
                    return;
                }
                if (snap)
                {
                    if (ctx.positionError > 0.001f)
                        body._correction.lastReason = "Hard (Rotation) + Position";
                    return;
                }

                if (body._correction.settingsInstance.ShouldCorrectRotation(in ctx))
                    body._correction.settingsInstance.ApplyRotationCorrection(in ctx);

                // A custom correction can change its own state when applied.
                body._correction.lastReason = body._correction.settingsInstance.ShouldCorrectRotation(in ctx)
                    ? "Position+Rotation (Override)"
                    : ctx.positionError > 0.001f ? "Position (Override)" : "No";
            }

            private static void ApplyDefaultCorrection(NetworkRigidbodyBase body, in RigidbodyCorrectionData ctx, bool rotationRecovery)
            {
                var (snap, correct) = ctx.SelectDefaultRotation(rotationRecovery);
                if (snap)
                {
                    body._correction.lastReason = "Hard (Rotation)";
                    body.MoveBodyRotation(NormalizeQuaternion(ctx.targetRotation));
                    body.bodyAngularVelocity = body._snap.resetAngularVelocityOnSnap ? Vector3.zero : ctx.targetAngularVelocity;
                    if (ctx.positionError > 0.001f)
                        body._correction.lastReason = "Hard (Rotation) + Position";
                }
                else if (rotationRecovery)
                    body._correction.lastReason = "Rotation (Stall Recovery)";
                else if (correct)
                    body._correction.lastReason = ctx.useKinematicRotation ? "Position+Rotation (Kinematic)" : "Position+Rotation";
                else
                    body._correction.lastReason = ctx.positionError > 0.001f ? "Position" : "No";

                if (!body.canApplyDynamicMotion)
                    return;

                body.ApplyBodyPositionSpring(ctx.targetPosition, ctx.targetLinearVelocity, ctx.positionError,
                    ctx.positionStrength, ctx.correctionRange);
                if (correct)
                    body.ApplyBodyRotationSpring(NormalizeQuaternion(ctx.targetRotation), ctx.targetAngularVelocity,
                        ctx.rotationStrength, ctx.useKinematicRotation);
            }

            private static bool IsTargetSettled(NetworkRigidbodyBase body) =>
                body._target.linearVelocity.sqrMagnitude <= SETTLED_LINEAR_SPEED_SQR
                && body._target.angularVelocity.sqrMagnitude <= SETTLED_ANGULAR_SPEED_SQR;

            // Check the relative velocities once before any correction has touched the body.
            // Servo feedback later in the step must observe changes made by a custom solver.
            public static bool TryFinishSettledStep(NetworkRigidbodyBase body, in RigidbodyCorrectionData ctx)
            {
                bool still = body.canApplyDynamicMotion && IsTargetSettled(body)
                    && (body.bodyLinearVelocity - ctx.targetLinearVelocity).sqrMagnitude <= SETTLED_LINEAR_SPEED_SQR
                    && (body.bodyAngularVelocity - ctx.targetAngularVelocity).sqrMagnitude <= SETTLED_ANGULAR_SPEED_SQR;

                if (still && IsWithinRestTolerance(body, in ctx))
                {
                    body._correction.MarkResting();
                    return true;
                }

                bool stalled = still && body._recovery.hardSnapOnStall && body._recovery.stallRecoveryDelay >= 0f
                    && OutsideSnapTolerance(body, in ctx);
                if (!body._correction.UpdateSettledSnap(stalled, body._recovery.stallRecoveryDelay))
                    return false;

                ApplyTeleportCorrection(body, in ctx);
                return true;
            }

            private static bool IsWithinRestTolerance(NetworkRigidbodyBase body, in RigidbodyCorrectionData ctx)
            {
                if (ctx.positionError > Mathf.Max(body._recovery.settledSnapPositionError * 0.25f, 0.001f))
                    return false;
                bool rotationMatters = ctx.useKinematicRotation || body._snap.acceptableRotationError >= 0f;
                return !rotationMatters || ctx.rotationError <= SETTLE_SERVO_ROTATION_EPSILON;
            }

            private static bool OutsideSnapTolerance(NetworkRigidbodyBase body, in RigidbodyCorrectionData ctx)
            {
                bool rotationMatters = body.useKinematicRotationCorrection || body._snap.acceptableRotationError >= 0f;
                return ctx.positionError > Mathf.Max(body._recovery.settledSnapPositionError, 0.001f)
                    || (rotationMatters && ctx.rotationError > Mathf.Max(body._snap.acceptableRotationError, 1f));
            }

            // Distance and stall recovery must notify listeners only after applying the pose and resetting the solver.
            private static void ApplyTeleportCorrection(NetworkRigidbodyBase body, in RigidbodyCorrectionData ctx)
            {
                if (body._correction.settingsInstance != null)
                {
                    body._correction.settingsInstance.ApplyHardCorrection(in ctx);
                    body._correction.settingsInstance.OnReset(in ctx);
                }
                else
                {
                    body.bodyPosition = ctx.targetPosition;
                    body.bodyRotation = NormalizeQuaternion(ctx.targetRotation);
                    body.bodyLinearVelocity = body._snap.resetLinearVelocityOnSnap ? Vector3.zero : ctx.targetLinearVelocity;
                    body.bodyAngularVelocity = body._snap.resetAngularVelocityOnSnap ? Vector3.zero : ctx.targetAngularVelocity;
                }

                body.RaiseTeleportCorrection(in ctx);
            }

            private static void ApplySettleServo(NetworkRigidbodyBase body, in RigidbodyCorrectionData ctx, bool rotationRecovery)
            {
                if (body._recovery.stallRecoveryDelay < 0f || !body.canApplyDynamicMotion || !IsTargetSettled(body))
                {
                    body._correction.StopSettleServo();
                    return;
                }

                var velocity = body.bodyLinearVelocity;
                var angularVelocity = body.bodyAngularVelocity;
                var relativeVelocity = velocity - ctx.targetLinearVelocity;
                var relativeAngularVelocity = angularVelocity - ctx.targetAngularVelocity;

                var toTarget = ctx.targetPosition - body.bodyPosition;
                float distance = toTarget.magnitude;

                bool rotationMatters = !rotationRecovery && !ctx.useKinematicRotation && body._snap.acceptableRotationError >= 0f;
                float positionEpsilon = Mathf.Max(body._recovery.settledSnapPositionError * 0.25f, 0.001f);
                bool positionDone = distance <= positionEpsilon;
                bool rotationDone = !rotationMatters || ctx.rotationError <= SETTLE_SERVO_ROTATION_EPSILON;

                if (!body._correction.TryEngageSettleServo(positionDone && rotationDone, relativeVelocity, relativeAngularVelocity))
                    return;

                float blend = Mathf.Clamp01(Time.fixedDeltaTime / SETTLE_SERVO_RESPONSE);
                body._correction.lastReason = "Settle Servo";

                if (!positionDone)
                {
                    var desiredVelocity = ctx.targetLinearVelocity
                        + Vector3.ClampMagnitude(toTarget * (1f / SETTLE_SERVO_CLOSING_TIME),
                              RigidbodyCorrectionState.SETTLE_SERVO_MAX_SPEED);
                    body.bodyLinearVelocity = Vector3.Lerp(velocity, desiredVelocity, blend);
                }

                if (!rotationDone)
                {
                    var rotationDelta = NormalizeQuaternion(ctx.targetRotation) * Quaternion.Inverse(body.bodyRotation);
                    rotationDelta.ToAngleAxis(out float angle, out Vector3 axis);

                    if (!float.IsNaN(axis.x) && axis.sqrMagnitude > 0.001f)
                    {
                        if (angle > 180f)
                            angle -= 360f;

                        var desiredAngularVelocity = ctx.targetAngularVelocity
                            + Vector3.ClampMagnitude(axis * (angle * Mathf.Deg2Rad / SETTLE_SERVO_CLOSING_TIME),
                                  RigidbodyCorrectionState.SETTLE_SERVO_MAX_ANGULAR);
                        body.bodyAngularVelocity = Vector3.Lerp(angularVelocity, desiredAngularVelocity, blend);
                    }
                }
            }

            public static bool UpdateRotationStallRecovery(NetworkRigidbodyBase body, in RigidbodyCorrectionData ctx)
            {
                if (body._recovery.stallRecoveryDelay < 0f || !body.canApplyDynamicMotion || ctx.useKinematicRotation || body._snap.acceptableRotationError < 0f)
                {
                    body._correction.ResetRotationRecovery();
                    return false;
                }

                bool stalled = body._correction.NeedsRotationStallCheck(ctx.rotationError)
                               && (body.bodyAngularVelocity - ctx.targetAngularVelocity).sqrMagnitude <= SETTLED_ANGULAR_SPEED_SQR;
                if (!body._correction.UpdateRotationRecovery(stalled, body._recovery.stallRecoveryDelay, ctx.rotationError, body._snap.acceptableRotationError))
                    return false;

                var step = Quaternion.RotateTowards(
                    body.bodyRotation,
                    NormalizeQuaternion(ctx.targetRotation),
                    ROTATION_RECOVERY_DEGREES_PER_SECOND * Time.fixedDeltaTime);
                body.MoveBodyRotation(step);
                body.bodyAngularVelocity = ctx.targetAngularVelocity;
                return true;
            }
        }
    }
}
