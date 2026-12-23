using System;
using UnityEngine;

namespace PurrNet
{
    [Serializable, DontPack]
    internal struct RigidbodyAuthoritySettings
    {
        [Tooltip("If true, the client owning the object calculates physics (Client Auth). If false, the server calculates physics (Server Auth).")]
        public bool ownerAuth;

        [Tooltip("Space used to sync position and rotation. Local is relative to the current parent, World is absolute.")]
        public RigidbodyTransformSpace space;

        [Tooltip("Whether to sync parent changes (SetParent) through the hierarchy. Only works when the new parent has a NetworkIdentity.")]
        public bool syncParent;

        [Tooltip("If true, position error for correction and hard-snap decisions is measured in the parent or soft-parent frame when active.")]
        public bool useParentFramePositionError;

        public static RigidbodyAuthoritySettings Default => new()
        {
            ownerAuth = true,
            space = RigidbodyTransformSpace.Local,
            syncParent = true
        };
    }

    [Serializable, DontPack]
    internal struct RigidbodyPlaybackSettings
    {
        [Tooltip("How far behind real-time (in seconds) the interpolation target sits. Higher values absorb more jitter but add latency.")]
        public float interpolationDelay;

        [Tooltip("Raises the interpolation delay to one send interval when the configured value is smaller than that, since below that there is never a newer snapshot to interpolate towards. This is a floor against misconfiguration, not a recommendation: budget roughly two send intervals if you want headroom for jitter.")]
        public bool autoInterpolationDelay;

        [Tooltip("Pushes the target position forward using velocity and estimated acceleration. The offset is interpolationDelay * predictionFactor, making it identical on all machines regardless of network role. 0 = no prediction, 1 = compensate for interpolation delay, >1 = predict further ahead.")]
        public float predictionFactor;

        [Tooltip("Maximum time in seconds a receiver can extrapolate from the newest snapshot before holding the target near that snapshot.")]
        public float maxExtrapolationDuration;

        public static RigidbodyPlaybackSettings Default => new()
        {
            interpolationDelay = 0.05f,
            autoInterpolationDelay = true,
            maxExtrapolationDuration = 0.25f
        };
    }

    [Serializable, DontPack]
    internal struct RigidbodySpringSettings
    {
        [Tooltip("How aggressively the rigidbody chases the target position. Acts as the natural frequency of a critically-damped spring.")]
        public float positionStrength;

        [Tooltip("The distance over which position correction ramps from zero to full strength. Larger values give softer correction, letting local collisions play out before being pulled back.")]
        public float correctionRange;

        [Tooltip("How a receiver drives its rigidbody towards the synced rotation. Auto picks Kinematic for bodies with constrained rotation axes (characters) and Torque for freely rotating bodies (props).")]
        public RigidbodyRotationCorrection rotationCorrection;

        [Tooltip("How aggressively the rigidbody corrects rotation, as the natural frequency of a critically-damped spring in radians per second. Only used by the Torque rotation mode.")]
        public float rotationStrength;

        public static RigidbodySpringSettings Default => new()
        {
            positionStrength = 5f,
            correctionRange = 2f,
            rotationCorrection = RigidbodyRotationCorrection.Auto,
            rotationStrength = 12f
        };
    }

    [Serializable, DontPack]
    internal struct RigidbodySnapSettings
    {
        [Tooltip("If the position error exceeds this distance, teleport instead of using forces.")]
        public float hardSnapDistance;

        [Tooltip("If true, resets the rigidbody linear velocity once the hard snap distance is exceeded.")]
        public bool resetLinearVelocityOnSnap;

        [Tooltip("If the rotation error (degrees) exceeds this threshold, snap rotation instead of using torque. Rotation error can never exceed 180 degrees, so values above 175 are clamped to 175. Negative to disable.")]
        public float hardSnapAngle;

        [Tooltip("If true, resets the rigidbody angular velocity once the hard snap angle is exceeded.")]
        public bool resetAngularVelocityOnSnap;

        [Tooltip("Rotation error (degrees) below which rotation correction stops. Negative to disable rotation correction entirely.")]
        public float acceptableRotationError;

        public static RigidbodySnapSettings Default => new()
        {
            hardSnapDistance = 3f,
            hardSnapAngle = 120f,
            acceptableRotationError = 1f
        };
    }

    [Serializable, DontPack]
    internal struct RigidbodyRecoverySettings
    {
        [Tooltip("Master switch for stall recovery: the settle servo that eases a settling body onto the settled target, the kinematic recovery for rotation errors torque cannot close, and the opt-in settled hard snap (which uses this value as its delay). Negative to disable all of them.")]
        public float stallRecoveryDelay;

        [Tooltip("Position error (meters) above which a settled body is considered misaligned and recovered to the settled target.")]
        public float settledSnapPositionError;

        [Tooltip("If true, a body that stays settled in the wrong pose teleports straight to the settled target instead of relying on the settle servo. Enable only when instant realignment matters more than visual continuity.")]
        public bool hardSnapOnStall;

        public static RigidbodyRecoverySettings Default => new()
        {
            stallRecoveryDelay = 0.25f,
            settledSnapPositionError = 0.01f
        };
    }

    [Serializable, DontPack]
    internal struct RigidbodySyncThresholds
    {
        [Tooltip("Minimum distance moved required to trigger a network update.")]
        public float positionChangeThreshold;

        [Tooltip("Minimum angle rotated required to trigger a network update.")]
        public float rotationChangeThreshold;

        [Tooltip("If linear and angular velocities are below this value, the object is considered stopped and will stop sending updates.")]
        public float velocityStopThreshold;

        public static RigidbodySyncThresholds Default => new()
        {
            positionChangeThreshold = 0.001f,
            rotationChangeThreshold = 0.001f,
            velocityStopThreshold = 0.001f
        };
    }
}
