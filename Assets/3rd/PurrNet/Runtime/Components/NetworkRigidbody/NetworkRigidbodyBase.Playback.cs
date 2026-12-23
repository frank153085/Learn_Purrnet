using UnityEngine;

namespace PurrNet
{
    // Each receiver keeps a single history and its sampling diagnostics. The target
    // stays on the body because authority changes and teleports also write to it.
    [DontPack]
    internal struct RigidbodyPlayback
    {
        private RigidbodySnapshotBuffer _snapshots;
        public RigidbodySampleDiagnostics diagnostics;

        public int count => _snapshots.count;
        public ref readonly TimestampedSnapshot this[int index] => ref _snapshots[index];
        public double span => count < 2 ? 0 : _snapshots[count - 1].time - _snapshots[0].time;

        public static RigidbodyPlayback Create() => new RigidbodyPlayback
        {
            _snapshots = RigidbodySnapshotBuffer.Create(),
            diagnostics = RigidbodySampleDiagnostics.Empty
        };

        public void Clear(ref RigidbodyCorrectionState correction)
        {
            _snapshots.Clear();
            correction.ResetTimers();
        }

        public void Push(NetworkRigidbodyBase body, ref RigidbodyCorrectionState correction, in RigidbodyStateData data,
            Transform parentTrs, double now)
        {
            if (_snapshots.count > 0 && _snapshots.StartsNewTimeline(data.time, now, body.interpolationDelay))
                Clear(ref correction);

            var snapshotTime = _snapshots.MapToLocalTimeline(data.time, now);
            var syncPos = body.ExtractSyncPosition(data.positionFrame, data.position, data.absolutePosition);
            _snapshots.Push(new TimestampedSnapshot
            {
                time = snapshotTime,
                position = syncPos,
                positionFrame = data.positionFrame,
                rotation = data.rotation,
                linearVelocity = data.linearVelocity,
                angularVelocity = data.angularVelocity,
                parent = parentTrs
            });

            diagnostics.RecordRaw(syncPos, parentTrs, data.positionFrame);
        }

        public void DiscardUnavailableSnapshots(ref RigidbodyCorrectionState correction)
        {
            // A Transform can become Unity-null after its snapshot was accepted. Drop the
            // unusable history, keeping any later states that already use a resolved frame.
            for (int i = _snapshots.count - 1; i >= 0; i--)
            {
                ref readonly var snapshot = ref _snapshots[i];
                if (NetworkRigidbodyBase.IsPositionFrameAvailable(snapshot.positionFrame, snapshot.parent))
                    continue;

                _snapshots.DiscardThrough(i);
                if (_snapshots.count == 0)
                    correction.ResetTimers();
                diagnostics.WaitForFrame();
                break;
            }
        }
    }

    public abstract partial class NetworkRigidbodyBase
    {
        // Sampling needs the body's private frame converters, including user-provided transforms.
        private static class SnapshotSampler
        {
            public static void Tick(NetworkRigidbodyBase body)
            {
                ref var target = ref body._target;
                Sample(body);
                ref var diagnostics = ref body._playback.diagnostics;
                diagnostics.prePredictionTarget = target.position;

                if (body._smoothing.predictionFactor > 0f)
                {
                    float compensation = body.interpolationDelay * body._smoothing.predictionFactor;
                    target.position += ToD3(target.linearVelocity * compensation);
                    diagnostics.predictionOffset = compensation;
                }
                else
                {
                    diagnostics.predictionOffset = 0f;
                }
            }

            public static void Sample(NetworkRigidbodyBase body)
            {
                ref var target = ref body._target;
                ref var history = ref body._playback;
                ref var diagnostics = ref history.diagnostics;
                history.DiscardUnavailableSnapshots(ref body._correction);

                if (history.count == 0)
                    return;

                if (history.count == 1)
                {
                    target.Adopt(history[0]);
                    diagnostics.UseSingle();
                    return;
                }

                double renderTime = clockNow - body.interpolationDelay;

                ref readonly var oldest = ref history[0];
                ref readonly var newest = ref history[history.count - 1];

                if (renderTime <= oldest.time)
                {
                    target.Adopt(oldest);
                    diagnostics.ClampToOldest();
                    return;
                }

                if (renderTime >= newest.time)
                {
                    float overshoot = (float)(renderTime - newest.time);
                    float maxExtrapolation = Mathf.Max(0f, body._smoothing.maxExtrapolationDuration);
                    float extrapolationTime = Mathf.Min(overshoot, maxExtrapolation);
                    bool clamped = overshoot > maxExtrapolation;

                    target.position = newest.position + ToD3(newest.linearVelocity * extrapolationTime);
                    target.rotation = IntegrateRotation(newest.rotation, GetExtrapolationAngularVelocity(ref history, newest), extrapolationTime);
                    target.linearVelocity = clamped ? Vector3.zero : newest.linearVelocity;
                    target.angularVelocity = clamped ? Vector3.zero : newest.angularVelocity;
                    target.parent = newest.parent;
                    target.positionFrame = newest.positionFrame;
                    diagnostics.RecordExtrapolation(clamped, overshoot, extrapolationTime);
                    return;
                }

                for (int i = 0; i < history.count - 1; i++)
                {
                    if (renderTime >= history[i].time && renderTime <= history[i + 1].time)
                    {
                        // Keep the chosen pair stable across calls to a user position transform.
                        var a = history[i];
                        var b = history[i + 1];
                        float span = (float)(b.time - a.time);
                        if (span < 0.0001f)
                        {
                            target.Adopt(b);
                            return;
                        }

                        float t = (float)(renderTime - a.time) / span;
                        HermiteInterpolate(body, a, b, span, t);
                        diagnostics.RecordInterpolation(a.parent == b.parent, t);
                        return;
                    }
                }

                target.Adopt(newest);
            }

            /// <summary>
            /// Angular velocity to extrapolate the newest snapshot with. Bodies rotated kinematically
            /// (MoveRotation, direct rotation writes) report a zero angular velocity, so the rotation
            /// derivative is recovered from the snapshot stream instead of stalling until the next packet.
            /// </summary>
            private static Vector3 GetExtrapolationAngularVelocity(ref RigidbodyPlayback history,
                TimestampedSnapshot newest)
            {
                if (newest.angularVelocity.sqrMagnitude > 1e-6f)
                    return newest.angularVelocity;

                if (history.count < 2)
                    return Vector3.zero;

                ref readonly var previous = ref history[history.count - 2];
                if (previous.parent != newest.parent || previous.positionFrame != newest.positionFrame)
                    return Vector3.zero;

                float span = (float)(newest.time - previous.time);
                if (span < 0.0001f)
                    return Vector3.zero;

                return GetRotationDerivative(previous.rotation, newest.rotation, span);
            }

            /// <summary>
            /// Target angular velocity for the correction spring's feedforward term. Kinematically
            /// rotated bodies report zero, which would leave the spring chasing a moving target on
            /// the proportional term alone, so it falls back to the snapshot pair's rotation derivative.
            /// </summary>
            private static Vector3 ResolveInterpolatedAngularVelocity(TimestampedSnapshot a, TimestampedSnapshot b, float dt, float t)
            {
                var lerped = Vector3.Lerp(a.angularVelocity, b.angularVelocity, t);
                if (lerped.sqrMagnitude > 1e-6f || dt < 0.0001f)
                    return lerped;

                return GetRotationDerivative(a.rotation, b.rotation, dt);
            }

            private static Vector3 GetRotationDerivative(Quaternion from, Quaternion to, float dt)
            {
                var delta = to * Quaternion.Inverse(from);
                delta.ToAngleAxis(out float angle, out Vector3 axis);

                if (float.IsNaN(axis.x) || axis.sqrMagnitude < 0.001f)
                    return Vector3.zero;

                if (angle > 180f)
                    angle -= 360f;

                return axis * (angle * Mathf.Deg2Rad / dt);
            }

            private static Quaternion IntegrateRotation(Quaternion rotation, Vector3 angularVelocity, float time)
            {
                if (time <= 0f)
                    return rotation;

                float magnitude = angularVelocity.magnitude;
                if (magnitude < 1e-5f)
                    return rotation;

                return Quaternion.AngleAxis(magnitude * time * Mathf.Rad2Deg, angularVelocity / magnitude) * rotation;
            }

            private static void HermiteInterpolate(NetworkRigidbodyBase body, TimestampedSnapshot a, TimestampedSnapshot b,
                float dt, float t)
            {
                ref var target = ref body._target;
                float t2 = t * t;
                float t3 = t2 * t;

                float h00 = 2f * t3 - 3f * t2 + 1f;
                float h10 = t3 - 2f * t2 + t;
                float h01 = -2f * t3 + 3f * t2;
                float h11 = t3 - t2;

                if (a.parent == b.parent && a.positionFrame == b.positionFrame)
                {
                    target.position = h00 * a.position
                                    + ToD3(a.linearVelocity * (h10 * dt))
                                    + h01 * b.position
                                    + ToD3(b.linearVelocity * (h11 * dt));

                    target.linearVelocity = Vector3.Lerp(a.linearVelocity, b.linearVelocity, t);
                    target.rotation = Quaternion.Slerp(a.rotation, b.rotation, t);
                    target.angularVelocity = ResolveInterpolatedAngularVelocity(a, b, dt, t);
                    target.parent = a.parent;
                    target.positionFrame = a.positionFrame;
                }
                else
                {
                    if (!body.TryToWorldPosition(a.position, a.parent, a.positionFrame, out var aWorldPos) ||
                        !body.TryToWorldPosition(b.position, b.parent, b.positionFrame, out var bWorldPos))
                        return;
                    Vector3 aWorldLinVel = body.ToWorldLinearVelocity(a.linearVelocity, a.parent, aWorldPos);
                    Vector3 bWorldLinVel = body.ToWorldLinearVelocity(b.linearVelocity, b.parent, bWorldPos);
                    Quaternion aWorldRot = body.ToWorldRotation(a.rotation, a.parent);
                    Quaternion bWorldRot = body.ToWorldRotation(b.rotation, b.parent);
                    Vector3 aWorldAngVel = body.ToWorldAngularVelocity(a.angularVelocity, a.parent);
                    Vector3 bWorldAngVel = body.ToWorldAngularVelocity(b.angularVelocity, b.parent);

                    Vector3 worldResult = h00 * aWorldPos
                                        + aWorldLinVel * (h10 * dt)
                                        + h01 * bWorldPos
                                        + bWorldLinVel * (h11 * dt);
                    target.position = body.WorldToSyncNoParent(worldResult);

                    target.linearVelocity = Vector3.Lerp(aWorldLinVel, bWorldLinVel, t);
                    target.rotation = Quaternion.Slerp(aWorldRot, bWorldRot, t);
                    target.angularVelocity = Vector3.Lerp(aWorldAngVel, bWorldAngVel, t);
                    target.parent = null;
                    target.positionFrame = body.GetPositionFrame(null);
                }
            }
        }
    }
}
