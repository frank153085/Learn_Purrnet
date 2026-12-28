using Unity.Mathematics;
using UnityEngine;

namespace PurrNet
{
    [DontPack]
    internal struct RigidbodySendState
    {
        public double3 position;
        public Quaternion rotation;
        public Vector3 linearVelocity;
        public Vector3 angularVelocity;
        public Transform parent;
        public bool wasSettled;

        public double forceSyncWindowEndTime;
        public bool forceSyncOneShot;
        public bool wasInForceSyncWindow;

        private RigidbodySettingsData _lastBroadcastSettings;
        private bool _hasBroadcastSettings;

        public static RigidbodySendState Create() => new RigidbodySendState
        {
            forceSyncWindowEndTime = double.NegativeInfinity
        };

        // Controller adoption updates the pose without consuming a pending transition to settled.
        public void SetBaseline(double3 position, Quaternion rotation, Vector3 linearVelocity,
            Vector3 angularVelocity, Transform parent)
        {
            this.position = position;
            this.rotation = rotation;
            this.linearVelocity = linearVelocity;
            this.angularVelocity = angularVelocity;
            this.parent = parent;
        }

        public readonly bool HasChanged(in RigidbodySyncTarget sample, in RigidbodySyncThresholds thresholds)
        {
            return sample.parent != parent
                || math.distance(sample.position, position) > thresholds.positionChangeThreshold
                || Quaternion.Angle(sample.rotation, rotation) > thresholds.rotationChangeThreshold
                || Vector3.Distance(sample.linearVelocity, linearVelocity) > thresholds.velocityStopThreshold
                || Vector3.Distance(sample.angularVelocity, angularVelocity) > thresholds.velocityStopThreshold;
        }

        public void ResetForceSyncWindow()
        {
            forceSyncOneShot = false;
            forceSyncWindowEndTime = double.NegativeInfinity;
            wasInForceSyncWindow = false;
        }

        public void ExtendForceSyncWindow(double endTime)
        {
            if (endTime > forceSyncWindowEndTime)
                forceSyncWindowEndTime = endTime;
        }

        public void ForgetSettings() => _hasBroadcastSettings = false;

        public bool TryRecordSettings(in RigidbodySettingsData settings)
        {
            if (_hasBroadcastSettings && SettingsEqual(in _lastBroadcastSettings, in settings))
                return false;

            _lastBroadcastSettings = settings;
            _hasBroadcastSettings = true;
            return true;
        }

        private static bool SettingsEqual(in RigidbodySettingsData a, in RigidbodySettingsData b)
        {
            return a.mass.rawValue == b.mass.rawValue
                && a.drag.rawValue == b.drag.rawValue
                && a.angularDrag.rawValue == b.angularDrag.rawValue
                && a.useGravity == b.useGravity
                && a.gravityScale.rawValue == b.gravityScale.rawValue
                && a.isKinematic == b.isKinematic;
        }
    }
}
