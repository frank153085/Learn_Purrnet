using PurrNet.Packing;
using Unity.Mathematics;
using UnityEngine;

namespace PurrNet
{
    // Blends the difference between the old and new trajectory in a single reference frame.
    internal struct NetworkTransformCorrection
    {
        private const float CORRECTION_DECAY = 0.65f;
        // Larger displacements are intentional teleports and must snap.
        private const float MAX_SEAM_DISTANCE = 10f;

        private Vector3 _position;
        private Quaternion _rotation;
        private Vector3 _scale;
        private float _weight;
        private NetworkTransformFrame _frame;
        private NetworkID _parentId;
        private double3 _previousTarget;
        private bool _hasPreviousTarget;

        public bool active { get; private set; }
        public float weight => active ? _weight : 0f;
        public float positionMagnitude => _position.magnitude;

        public static bool IsTeleport(Vector3 offset) => offset.sqrMagnitude > MAX_SEAM_DISTANCE * MAX_SEAM_DISTANCE;

        public void Clear()
        {
            active = false;
            _hasPreviousTarget = false;
        }

        public void Seed(in NetworkTransformState state, Vector3 positionOffset, Quaternion rotationOffset)
        {
            SetOffset(state, positionOffset, rotationOffset, Vector3.zero);
            _hasPreviousTarget = false;
        }

        private void SetOffset(in NetworkTransformState state, Vector3 position, Quaternion rotation, Vector3 scale)
        {
            _position = position;
            _rotation = rotation;
            _scale = scale;
            _weight = 1f;
            _frame = state.frame;
            _parentId = state.parentId;
            active = true;
        }

        public void Capture(in NetworkTransformState old, in NetworkTransformState target)
        {
            if (active && !MatchesFrame(target))
                Clear();

            var posDelta = Vector3.zero;
            if (old.data.position.HasValue && target.data.position.HasValue)
            {
                var op = old.data.position.Value;
                var tp = target.data.position.Value;
                posDelta = new Vector3(op.x.value - tp.x.value, op.y.value - tp.y.value, op.z.value - tp.z.value);
            }
            else if (old.data.absolutePosition.HasValue && target.data.absolutePosition.HasValue)
            {
                var d = old.data.absolutePosition.Value - target.data.absolutePosition.Value;
                posDelta = new Vector3((float)d.x, (float)d.y, (float)d.z);
            }

            var oRot = old.data.rotation;
            var tRot = target.data.rotation;
            var rotDelta = new Quaternion(oRot.x, oRot.y, oRot.z, oRot.w).normalized *
                           Quaternion.Inverse(new Quaternion(tRot.x, tRot.y, tRot.z, tRot.w).normalized);

            var oScale = old.data.scale;
            var tScale = target.data.scale;
            var scaleDelta = new Vector3(oScale.x.value - tScale.x.value, oScale.y.value - tScale.y.value,
                oScale.z.value - tScale.z.value);

            if (active)
            {
                posDelta += _position;
                rotDelta = Quaternion.Slerp(Quaternion.identity, _rotation, _weight) * rotDelta;
                scaleDelta += _scale * _weight;
            }

            if (IsTeleport(posDelta))
            {
                Clear();
                return;
            }

            SetOffset(target, posDelta, rotDelta, scaleDelta);
        }

        private bool MatchesFrame(in NetworkTransformState target) =>
            target.frame == _frame && target.parentId.Equals(_parentId);

        public void Tick(ref NetworkTransformState target, float tickDelta)
        {
            if (!active)
                return;
            if (!MatchesFrame(target))
            {
                Clear();
                return;
            }

            DecayPosition(target, tickDelta);
            _weight *= CORRECTION_DECAY;
            if (_weight < 0.02f && _position.sqrMagnitude < 1e-8f)
                Clear();
            else
                ApplyCorrectionOffset(ref target);
        }

        private void DecayPosition(in NetworkTransformState target, float tickDelta)
        {
            double3 curTarget;
            if (target.data.position.HasValue)
            {
                var tp = target.data.position.Value;
                curTarget = new double3(tp.x.value, tp.y.value, tp.z.value);
            }
            else if (target.data.absolutePosition.HasValue)
            {
                curTarget = target.data.absolutePosition.Value;
            }
            else
            {
                _position = Vector3.zero;
                _hasPreviousTarget = false;
                return;
            }

            // Keep the first step small. For a moving target the speed cap prevents
            // a correction from playing the motion backwards. Once two successive
            // targets coincide, the remaining offset can decay at the normal rate.
            float limit = tickDelta * 0.25f;
            if (_hasPreviousTarget)
            {
                float step = (float)math.length(curTarget - _previousTarget);
                limit = step == 0f ? float.PositiveInfinity : Mathf.Max(limit, step);
            }
            _previousTarget = curTarget;
            _hasPreviousTarget = true;

            float distance = _position.magnitude;
            if (distance > 0f)
                _position *= Mathf.Max(CORRECTION_DECAY, 1f - limit / distance);
        }

        private void ApplyCorrectionOffset(ref NetworkTransformState target)
        {
            if (target.data.position.HasValue && _position != Vector3.zero)
            {
                var p = target.data.position.Value;
                var pos = new Vector3(p.x.value, p.y.value, p.z.value) + _position;
                target.data.position = (CompressedVector3)pos;
            }
            else if (target.data.absolutePosition.HasValue && _position != Vector3.zero)
            {
                var ap = target.data.absolutePosition.Value;
                target.data.absolutePosition = new double3(
                    ap.x + _position.x, ap.y + _position.y, ap.z + _position.z);
            }

            if (Mathf.Abs(_rotation.w) < 0.9999999f)
            {
                var r = target.data.rotation;
                var rot = Quaternion.Slerp(Quaternion.identity, _rotation, _weight) *
                          new Quaternion(r.x, r.y, r.z, r.w);
                r.x = new NormalizedFloat(rot.x);
                r.y = new NormalizedFloat(rot.y);
                r.z = new NormalizedFloat(rot.z);
                r.w = new NormalizedFloat(rot.w);
                target.data.rotation = r;
            }

            if (_scale != Vector3.zero)
            {
                var s = target.data.scale;
                var scale = new Vector3(s.x.value, s.y.value, s.z.value) + _scale * _weight;
                target.data.scale = scale;
            }
        }
    }
}
