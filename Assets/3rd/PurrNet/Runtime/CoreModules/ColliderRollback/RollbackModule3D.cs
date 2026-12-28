#if UNITY_PHYSICS_3D
using UnityEngine;

namespace PurrNet.Modules
{
    public partial class RollbackModule
    {
        private static class QueryBuffers3D
        {
            internal static readonly RaycastHit[] hits = new RaycastHit[1024];
            internal static readonly Collider[] colliders = new Collider[1024];
            static QueryBuffers3D() { }
        }

        /// <summary>
        /// Casts a sphere against the scene and the recorded poses of tracked colliders.
        /// </summary>
        public int SphereCast(double preciseTick, Ray ray, float radius,
            RaycastHit[] raycastHits, float maxDistance = float.PositiveInfinity,
            int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
                return 0;
            Physics.SyncTransforms();
            int hitCount = _physicsScene.SphereCast(ray.origin, radius, ray.direction, raycastHits, maxDistance, layerMask, queryTriggers);
            hitCount = RemoveTracked(hitCount, raycastHits);
            var query = new HistoricalQuery3D(_index3D, preciseTick, layerMask, queryTriggers);
            return query.SphereCasts(ray, radius, raycastHits, maxDistance, hitCount);
        }

        /// <summary>
        /// Performs a sphere cast at the given position with the given radius.
        /// </summary>
        public bool SphereCast(double preciseTick, Ray ray, float radius,
            out RaycastHit hit, float maxDistance = float.PositiveInfinity,
            int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
            {
                hit = default;
                return false;
            }

            int hitCount = SphereCast(preciseTick, ray, radius, QueryBuffers3D.hits, maxDistance, layerMask, queryTriggers);

            return SelectClosestHit(QueryBuffers3D.hits, hitCount, out hit);
        }

        public int BoxCast(double preciseTick, Ray ray, Vector3 halfExtents, Quaternion orientation,
            RaycastHit[] raycastHits, float maxDistance = float.PositiveInfinity,
            int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
                return 0;

            Physics.SyncTransforms();
            int hitCount = _physicsScene.BoxCast(ray.origin, halfExtents, ray.direction, raycastHits, orientation, maxDistance, layerMask, queryTriggers);
            hitCount = RemoveTracked(hitCount, raycastHits);
            var query = new HistoricalQuery3D(_index3D, preciseTick, layerMask, queryTriggers);
            return query.BoxCasts(ray, halfExtents, orientation, raycastHits, maxDistance, hitCount);
        }

        public bool BoxCast(double preciseTick, Ray ray, Vector3 halfExtents, Quaternion orientation,
            out RaycastHit hit, float maxDistance = float.PositiveInfinity,
            int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
            {
                hit = default;
                return false;
            }

            int hitCount = BoxCast(preciseTick, ray, halfExtents, orientation, QueryBuffers3D.hits, maxDistance, layerMask, queryTriggers);

            return SelectClosestHit(QueryBuffers3D.hits, hitCount, out hit);
        }

        public int CapsuleCast(double preciseTick, Vector3 point1, Vector3 point2, Vector3 direction, float radius,
            RaycastHit[] raycastHits, float maxDistance = float.PositiveInfinity,
            int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
                return 0;

            Physics.SyncTransforms();
            int hitCount = _physicsScene.CapsuleCast(point1, point2, radius, direction, raycastHits, maxDistance, layerMask, queryTriggers);
            hitCount = RemoveTracked(hitCount, raycastHits);
            var query = new HistoricalQuery3D(_index3D, preciseTick, layerMask, queryTriggers);
            return query.CapsuleCasts(point1, point2, radius, direction, raycastHits, maxDistance, hitCount);
        }

        public bool CapsuleCast(double preciseTick, Vector3 point1, Vector3 point2, Vector3 direction, float radius,
            out RaycastHit hit, float maxDistance = float.PositiveInfinity,
            int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
            {
                hit = default;
                return false;
            }

            int hitCount = CapsuleCast(preciseTick, point1, point2, direction, radius, QueryBuffers3D.hits, maxDistance, layerMask, queryTriggers);

            return SelectClosestHit(QueryBuffers3D.hits, hitCount, out hit);
        }

        /// <summary>
        /// Performs a sphere overlap check at the given position with the given radius.
        /// </summary>
        public int SphereOverlap(double preciseTick, Vector3 origin, float radius,
            Collider[] hits, int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
                return 0;

            Physics.SyncTransforms();
            int hitCount = _physicsScene.OverlapSphere(origin, radius, hits, layerMask, queryTriggers);
            hitCount = _index3D.RemoveTracked(hitCount, hits);
            var query = new HistoricalQuery3D(_index3D, preciseTick, layerMask, queryTriggers);
            return query.SphereOverlaps(origin, radius, hits, hitCount);
        }

        /// <summary>
        /// Performs a sphere overlap check at the given position with the given radius.
        /// </summary>
        public bool CheckSphere(double preciseTick, Vector3 origin, float radius, int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
                return false;

            int hitCount = SphereOverlap(preciseTick, origin, radius, QueryBuffers3D.colliders, layerMask, queryTriggers);

            return hitCount > 0;
        }

        public int BoxOverlap(double preciseTick, Vector3 origin, Vector3 halfExtents, Quaternion orientation,
            Collider[] hits, int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
                return 0;

            Physics.SyncTransforms();
            int hitCount = _physicsScene.OverlapBox(origin, halfExtents, hits, orientation, layerMask, queryTriggers);
            hitCount = _index3D.RemoveTracked(hitCount, hits);
            var query = new HistoricalQuery3D(_index3D, preciseTick, layerMask, queryTriggers);
            return query.BoxOverlaps(origin, halfExtents, orientation, hits, hitCount);
        }

        public bool CheckBox(double preciseTick, Vector3 origin, Vector3 halfExtents, Quaternion orientation,
            int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
                return false;

            int hitCount = BoxOverlap(preciseTick, origin, halfExtents, orientation, QueryBuffers3D.colliders, layerMask,
                queryTriggers);

            return hitCount > 0;
        }

        public int CapsuleOverlap(double preciseTick, Vector3 point1, Vector3 point2, float radius,
            Collider[] hits, int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
                return 0;

            Physics.SyncTransforms();
            int hitCount = _physicsScene.OverlapCapsule(point1, point2, radius, hits, layerMask, queryTriggers);
            hitCount = _index3D.RemoveTracked(hitCount, hits);
            var query = new HistoricalQuery3D(_index3D, preciseTick, layerMask, queryTriggers);
            return query.CapsuleOverlaps(point1, point2, radius, hits, hitCount);
        }

        public bool CheckCapsule(double preciseTick, Vector3 point1, Vector3 point2, float radius,
            int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
                return false;

            int hitCount = CapsuleOverlap(preciseTick, point1, point2, radius, QueryBuffers3D.colliders, layerMask, queryTriggers);

            return hitCount > 0;
        }

        /// <summary>
        /// Casts a ray, from point origin, in direction direction, of length maxDistance, against all colliders in the scene.
        /// </summary>
        public int Raycast(double preciseTick, Ray ray, RaycastHit[] raycastHits,
            float maxDistance = float.PositiveInfinity,
            int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
                return 0;

            Physics.SyncTransforms();
            int hitCount = _physicsScene.Raycast(ray.origin, ray.direction, raycastHits, maxDistance, layerMask,
                queryTriggers);
            hitCount = RemoveTracked(hitCount, raycastHits);
            var query = new HistoricalQuery3D(_index3D, preciseTick, layerMask, queryTriggers);
            return query.Raycasts(ray, raycastHits, maxDistance, hitCount);
        }

        /// <summary>
        /// Casts a ray, from point origin, in direction direction, of length maxDistance, against all colliders in the scene.
        /// </summary>
        public bool Raycast(double preciseTick, Ray ray, out RaycastHit hit,
            float maxDistance = float.PositiveInfinity,
            int layerMask = Physics.AllLayers,
            QueryTriggerInteraction queryTriggers = QueryTriggerInteraction.UseGlobal)
        {
            if (!_physicsScene.IsValid())
            {
                hit = default;
                return false;
            }

            int hitCount = Raycast(preciseTick, ray, QueryBuffers3D.hits, maxDistance, layerMask, queryTriggers);

            return SelectClosestHit(QueryBuffers3D.hits, hitCount, out hit);
        }

        private static bool SelectClosestHit(RaycastHit[] hits, int hitCount, out RaycastHit hit)
        {
            if (hitCount <= 0)
            {
                hit = default;
                return false;
            }

            hit = hits[0];
            for (int i = 1; i < hitCount; i++)
            {
                if (hits[i].distance < hit.distance)
                    hit = hits[i];
            }

            return true;
        }

        private int RemoveTracked(int hitCount, RaycastHit[] hits)
        {
            for (var i = 0; i < hitCount; i++)
            {
                var col = hits[i].collider;
                if (col && _index3D.Contains(col))
                    hits[i--] = hits[--hitCount];
            }

            return hitCount;
        }

        // Live results already occupy the prefix. Append eligible historical hits in registration order.
        [DontPack]
        private readonly struct HistoricalQuery3D
        {
            private readonly ColliderIndex<Collider, ColliderHistory3D> _histories;
            private readonly double _tick;
            private readonly int _count;
            private readonly int _layerMask;
            private readonly bool _includeTriggers;

            public HistoricalQuery3D(ColliderIndex<Collider, ColliderHistory3D> histories, double tick,
                int layerMask, QueryTriggerInteraction triggers)
            {
                _histories = histories;
                _count = histories.Count;
                _tick = tick;
                _layerMask = layerMask;
                _includeTriggers = triggers == QueryTriggerInteraction.UseGlobal
                    ? Physics.queriesHitTriggers : triggers != QueryTriggerInteraction.Ignore;
            }

            private bool TryGetState(ColliderHistory3D history, out Collider col, out Collider3DState state)
            {
                state = default;
                col = history.collider;
                if (!col || (!_includeTriggers && col.isTrigger) || ((1 << col.gameObject.layer) & _layerMask) == 0)
                    return false;

                return history.TrySample(_tick, out state) && state.enabled;
            }

            public int SphereOverlaps(Vector3 origin, float radius, Collider[] hits, int hitCount)
            {
                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    if (!history.MayOverlap(_tick, origin, radius) ||
                        !TryGetState(history, out var col, out var state))
                        continue;

                    var trs = col.transform;
                    TransformPos(origin, state, trs, out var transformedOrigin);

                    if (col.OverlapSphere(transformedOrigin, radius))
                    {
                        hits[hitCount++] = col;
                    }
                }

                return hitCount;
            }

            public int BoxOverlaps(Vector3 origin, Vector3 halfExtents, Quaternion orientation,
                Collider[] hits, int hitCount)
            {
                float inflation = halfExtents.magnitude;

                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    if (!history.MayOverlap(_tick, origin, inflation) ||
                        !TryGetState(history, out var col, out var state))
                        continue;

                    var trs = col.transform;
                    TransformPos(origin, state, trs, out var transformedOrigin);
                    var transformedOrientation = trs.rotation * Quaternion.Inverse(state.rotation) * orientation;

                    if (col.OverlapBox(transformedOrigin, halfExtents, transformedOrientation))
                    {
                        hits[hitCount++] = col;
                    }
                }

                return hitCount;
            }

            public int CapsuleOverlaps(Vector3 point1, Vector3 point2, float radius,
                Collider[] hits, int hitCount)
            {
                var mid = (point1 + point2) * 0.5f;
                float inflation = radius + (point2 - point1).magnitude * 0.5f;

                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    if (!history.MayOverlap(_tick, mid, inflation) ||
                        !TryGetState(history, out var col, out var state))
                        continue;

                    var trs = col.transform;
                    TransformPos(point1, state, trs, out var p1);
                    TransformPos(point2, state, trs, out var p2);

                    if (col.OverlapCapsule(p1, p2, radius))
                    {
                        hits[hitCount++] = col;
                    }
                }

                return hitCount;
            }

            public int SphereCasts(Ray ray, float radius, RaycastHit[] hits, float maxDistance, int hitCount)
            {
                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    if (!history.MayHitRay(_tick, ray, maxDistance, radius) ||
                        !TryGetState(history, out var col, out var state))
                        continue;

                    var trs = col.transform;
                    TransformRay(ray, state, trs, out var transformedRay);

                    if (col.SphereCast(transformedRay, radius, out var hit, maxDistance))
                    {
                        TransformHitBack(ref hit, state, trs);
                        hits[hitCount++] = hit;
                    }
                }

                return hitCount;
            }

            public int BoxCasts(Ray ray, Vector3 halfExtents, Quaternion orientation,
                RaycastHit[] hits, float maxDistance, int hitCount)
            {
                float inflation = halfExtents.magnitude;

                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    if (!history.MayHitRay(_tick, ray, maxDistance, inflation) ||
                        !TryGetState(history, out var col, out var state))
                        continue;

                    var trs = col.transform;
                    TransformRay(ray, state, trs, out var transformedRay);
                    var transformedOrientation = trs.rotation * Quaternion.Inverse(state.rotation) * orientation;

                    if (col.BoxCast(transformedRay, halfExtents, transformedOrientation, out var hit, maxDistance))
                    {
                        TransformHitBack(ref hit, state, trs);
                        hits[hitCount++] = hit;
                    }
                }

                return hitCount;
            }

            public int CapsuleCasts(Vector3 point1, Vector3 point2, float radius, Vector3 direction,
                RaycastHit[] hits, float maxDistance, int hitCount)
            {
                var checkRay = new Ray((point1 + point2) * 0.5f, direction);
                float inflation = radius + (point2 - point1).magnitude * 0.5f;

                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    if (!history.MayHitRay(_tick, checkRay, maxDistance, inflation) ||
                        !TryGetState(history, out var col, out var state))
                        continue;

                    var trs = col.transform;
                    TransformCapsule(point1, point2, direction, state, trs, out var p1, out var p2, out var dir);

                    if (col.CapsuleCast(p1, p2, radius, dir, out var hit, maxDistance))
                    {
                        TransformHitBack(ref hit, state, trs);
                        hits[hitCount++] = hit;
                    }
                }

                return hitCount;
            }

            public int Raycasts(Ray ray, RaycastHit[] hits, float maxDistance, int hitCount)
            {
                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    if (!history.MayHitRay(_tick, ray, maxDistance, 0f) ||
                        !TryGetState(history, out var col, out var state))
                        continue;

                    var trs = col.transform;
                    float distanceScale = TransformRay(ray, state, trs, out var transformedRay);
                    // Unity normalizes the transformed ray. Keep the query limit and
                    // reported distance in the same units as untracked world hits.
                    if (distanceScale > 0f && !float.IsInfinity(distanceScale) &&
                        col.Raycast(transformedRay, out var hit, maxDistance * distanceScale))
                    {
                        hit.distance /= distanceScale;
                        TransformHitBack(ref hit, state, trs);
                        hits[hitCount++] = hit;
                    }
                }

                return hitCount;
            }

            static Vector3 ToHistoricalLocalPoint(Collider3DState state, Quaternion invRotation, Vector3 point)
            {
                var p = invRotation * (point - state.position);
                return new Vector3(p.x / state.scale.x, p.y / state.scale.y, p.z / state.scale.z);
            }

            static Vector3 ToHistoricalLocalVector(Collider3DState state, Quaternion invRotation, Vector3 vector)
            {
                var v = invRotation * vector;
                return new Vector3(v.x / state.scale.x, v.y / state.scale.y, v.z / state.scale.z);
            }

            private static void TransformPos(Vector3 origin, Collider3DState state, Transform trs, out Vector3 transformedOrigin)
            {
                var local = ToHistoricalLocalPoint(state, Quaternion.Inverse(state.rotation), origin);
                transformedOrigin = trs.localToWorldMatrix.MultiplyPoint3x4(local);
            }

            private static void TransformCapsule(Vector3 point1, Vector3 point2, Vector3 direction, Collider3DState state, Transform trs, out Vector3 p1, out Vector3 p2, out Vector3 dir)
            {
                var invRotation = Quaternion.Inverse(state.rotation);
                var localP1 = ToHistoricalLocalPoint(state, invRotation, point1);
                var localP2 = ToHistoricalLocalPoint(state, invRotation, point2);
                var localDir = ToHistoricalLocalVector(state, invRotation, direction);

                var currentWorldMatrix = trs.localToWorldMatrix;
                p1 = currentWorldMatrix.MultiplyPoint3x4(localP1);
                p2 = currentWorldMatrix.MultiplyPoint3x4(localP2);
                dir = currentWorldMatrix.MultiplyVector(localDir);
            }

            private static float TransformRay(Ray ray, Collider3DState state, Transform trs, out Ray rayCurrentWorld)
            {
                var invRotation = Quaternion.Inverse(state.rotation);
                var localOrigin = ToHistoricalLocalPoint(state, invRotation, ray.origin);
                var localDir = ToHistoricalLocalVector(state, invRotation, ray.direction);

                var currentWorldMatrix = trs.localToWorldMatrix;
                Vector3 direction = currentWorldMatrix.MultiplyVector(localDir);
                rayCurrentWorld = new Ray(currentWorldMatrix.MultiplyPoint3x4(localOrigin), direction);
                return direction.magnitude;
            }

            private static void TransformHitBack(ref RaycastHit hit, Collider3DState state, Transform trs)
            {
                var toHistorical = Matrix4x4.TRS(state.position, state.rotation, state.scale) * trs.worldToLocalMatrix;
                hit.point = toHistorical.MultiplyPoint3x4(hit.point);
                hit.normal = toHistorical.inverse.transpose.MultiplyVector(hit.normal).normalized;
            }
        }
    }
}
#endif
