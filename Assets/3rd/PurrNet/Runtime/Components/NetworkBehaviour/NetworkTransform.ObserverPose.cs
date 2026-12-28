using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Utils;
using Unity.Mathematics;
using UnityEngine;

namespace PurrNet
{
    public sealed partial class NetworkTransform
    {
        // An observer may have a transform, physics body and character controller at once.
        // Keep the frame's body selection and its fixed-step correction on the same pose.
        [DontPack]
        internal struct ObserverPose
        {
#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
            private enum Body : byte { None, Physics3D, Physics2D }

            private Body _body;
            public bool hasBody => _body != Body.None;
#endif
#if UNITY_PHYSICS_3D
            private Rigidbody _rb;
#endif
#if UNITY_PHYSICS_2D
            private Rigidbody2D _rb2d;
#endif
#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
            private Transform _positionParent;
            private Vector3 _positionAnchor;
            private bool _hasAbsolute;
            private double3 _absolute;
            private Transform _rotationParent;
            private Quaternion _rotationAnchor;
#endif
#if UNITY_PHYSICS_3D
            private CharacterController _controller;
#endif

            public void Bind(NetworkTransform nt)
            {
#if UNITY_PHYSICS_3D
                _rb = nt.GetComponent<Rigidbody>();
                _body = _rb ? Body.Physics3D : Body.None;
                _controller = nt.GetComponent<CharacterController>();
#elif UNITY_PHYSICS_2D
                _body = Body.None;
#endif
#if UNITY_PHYSICS_2D
                _rb2d = nt.GetComponent<Rigidbody2D>();
                // A 3D body takes priority when both physics modules are present.
                if (_rb2d && _body != Body.Physics3D)
                    _body = Body.Physics2D;
#endif
            }

            public bool IsDynamicBody()
            {
#if UNITY_PHYSICS_3D
                if (_body == Body.Physics3D && _rb && !_rb.isKinematic)
                    return true;
#endif
#if UNITY_PHYSICS_2D
                if (_body == Body.Physics2D && _rb2d && _rb2d.bodyType == RigidbodyType2D.Dynamic)
                    return true;
#endif
                return false;
            }

#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
            public void CapturePosition(NetworkTransform nt, Vector3 worldPosition)
            {
                var nparent = nt._channels.syncPosition == SyncMode.Local ? nt._trs.parent : null;
                _positionParent = nparent;
                _positionAnchor = nparent
                    ? nparent.InverseTransformPoint(worldPosition)
                    : worldPosition;
                _hasAbsolute = false;
            }

            private void CapturePosition(NetworkTransform nt, in Vector3WithParent sample)
            {
                CapturePosition(nt, sample.position);
                _hasAbsolute = sample.TryGetAbsolute(out _absolute);
            }

            private Vector3 ResolvePosition(NetworkTransform nt)
            {
                if (_hasAbsolute && nt.TryResolvePositionTransform(out var positionTrs))
                    return positionTrs.ToLocal(nt, _absolute);

                var nparent = _positionParent;
                return nt._channels.syncPosition == SyncMode.Local && nparent && nt._trs.parent == nparent
                    ? nparent.TransformPoint(_positionAnchor)
                    : nt.position;
            }

            public void CaptureRotation(NetworkTransform nt, Quaternion worldRotation)
            {
                var nparent = nt._channels.syncRotation == SyncMode.Local ? nt._trs.parent : null;
                _rotationParent = nparent;
                _rotationAnchor = nparent
                    ? Quaternion.Inverse(nparent.rotation) * worldRotation
                    : worldRotation;
            }

            private Quaternion ResolveRotation(NetworkTransform nt)
            {
                var nparent = _rotationParent;
                return nt._channels.syncRotation == SyncMode.Local && nparent && nt._trs.parent == nparent
                    ? nparent.rotation * _rotationAnchor
                    : nt.rotation;
            }

            public void Stabilize(NetworkTransform nt)
            {
#if UNITY_PHYSICS_3D
                StabilizeRigidbody(nt);
#endif
#if UNITY_PHYSICS_2D
                StabilizeRigidbody2D(nt);
#endif
            }
#endif

#if UNITY_PHYSICS_3D
            private void StabilizeRigidbody(NetworkTransform nt)
            {
                if (nt._control.isLocal || _body != Body.Physics3D || !_rb)
                    return;

                if (nt._resting && _rb.IsSleeping())
                    return;

                var targetPosition = nt.syncPosition ? ResolvePosition(nt) : nt.position;
                var targetRotation = nt.syncRotation ? ResolveRotation(nt) : nt.rotation;

                float positionTolerance = nt.positionTolerance;
                ApplyObserverRigidbodyPose(
                    _rb, nt.syncPosition, targetPosition, nt.syncRotation, targetRotation,
                    positionTolerance * positionTolerance, nt.rotationTolerance);

                if (nt._resting && !_rb.isKinematic)
                    _rb.Sleep();
            }
#endif

#if UNITY_PHYSICS_2D
            private void StabilizeRigidbody2D(NetworkTransform nt)
            {
                if (nt._control.isLocal || _body != Body.Physics2D || !_rb2d)
                    return;

                if (nt._resting && _rb2d.IsSleeping())
                    return;

                var targetPosition = nt.syncPosition ? ResolvePosition(nt) : nt.position;
                var targetRotation = nt.syncRotation ? ResolveRotation(nt) : nt.rotation;

                float positionTolerance = nt.positionTolerance;
                ApplyObserverRigidbodyPose(
                    _rb2d, nt.syncPosition, targetPosition, nt.syncRotation, targetRotation,
                    positionTolerance * positionTolerance, nt.rotationTolerance);

                if (nt._resting && _rb2d.bodyType == RigidbodyType2D.Dynamic)
                    _rb2d.Sleep();
            }
#endif

            public void Apply(NetworkTransform nt)
            {
#if UNITY_PHYSICS_3D
                bool hasRigidbody = _body == Body.Physics3D && _rb;
#endif
#if UNITY_PHYSICS_2D
                bool hasRigidbody2D = _body == Body.Physics2D && _rb2d;
#endif

                var worldPos = nt.position;
                var worldRot = nt.rotation;
                float positionTolerance = nt.positionTolerance;
                float positionToleranceSqr = positionTolerance * positionTolerance;
                float rotationTolerance = nt.rotationTolerance;
                bool applyTransformPosition = false;
                bool applyTransformRotation = false;

                if (nt.syncPosition)
                {
                    var positionSample = nt._buffers.AdvancePosition(Time.unscaledDeltaTime);
                    worldPos = positionSample.position;
#if UNITY_PHYSICS_3D
                    if (hasRigidbody)
                        SetPosition(_rb, worldPos, positionToleranceSqr);
#endif
#if UNITY_PHYSICS_2D
                    if (hasRigidbody2D)
                        SetPosition(_rb2d, worldPos, positionToleranceSqr);
#endif
                    applyTransformPosition =
                        (nt._trs.position - worldPos).sqrMagnitude > positionToleranceSqr;
                    nt.position = worldPos;
#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
                    CapturePosition(nt, in positionSample);
#endif
                }

                if (nt.syncRotation)
                {
                    worldRot = nt._buffers.AdvanceRotation(Time.unscaledDeltaTime).rotation;
#if UNITY_PHYSICS_3D
                    if (hasRigidbody)
                        SetRotation(_rb, worldRot, rotationTolerance);
#endif
#if UNITY_PHYSICS_2D
                    if (hasRigidbody2D)
                        SetRotation(_rb2d, worldRot, rotationTolerance);
#endif
                    applyTransformRotation = HasRotationChanged(nt._trs.rotation, worldRot, rotationTolerance);
                    nt.rotation = worldRot;
#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
                    CaptureRotation(nt, worldRot);
#endif
                }

#if UNITY_PHYSICS_3D
                bool correctControllerPose = MoveController(nt, hasRigidbody, worldPos, positionToleranceSqr,
                    ref applyTransformPosition);
#endif
                if (applyTransformPosition && applyTransformRotation)
                    nt._trs.SetPositionAndRotation(worldPos, worldRot);
                else if (applyTransformPosition)
                    nt._trs.position = worldPos;
                else if (applyTransformRotation)
                    nt._trs.rotation = worldRot;

                if (nt.syncScale)
                {
                    var worldScale = nt._buffers.AdvanceScale(Time.unscaledDeltaTime).scale;
                    var parentTrs = nt._trs.parent;
                    var ls = parentTrs ? parentTrs.GetLocalScale(worldScale) : worldScale;
                    if (!nt._trs.localScale.Equals(ls))
                        nt._trs.localScale = ls;
                    nt.localScale = ls;
                }

#if UNITY_PHYSICS_3D
                // An observer must still reach the received pose when Move clips against local
                // geometry or ignores a small delta. Sync its corrected transform without
                // disabling the controller or changing its collision/movement configuration.
                if (correctControllerPose)
                    Physics.SyncTransforms();
#endif
            }

#if UNITY_PHYSICS_3D
            private bool MoveController(NetworkTransform nt, bool hasRigidbody, Vector3 worldPos,
                float positionToleranceSqr, ref bool applyTransformPosition)
            {
                bool syncController = !hasRigidbody && nt._buffer.characterControllerPatch &&
                                      _controller && _controller.enabled && _controller.gameObject.activeInHierarchy;
                if (syncController && applyTransformPosition)
                {
                    // Toggling enabled recreates the controller and its trigger contacts every
                    // frame, including while standing still. Move keeps those contacts alive.
                    _controller.Move(worldPos - nt._trs.position);
                    applyTransformPosition =
                        (nt._trs.position - worldPos).sqrMagnitude > positionToleranceSqr;
                }
                return syncController && applyTransformPosition;
            }
#endif

            private const float POSE_VECTOR_EPSILON_SQR = DEFAULT_POSITION_TOLERANCE * DEFAULT_POSITION_TOLERANCE;
#if UNITY_PHYSICS_2D
            private const float RIGIDBODY_2D_ROTATION_EPSILON = 0.005f;
#endif

            private static bool HasRotationChanged(Quaternion current, Quaternion target, float tolerance)
            {
                float dot = Mathf.Abs(Quaternion.Dot(current, target));
                if (tolerance <= 0f)
                    return dot <= 0.999999f;
                float cosHalf = Mathf.Cos(tolerance * 0.5f * Mathf.Deg2Rad);
                return dot < cosHalf;
            }

#if UNITY_PHYSICS_3D
            private static void SetPosition(Rigidbody body, Vector3 targetPosition, float positionToleranceSqr)
            {
                if ((body.position - targetPosition).sqrMagnitude > positionToleranceSqr)
                    body.position = targetPosition;
            }

            private static void SetRotation(Rigidbody body, Quaternion targetRotation, float rotationTolerance)
            {
                if (HasRotationChanged(body.rotation, targetRotation, rotationTolerance))
                    body.rotation = targetRotation;
            }

            private static void ApplyObserverRigidbodyPose(
                Rigidbody body, bool applyPosition, Vector3 targetPosition,
                bool applyRotation, Quaternion targetRotation,
                float positionToleranceSqr = POSE_VECTOR_EPSILON_SQR, float rotationTolerance = 0f)
            {
                if (!body)
                    return;

                if (applyPosition)
                    SetPosition(body, targetPosition, positionToleranceSqr);
                if (applyRotation)
                    SetRotation(body, targetRotation, rotationTolerance);

                if (body.isKinematic)
                    return;

                if (applyPosition)
                {
                    NetworkRigidbodyPhysics.SetLinearVelocity(body, Vector3.zero);

                    var accumulatedForce = body.GetAccumulatedForce();
                    body.AddForce(-accumulatedForce, ForceMode.Force);
                    if (body.useGravity)
                        body.AddForce(-Physics.gravity, ForceMode.Acceleration);
                }

                if (applyRotation)
                {
                    NetworkRigidbodyPhysics.SetAngularVelocity(body, Vector3.zero);

                    var accumulatedTorque = body.GetAccumulatedTorque();
                    body.AddTorque(-accumulatedTorque, ForceMode.Force);
                }
            }
#endif

#if UNITY_PHYSICS_2D
            private static void SetPosition(Rigidbody2D body, Vector3 targetPosition, float positionToleranceSqr)
            {
                var worldPosition = new Vector2(targetPosition.x, targetPosition.y);
                if ((body.position - worldPosition).sqrMagnitude > positionToleranceSqr)
                    body.position = worldPosition;
            }

            private static void SetRotation(Rigidbody2D body, Quaternion targetRotation, float rotationTolerance)
            {
                float worldRotation = targetRotation.eulerAngles.z;
                if (Mathf.Abs(Mathf.DeltaAngle(body.rotation, worldRotation)) >
                    Mathf.Max(rotationTolerance, RIGIDBODY_2D_ROTATION_EPSILON))
                    body.rotation = worldRotation;
            }

            private static void ApplyObserverRigidbodyPose(
                Rigidbody2D body, bool applyPosition, Vector3 targetPosition,
                bool applyRotation, Quaternion targetRotation,
                float positionToleranceSqr = POSE_VECTOR_EPSILON_SQR, float rotationTolerance = 0f)
            {
                if (!body)
                    return;

                if (applyPosition)
                    SetPosition(body, targetPosition, positionToleranceSqr);
                if (applyRotation)
                    SetRotation(body, targetRotation, rotationTolerance);

                if (body.bodyType != RigidbodyType2D.Dynamic)
                    return;

                if (applyPosition)
                {
                    body.totalForce = Vector2.zero;
#if UNITY_6000_0_OR_NEWER
                    body.linearVelocity = Vector2.zero;
#else
                    body.velocity = Vector2.zero;
#endif
                    if (!Mathf.Approximately(body.gravityScale, 0f))
                        body.AddForce(
                            -Physics2D.gravity * (body.gravityScale * body.mass),
                            ForceMode2D.Force);
                }

                if (applyRotation)
                {
                    body.angularVelocity = 0f;
                    body.totalTorque = 0f;
                }
            }
#endif
        }
    }
}
