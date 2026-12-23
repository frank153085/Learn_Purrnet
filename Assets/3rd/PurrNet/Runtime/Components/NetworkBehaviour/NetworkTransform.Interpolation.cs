using System.Runtime.CompilerServices;
using UnityEngine;

namespace PurrNet
{
    public sealed partial class NetworkTransform
    {
        [DontPack]
        private struct InterpolationBuffers
        {
            private Interpolated<Vector3WithParent> _position;
            private Interpolated<QuaternionWithParent> _rotation;
            private Interpolated<ScaleWithParent> _scale;

            public bool hasPosition => _position != null;

            private static readonly LerpFunction<Vector3WithParent> PositionLerp = Vector3WithParent.Lerp;
            private static readonly LerpFunction<Vector3WithParent> PositionStep = Vector3WithParent.NoLerp;
            private static readonly LerpFunction<QuaternionWithParent> RotationLerp = QuaternionWithParent.Lerp;
            private static readonly LerpFunction<QuaternionWithParent> RotationStep = QuaternionWithParent.NoLerp;
            private static readonly LerpFunction<ScaleWithParent> ScaleLerp = ScaleWithParent.Lerp;
            private static readonly LerpFunction<ScaleWithParent> ScaleStep = ScaleWithParent.NoLerp;

            // Reuse the channels across pool cycles. A disabled channel keeps its old
            // storage, so reads must always respect the current sync flags.
            public void Reset(NetworkTransform nt, Transform parent, float delta, in NetworkTransformData data)
            {
                if (nt.syncPosition)
                {
                    var sample = nt.MakePositionSample(parent, data);
                    ResetChannel(ref _position, nt.interpolatePosition ? PositionLerp : PositionStep,
                        delta, sample, nt._buffer.maxBufferSize, nt._buffer.minBufferSize);
                }

                if (nt.syncRotation)
                {
                    var sample = nt._channels.syncRotation == SyncMode.World
                        ? new QuaternionWithParent(parent, false, nt._trs.rotation)
                        : new QuaternionWithParent(parent, true, nt._trs.localRotation);
                    ResetChannel(ref _rotation, nt.interpolateRotation ? RotationLerp : RotationStep,
                        delta, sample, nt._buffer.maxBufferSize, nt._buffer.minBufferSize);
                }

                if (nt.syncScale)
                {
                    var sample = new ScaleWithParent(parent, nt._trs.localScale);
                    ResetChannel(ref _scale, nt.interpolateScale ? ScaleLerp : ScaleStep,
                        delta, sample, nt._buffer.maxBufferSize, nt._buffer.minBufferSize);
                }
            }

            private static void ResetChannel<T>(ref Interpolated<T> channel, LerpFunction<T> lerp,
                float delta, T value, int max, int min)
            {
                if (channel == null)
                    channel = new Interpolated<T>(lerp, delta, value, max, min);
                else
                    channel.Reset(lerp, delta, value, max, min);
            }

            public void SetLimits(int min, int max)
            {
                SetLimits(_position, min, max);
                SetLimits(_rotation, min, max);
                SetLimits(_scale, min, max);
            }

            private static void SetLimits<T>(Interpolated<T> channel, int min, int max)
            {
                if (channel == null)
                    return;

                channel.minBufferSize = min;
                channel.maxBufferSize = max;
            }

            public int TicksBehind(NetworkTransform nt)
            {
                if (nt.syncPosition)
                    return _position.bufferSize;
                if (nt.syncRotation)
                    return _rotation.bufferSize;
                return nt.syncScale ? _scale.bufferSize : 0;
            }

            public bool IsSettled(NetworkTransform nt) =>
                (!nt.syncPosition || _position.bufferSize == 0) &&
                (!nt.syncRotation || _rotation.bufferSize == 0) &&
                (!nt.syncScale || _scale.bufferSize == 0);

            public void Apply(NetworkTransform nt, Transform parent, in NetworkTransformData data, bool teleport)
            {
                if (nt.syncPosition)
                    Apply(_position, nt.MakePositionSample(parent, data), teleport);

                if (nt.syncRotation)
                    Apply(_rotation, new QuaternionWithParent(parent, nt._channels.syncRotation == SyncMode.Local, data.rotation),
                        teleport);

                if (nt.syncScale)
                    Apply(_scale, new ScaleWithParent(parent, data.scale), teleport);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static void Apply<T>(Interpolated<T> channel, T sample, bool teleport)
            {
                if (teleport)
                    channel.Teleport(sample);
                else
                    channel.Add(sample);
            }

            public void SnapTargets(NetworkTransform nt, Vector3? position, Quaternion? rotation, Vector3? scale)
            {
                var parent = nt._trs.parent;
                if (nt.syncPosition && position.HasValue)
                {
                    if (nt._useAbsoluteFrame)
                        _position.Teleport(new Vector3WithParent(nt, nt.positionTransform,
                            nt.positionTransform.ToAbsolute(nt, position.Value)));
                    else
                        _position.Teleport(new Vector3WithParent(parent, nt._channels.syncPosition == SyncMode.Local, position.Value));
                }

                if (nt.syncRotation && rotation.HasValue)
                    _rotation.Teleport(new QuaternionWithParent(parent, nt._channels.syncRotation == SyncMode.Local, rotation.Value));
                if (nt.syncScale && scale.HasValue)
                    _scale.Teleport(new ScaleWithParent(parent, scale.Value));
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public Vector3WithParent AdvancePosition(float delta) => _position.Advance(delta);
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public QuaternionWithParent AdvanceRotation(float delta) => _rotation.Advance(delta);
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public ScaleWithParent AdvanceScale(float delta) => _scale.Advance(delta);
        }
    }
}
