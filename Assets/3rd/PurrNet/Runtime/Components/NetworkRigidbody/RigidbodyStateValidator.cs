using System.Runtime.CompilerServices;
using PurrNet.Logging;
using PurrNet.Modules;
using Unity.Mathematics;
using UnityEngine;
using static PurrNet.NetworkRigidbodyBase;

namespace PurrNet
{
    // A valid local sample and a valid outgoing snapshot rearm the same diagnostic.
    // Incoming failures have their own lifetime and must reject every bad delta.
    [DontPack]
    internal struct RigidbodyStateValidator
    {
        private const string LogSource = "NetworkRigidbodyBase.Validation.cs";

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

        public bool CanReportLocalError => !_invalidOutboundStateReported;
        public void MarkLocalError() => _invalidOutboundStateReported = true;

        // Rearm before logging a warning, since logging may re-enter validation.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool BeginValidLocalSample(Vector3 linear, Vector3 angular, out bool large)
        {
            _invalidOutboundStateReported = false;
            large = ExceedsHalfWarningThreshold(linear) || ExceedsHalfWarningThreshold(angular);
            return large && !_largePackedVelocityReported;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RememberLocal(Vector3 localPosition, double3 syncPosition, Vector3 localLinearVelocity,
            Vector3 localAngularVelocity, bool largePackedVelocity)
        {
            _largePackedVelocityReported = largePackedVelocity;
            _hasControllerStateSample = true;
            _previousControllerPosition = localPosition;
            _previousControllerSyncPosition = syncPosition;
            _previousControllerLinearVelocity = localLinearVelocity;
            _previousControllerAngularVelocity = localAngularVelocity;
            _previousControllerFrame = Time.frameCount;
            _previousControllerFixedTime = Time.fixedTime;
        }

        public bool ValidateLocal(NetworkRigidbodyBase body, in ControllerSample sample, string source, out bool zeroVelocities)
        {
            zeroVelocities = false;
            ref readonly var sync = ref sample.sync;
            bool finite = sample.finite && IsFinite(sync.position)
                          && HasFiniteRotationAndVelocities(sync.rotation, sync.linearVelocity, sync.angularVelocity);
            bool packable = IsHalfPackable(sync.linearVelocity) && IsHalfPackable(sync.angularVelocity);

            if (finite && !packable && body.isKinematic)
            {
                zeroVelocities = true;
                packable = true;
            }

            if (!finite || !packable)
            {
                if (CanReportLocalError)
                {
                    string reason = finite
                        ? "velocity exceeds HalfVector3 range"
                        : "state contains NaN or Infinity";
                    PurrLogger.LogError(
                        $"Rejected {body.GetType().Name} state before sync because {reason}.\n" +
                        $"source={source} {body.GetNetworkContext(sample.identity, sample.soft)}\n" +
                        $"local: pos={sample.position} rot={sample.rotation} velocity={sample.linear} angularVelocity={sample.angular}\n" +
                        $"sync: pos={sync.position} rot={sync.rotation} velocity={sync.linearVelocity} angularVelocity={sync.angularVelocity}\n" +
                        GetPreviousControllerSample(), body, filePath: LogSource);
                }

                MarkLocalError();
                return false;
            }

            if (BeginValidLocalSample(sync.linearVelocity, sync.angularVelocity, out bool largePackedVelocity))
            {
                PurrLogger.LogWarning(
                    $"{body.GetType().Name} velocity is approaching HalfVector3 range.\n" +
                    $"source={source} {body.GetNetworkContext(sample.identity, sample.soft)}\n" +
                    $"local: pos={sample.position} velocity={sample.linear} angularVelocity={sample.angular}\n" +
                    $"sync: pos={sync.position} velocity={sync.linearVelocity} angularVelocity={sync.angularVelocity}\n" +
                    GetPreviousControllerSample(), body, filePath: LogSource);
            }

            RememberLocal(sample.position, sync.position, sample.linear, sample.angular,
                largePackedVelocity);
            return true;
        }

        public bool ValidateSnapshot(NetworkRigidbodyBase body, in RigidbodyStateData data, string source, bool incoming)
        {
            ref bool reported = ref (incoming ? ref _invalidInboundStateReported : ref _invalidOutboundStateReported);
            var syncPosition = body.ExtractSyncPosition(data.positionFrame, data.position, data.absolutePosition);
            Quaternion rotation = data.rotation;
            Vector3 linearVelocity = data.linearVelocity;
            Vector3 angularVelocity = data.angularVelocity;
            bool valid = IsValidFrame(data.positionFrame)
                         && IsFinite(syncPosition)
                         && HasFiniteRotationAndVelocities(rotation, linearVelocity, angularVelocity)
                         && IsFinite(data.time);
            bool plausible = !valid || !incoming
                             || (linearVelocity.sqrMagnitude <= maxPlausibleLinearSpeed * maxPlausibleLinearSpeed
                                 && angularVelocity.sqrMagnitude <= maxPlausibleAngularSpeed * maxPlausibleAngularSpeed);
            valid &= plausible;

            if (valid)
            {
                reported = false;
                return true;
            }

            bool resynced = incoming && DeltaModule.RejectLastRead<RigidbodyStateData>();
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
                    PurrLogger.Log(message, body, filePath: LogSource);
                else
                    PurrLogger.LogError(message, body, filePath: LogSource);
            }

            reported = true;
            return false;
        }

        public string GetPreviousControllerSample()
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

        public static bool IsHalfPackable(Vector3 value)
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
