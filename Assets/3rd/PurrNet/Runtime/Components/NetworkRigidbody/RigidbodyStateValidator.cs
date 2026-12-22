using PurrNet.Logging;
using PurrNet.Modules;
using Unity.Mathematics;
using UnityEngine;
using static PurrNet.NetworkRigidbodyBase;

namespace PurrNet
{
    // All samples are read in the same order before validation. Holding one here avoids
    // reading the body a second time when formatting a failure.
    [DontPack]
    internal struct RigidbodyValidationSample
    {
        public NetworkIdentity parentIdentity;
        public bool isSoftParent;
        public Vector3 localPosition;
        public Quaternion localRotation;
        public Vector3 localLinearVelocity;
        public Vector3 localAngularVelocity;
        public double3 syncPosition;
        public Quaternion syncRotation;
        public Vector3 syncLinearVelocity;
        public Vector3 syncAngularVelocity;
    }

    // A valid local sample and a valid outgoing snapshot rearm the same diagnostic.
    // Incoming failures have their own lifetime and must reject every bad delta.
    [DontPack]
    internal struct RigidbodyStateValidator
    {
        private const float HalfVectorMax = 65504f;
        private const float HalfVectorWarningThreshold = HalfVectorMax * 0.5f;
        private bool _invalidOutboundStateReported;
        private bool _invalidInboundStateReported;
        private bool _largePackedVelocityReported;
        private bool _hasControllerStateSample;
        private Vector3 _previousControllerPosition;
        private double3 _previousControllerSyncPosition;
        private Vector3 _previousControllerLinearVelocity;
        private Vector3 _previousControllerAngularVelocity;
        private int _previousControllerFrame;
        private float _previousControllerFixedTime;

        public bool ValidateLocal(NetworkRigidbodyBase body, string source, out bool zeroVelocities)
        {
            zeroVelocities = false;
            body.ReadValidationSample(out var sample);

            bool finite = IsFinite(sample.localPosition)
                          && IsFinite(sample.localRotation)
                          && IsFinite(sample.localLinearVelocity)
                          && IsFinite(sample.localAngularVelocity)
                          && IsFinite(sample.syncPosition)
                          && IsFinite(sample.syncRotation)
                          && IsFinite(sample.syncLinearVelocity)
                          && IsFinite(sample.syncAngularVelocity);
            bool packable = IsHalfPackable(sample.syncLinearVelocity) && IsHalfPackable(sample.syncAngularVelocity);

            if (finite && !packable && body.isKinematicForValidation)
            {
                zeroVelocities = true;
                packable = true;
            }

            if (!finite || !packable)
            {
                if (!_invalidOutboundStateReported)
                {
                    string reason = finite
                        ? "velocity exceeds HalfVector3 range"
                        : "state contains NaN or Infinity";
                    PurrLogger.LogError(
                        $"Rejected {body.GetType().Name} state before sync because {reason}.\n" +
                        $"source={source} {body.GetNetworkContext(sample.parentIdentity, sample.isSoftParent)}\n" +
                        $"local: pos={sample.localPosition} rot={sample.localRotation} velocity={sample.localLinearVelocity} angularVelocity={sample.localAngularVelocity}\n" +
                        $"sync: pos={sample.syncPosition} rot={sample.syncRotation} velocity={sample.syncLinearVelocity} angularVelocity={sample.syncAngularVelocity}\n" +
                        GetPreviousControllerSample(), body);
                }

                _invalidOutboundStateReported = true;
                return false;
            }

            _invalidOutboundStateReported = false;

            bool largePackedVelocity = ExceedsHalfWarningThreshold(sample.syncLinearVelocity)
                                       || ExceedsHalfWarningThreshold(sample.syncAngularVelocity);
            if (largePackedVelocity && !_largePackedVelocityReported)
            {
                PurrLogger.LogWarning(
                    $"{body.GetType().Name} velocity is approaching HalfVector3 range.\n" +
                    $"source={source} {body.GetNetworkContext(sample.parentIdentity, sample.isSoftParent)}\n" +
                    $"local: pos={sample.localPosition} velocity={sample.localLinearVelocity} angularVelocity={sample.localAngularVelocity}\n" +
                    $"sync: pos={sample.syncPosition} velocity={sample.syncLinearVelocity} angularVelocity={sample.syncAngularVelocity}\n" +
                    GetPreviousControllerSample(), body);
            }

            _largePackedVelocityReported = largePackedVelocity;
            _hasControllerStateSample = true;
            _previousControllerPosition = sample.localPosition;
            _previousControllerSyncPosition = sample.syncPosition;
            _previousControllerLinearVelocity = sample.localLinearVelocity;
            _previousControllerAngularVelocity = sample.localAngularVelocity;
            _previousControllerFrame = Time.frameCount;
            _previousControllerFixedTime = Time.fixedTime;
            return true;
        }

        public bool ValidateSnapshot(NetworkRigidbodyBase body, in RigidbodyStateData data, string source, bool incoming)
        {
            bool validFrame = IsValidFrame(data.positionFrame);
            var syncPosition = body.ExtractSyncPosition(data.positionFrame, data.position, data.absolutePosition);
            Quaternion rotation = data.rotation;
            Vector3 linearVelocity = data.linearVelocity;
            Vector3 angularVelocity = data.angularVelocity;
            bool valid = validFrame
                         && IsFinite(syncPosition)
                         && IsFinite(rotation)
                         && IsFinite(linearVelocity)
                         && IsFinite(angularVelocity)
                         && IsFinite(data.time);
            bool plausible = !valid || !incoming
                             || (linearVelocity.sqrMagnitude <= maxPlausibleLinearSpeed * maxPlausibleLinearSpeed
                                 && angularVelocity.sqrMagnitude <= maxPlausibleAngularSpeed * maxPlausibleAngularSpeed);
            valid &= plausible;

            if (valid)
            {
                if (incoming)
                    _invalidInboundStateReported = false;
                else
                    _invalidOutboundStateReported = false;
                return true;
            }

            bool resynced = incoming && DeltaModule.RejectLastRead<RigidbodyStateData>();
            bool reported = incoming ? _invalidInboundStateReported : _invalidOutboundStateReported;
            if (!reported)
            {
                string direction = incoming ? "incoming" : "outgoing";
                string message =
                    $"Rejected {direction} {body.GetType().Name} state because it contains {(plausible ? "invalid data" : "implausible velocities (corrupt snapshot)")}" +
                    $"{(resynced ? "; discarded its delta baseline and requested a full resync" : "")}.\n" +
                    $"source={source} {body.GetNetworkContext(data.parent, data.isSoftParent)}\n" +
                    $"frame={data.positionFrame} position={syncPosition} rotation={rotation} velocity={linearVelocity} angularVelocity={angularVelocity} senderTime={data.time:F6}\n" +
                    body.GetCurrentRigidbodyState();

                if (resynced)
                    PurrLogger.Log(message, body);
                else
                    PurrLogger.LogError(message, body);
            }

            if (incoming)
                _invalidInboundStateReported = true;
            else
                _invalidOutboundStateReported = true;
            return false;
        }

        private string GetPreviousControllerSample()
        {
            if (!_hasControllerStateSample)
                return "previous controller sample=<none>";

            return $"previous controller sample: frame={_previousControllerFrame} fixedTime={_previousControllerFixedTime:F3} localPos={_previousControllerPosition} syncPos={_previousControllerSyncPosition} velocity={_previousControllerLinearVelocity} angularVelocity={_previousControllerAngularVelocity}";
        }

        private static bool IsValidFrame(RigidbodyPositionFrame frame)
        {
            return frame == RigidbodyPositionFrame.ParentLocal
                   || frame == RigidbodyPositionFrame.Absolute
                   || frame == RigidbodyPositionFrame.World;
        }

        private static bool IsHalfPackable(Vector3 value)
        {
            return Mathf.Abs(value.x) <= HalfVectorMax
                   && Mathf.Abs(value.y) <= HalfVectorMax
                   && Mathf.Abs(value.z) <= HalfVectorMax;
        }

        private static bool ExceedsHalfWarningThreshold(Vector3 value)
        {
            return Mathf.Abs(value.x) > HalfVectorWarningThreshold
                   || Mathf.Abs(value.y) > HalfVectorWarningThreshold
                   || Mathf.Abs(value.z) > HalfVectorWarningThreshold;
        }
    }
}
