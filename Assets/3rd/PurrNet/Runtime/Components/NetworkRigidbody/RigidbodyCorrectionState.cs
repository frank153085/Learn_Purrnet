using UnityEngine;

namespace PurrNet
{
    [DontPack]
    internal struct RigidbodyCorrectionState
    {
        private const float ROTATION_RECOVERY_MAX_DURATION = 2f;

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
