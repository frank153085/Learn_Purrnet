using System.Runtime.CompilerServices;
using Unity.Mathematics;
using UnityEngine;
using Mode = PurrNet.NetworkRigidbodyBase.BufferSampleModeKind;

namespace PurrNet
{
    // Diagnostics retain the raw snapshot separately from the interpolated
    // target. Gizmos and rejection messages read from the same history.
    [DontPack]
    internal struct RigidbodySampleDiagnostics
    {
        private Mode _mode;
        private float _parameter;
        public double3 rawPosition;
        public RigidbodyPositionFrame rawFrame;
        public Transform rawParent;
        public double3 prePredictionTarget;
        public float predictionOffset;

        public static RigidbodySampleDiagnostics Empty => new RigidbodySampleDiagnostics
        {
            rawFrame = RigidbodyPositionFrame.World
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RecordRaw(in double3 position, Transform parent, RigidbodyPositionFrame frame)
        {
            rawPosition = position;
            rawParent = parent;
            rawFrame = frame;
        }

        public void WaitForFrame() => _mode = Mode.WaitingForValidPositionFrame;
        public void UseSingle() => _mode = Mode.Single;
        public void ClampToOldest() => _mode = Mode.ClampOld;

        public void RecordExtrapolation(bool clamped, float overshoot, float extrapolationTime)
        {
            _mode = clamped ? Mode.ExtrapClamped : Mode.Extrap;
            // The label shows the requested duration, even when motion was clamped.
            _parameter = overshoot;
            predictionOffset = extrapolationTime;
        }

        public void RecordInterpolation(bool sameParent, float t)
        {
            _mode = sameParent ? Mode.Interp : Mode.InterpReparent;
            _parameter = t;
            predictionOffset = 0f;
        }

        public void Reject(in double3 position, Transform parent, RigidbodyPositionFrame frame)
        {
            RecordRaw(position, parent, frame);
            prePredictionTarget = position;
            predictionOffset = 0f;
            _mode = Mode.InvalidStateRejected;
        }

        public string FormatMode()
        {
            return _mode switch
            {
                Mode.WaitingForValidPositionFrame => "Waiting for valid position frame",
                Mode.Single => "Single",
                Mode.ClampOld => "Clamp-Old",
                Mode.Extrap => $"Extrap ({_parameter:F3}s)",
                Mode.ExtrapClamped => $"Extrap-Clamped ({_parameter:F3}s)",
                Mode.Interp => $"Interp ({_parameter:F2})",
                Mode.InterpReparent => $"Interp-Reparent ({_parameter:F2})",
                Mode.InvalidStateRejected => "Invalid state rejected",
                _ => "None"
            };
        }
    }
}
