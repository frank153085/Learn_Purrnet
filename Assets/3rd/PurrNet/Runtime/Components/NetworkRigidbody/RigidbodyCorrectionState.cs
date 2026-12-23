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
}
