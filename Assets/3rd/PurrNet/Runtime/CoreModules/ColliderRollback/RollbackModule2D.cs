#if UNITY_PHYSICS_2D

using UnityEngine;

namespace PurrNet.Modules
{
    public partial class RollbackModule
    {
        // Registering a network manager must not allocate query scratch for unused physics.
        private static class QueryBuffers2D
        {
            internal static readonly RaycastHit2D[] hits = new RaycastHit2D[1024];
            internal static readonly RaycastHit2D[] cachedHits = new RaycastHit2D[1024];
            internal static readonly Collider2D[] colliders = new Collider2D[1024];
            internal static readonly Collider2D[] cachedColliders = new Collider2D[1024];
            static QueryBuffers2D() { }
        }

        /// <summary>
        /// Casts a ray, from point origin, in direction direction, of length maxDistance, against all colliders in the scene.
        /// </summary>
        public int Raycast(double preciseTick, Ray2D ray, RaycastHit2D[] raycastHits,
            float maxDistance = float.PositiveInfinity,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
                return 0;

            Physics2D.SyncTransforms();
            int hitCount = _physicsScene2D.Raycast(ray.origin, ray.direction, maxDistance, contactFilter, raycastHits);
            hitCount = RemoveTracked(hitCount, raycastHits);
            var query = new HistoricalQuery2D(_index2D, _physicsScene2D, preciseTick, contactFilter);
            return query.Raycasts(ray, raycastHits, maxDistance, hitCount);
        }

        /// <summary>
        /// Casts a ray, from point origin, in direction direction, of length maxDistance, against all colliders in the scene.
        /// </summary>
        public bool Raycast(double preciseTick, Ray2D ray, out RaycastHit2D hit,
            float maxDistance = float.PositiveInfinity,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
            {
                hit = default;
                return false;
            }

            int hitCount = Raycast(preciseTick, ray, QueryBuffers2D.hits, maxDistance, contactFilter);
            return SelectClosestHit(QueryBuffers2D.hits, hitCount, out hit);
        }

        /// <summary>
        /// Casts a circle along the ray against all colliders in the scene.
        /// </summary>
        public int CircleCast(double preciseTick, Ray2D ray, float radius, RaycastHit2D[] raycastHits,
            float maxDistance = float.PositiveInfinity,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
                return 0;

            Physics2D.SyncTransforms();
            int hitCount = _physicsScene2D.CircleCast(ray.origin, radius, ray.direction, maxDistance, contactFilter,
                raycastHits);
            hitCount = RemoveTracked(hitCount, raycastHits);
            var query = new HistoricalQuery2D(_index2D, _physicsScene2D, preciseTick, contactFilter);
            return query.CircleCasts(ray, radius, raycastHits, maxDistance, hitCount);
        }

        /// <summary>
        /// Casts a circle along the ray against all colliders in the scene.
        /// </summary>
        public bool CircleCast(double preciseTick, Ray2D ray, float radius, out RaycastHit2D hit,
            float maxDistance = float.PositiveInfinity,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
            {
                hit = default;
                return false;
            }

            int hitCount = CircleCast(preciseTick, ray, radius, QueryBuffers2D.hits, maxDistance, contactFilter);
            return SelectClosestHit(QueryBuffers2D.hits, hitCount, out hit);
        }

        /// <summary>
        /// Casts a box along the ray against all colliders in the scene.
        /// </summary>
        public int BoxCast(double preciseTick, Ray2D ray, Vector2 size, float angle, RaycastHit2D[] raycastHits,
            float maxDistance = float.PositiveInfinity,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
                return 0;

            Physics2D.SyncTransforms();
            int hitCount = _physicsScene2D.BoxCast(ray.origin, size, angle, ray.direction, maxDistance, contactFilter,
                raycastHits);
            hitCount = RemoveTracked(hitCount, raycastHits);
            var query = new HistoricalQuery2D(_index2D, _physicsScene2D, preciseTick, contactFilter);
            return query.BoxCasts(ray, size, angle, raycastHits, maxDistance, hitCount);
        }

        /// <summary>
        /// Casts a box along the ray against all colliders in the scene.
        /// </summary>
        public bool BoxCast(double preciseTick, Ray2D ray, Vector2 size, float angle, out RaycastHit2D hit,
            float maxDistance = float.PositiveInfinity,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
            {
                hit = default;
                return false;
            }

            int hitCount = BoxCast(preciseTick, ray, size, angle, QueryBuffers2D.hits, maxDistance, contactFilter);
            return SelectClosestHit(QueryBuffers2D.hits, hitCount, out hit);
        }

        /// <summary>
        /// Casts a capsule along the ray against all colliders in the scene.
        /// </summary>
        public int CapsuleCast(double preciseTick, Ray2D ray, Vector2 size, CapsuleDirection2D capsuleDirection,
            float angle, RaycastHit2D[] raycastHits,
            float maxDistance = float.PositiveInfinity,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
                return 0;

            Physics2D.SyncTransforms();
            int hitCount = _physicsScene2D.CapsuleCast(ray.origin, size, capsuleDirection, angle, ray.direction,
                maxDistance, contactFilter, raycastHits);
            hitCount = RemoveTracked(hitCount, raycastHits);
            var query = new HistoricalQuery2D(_index2D, _physicsScene2D, preciseTick, contactFilter);
            return query.CapsuleCasts(ray, size, capsuleDirection, angle, raycastHits, maxDistance, hitCount);
        }

        /// <summary>
        /// Casts a capsule along the ray against all colliders in the scene.
        /// </summary>
        public bool CapsuleCast(double preciseTick, Ray2D ray, Vector2 size, CapsuleDirection2D capsuleDirection,
            float angle, out RaycastHit2D hit,
            float maxDistance = float.PositiveInfinity,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
            {
                hit = default;
                return false;
            }

            int hitCount = CapsuleCast(preciseTick, ray, size, capsuleDirection, angle, QueryBuffers2D.hits, maxDistance,
                contactFilter);
            return SelectClosestHit(QueryBuffers2D.hits, hitCount, out hit);
        }

        /// <summary>
        /// Performs a circle overlap check at the given position with the given radius.
        /// </summary>
        public int CircleOverlap(double preciseTick, Vector2 origin, float radius, Collider2D[] hits,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
                return 0;

            Physics2D.SyncTransforms();
            int hitCount = _physicsScene2D.OverlapCircle(origin, radius, contactFilter, hits);
            hitCount = _index2D.RemoveTracked(hitCount, hits);
            var query = new HistoricalQuery2D(_index2D, _physicsScene2D, preciseTick, contactFilter);
            return query.CircleOverlaps(origin, radius, hits, hitCount);
        }

        /// <summary>
        /// Performs a circle overlap check at the given position with the given radius.
        /// </summary>
        public bool CheckCircle(double preciseTick, Vector2 origin, float radius,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
                return false;

            return CircleOverlap(preciseTick, origin, radius, QueryBuffers2D.colliders, contactFilter) > 0;
        }

        /// <summary>
        /// Performs a box overlap check at the given position.
        /// </summary>
        public int BoxOverlap(double preciseTick, Vector2 origin, Vector2 size, float angle, Collider2D[] hits,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
                return 0;

            Physics2D.SyncTransforms();
            int hitCount = _physicsScene2D.OverlapBox(origin, size, angle, contactFilter, hits);
            hitCount = _index2D.RemoveTracked(hitCount, hits);
            var query = new HistoricalQuery2D(_index2D, _physicsScene2D, preciseTick, contactFilter);
            return query.BoxOverlaps(origin, size, angle, hits, hitCount);
        }

        /// <summary>
        /// Performs a box overlap check at the given position.
        /// </summary>
        public bool CheckBox(double preciseTick, Vector2 origin, Vector2 size, float angle,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
                return false;

            return BoxOverlap(preciseTick, origin, size, angle, QueryBuffers2D.colliders, contactFilter) > 0;
        }

        /// <summary>
        /// Performs a capsule overlap check at the given position.
        /// </summary>
        public int CapsuleOverlap(double preciseTick, Vector2 origin, Vector2 size,
            CapsuleDirection2D capsuleDirection, float angle, Collider2D[] hits,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
                return 0;

            Physics2D.SyncTransforms();
            int hitCount = _physicsScene2D.OverlapCapsule(origin, size, capsuleDirection, angle, contactFilter, hits);
            hitCount = _index2D.RemoveTracked(hitCount, hits);
            var query = new HistoricalQuery2D(_index2D, _physicsScene2D, preciseTick, contactFilter);
            return query.CapsuleOverlaps(origin, size, capsuleDirection, angle, hits, hitCount);
        }

        /// <summary>
        /// Performs a capsule overlap check at the given position.
        /// </summary>
        public bool CheckCapsule(double preciseTick, Vector2 origin, Vector2 size,
            CapsuleDirection2D capsuleDirection, float angle,
            ContactFilter2D contactFilter = default)
        {
            if (!_physicsScene2D.IsValid())
                return false;

            return CapsuleOverlap(preciseTick, origin, size, capsuleDirection, angle, QueryBuffers2D.colliders, contactFilter) > 0;
        }

        private static bool SelectClosestHit(RaycastHit2D[] hits, int hitCount, out RaycastHit2D hit)
        {
            if (hitCount <= 0)
            {
                hit = default;
                return false;
            }

            hit = hits[0];
            for (var i = 1; i < hitCount; i++)
            {
                if (hits[i].distance < hit.distance)
                    hit = hits[i];
            }

            return true;
        }

        private int RemoveTracked(int hitCount, RaycastHit2D[] hits)
        {
            for (var i = 0; i < hitCount; i++)
            {
                var col = hits[i].collider;
                if (col && _index2D.Contains(col))
                    hits[i--] = hits[--hitCount];
            }

            return hitCount;
        }

        // Live results already occupy the prefix. Append eligible historical hits in registration order.
        [DontPack]
        private readonly struct HistoricalQuery2D
        {
            private readonly ColliderIndex<Collider2D, ColliderHistory2D> _histories;
            private readonly double _tick;
            private readonly int _count;
            private readonly PhysicsScene2D _physicsScene2D;
            private readonly ContactFilter2D _filter;

            public HistoricalQuery2D(ColliderIndex<Collider2D, ColliderHistory2D> histories, PhysicsScene2D scene,
                double tick, ContactFilter2D filter)
            {
                _histories = histories;
                _count = histories.Count;
                _physicsScene2D = scene;
                _tick = tick;
                _filter = filter;
            }

            private bool TryGetState(ColliderHistory2D history, out Collider2DState state)
            {
                state = default;
                return PassesFilters(history.collider, _filter) && history.TrySample(_tick, out state) && state.enabled;
            }

            public int Raycasts(Ray2D ray, RaycastHit2D[] hits, float maxDistance, int hitCount)
            {
                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    var col = history.collider;
                    if (!col || !history.MayHitRay(_tick, ray, maxDistance, 0f) || !TryGetState(history, out var state))
                        continue;

                    var trs = col.transform;
                    float distanceScale = TransformRay(ray, state, trs, out var rayCurrentWorld);
                    // Unity normalizes the transformed ray. Keep the query limit and
                    // reported distance in the same units as untracked world hits.
                    if (distanceScale > 0f && !float.IsInfinity(distanceScale) &&
                        RaycastOnly(col, rayCurrentWorld, out var hit, maxDistance * distanceScale))
                    {
                        hit.distance /= distanceScale;
                        TransformHitBack(ref hit, state, trs);
                        hits[hitCount++] = hit;
                    }
                }

                return hitCount;
            }

            public int CircleCasts(Ray2D ray, float radius, RaycastHit2D[] hits, float maxDistance, int hitCount)
            {
                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    var col = history.collider;
                    if (!col || !history.MayHitRay(_tick, ray, maxDistance, radius) || !TryGetState(history, out var state))
                        continue;

                    var trs = col.transform;
                    TransformRay(ray, state, trs, out var rayCurrentWorld);

                    if (CircleCastOnly(col, rayCurrentWorld, radius, out var hit, maxDistance))
                    {
                        TransformHitBack(ref hit, state, trs);
                        hits[hitCount++] = hit;
                    }
                }

                return hitCount;
            }

            public int BoxCasts(Ray2D ray, Vector2 size, float angle,
                RaycastHit2D[] hits, float maxDistance, int hitCount)
            {
                float inflation = (size * 0.5f).magnitude;

                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    var col = history.collider;
                    if (!col || !history.MayHitRay(_tick, ray, maxDistance, inflation) || !TryGetState(history, out var state))
                        continue;

                    var trs = col.transform;
                    TransformRay(ray, state, trs, out var rayCurrentWorld);
                    float transformedAngle = angle + trs.eulerAngles.z - state.rotation;

                    if (BoxCastOnly(col, rayCurrentWorld, size, transformedAngle, out var hit, maxDistance))
                    {
                        TransformHitBack(ref hit, state, trs);
                        hits[hitCount++] = hit;
                    }
                }

                return hitCount;
            }

            public int CapsuleCasts(Ray2D ray, Vector2 size, CapsuleDirection2D capsuleDirection, float angle,
                RaycastHit2D[] hits, float maxDistance, int hitCount)
            {
                float inflation = (size * 0.5f).magnitude;

                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    var col = history.collider;
                    if (!col || !history.MayHitRay(_tick, ray, maxDistance, inflation) || !TryGetState(history, out var state))
                        continue;

                    var trs = col.transform;
                    TransformRay(ray, state, trs, out var rayCurrentWorld);
                    float transformedAngle = angle + trs.eulerAngles.z - state.rotation;

                    if (CapsuleCastOnly(col, rayCurrentWorld, size, capsuleDirection, transformedAngle, out var hit,
                            maxDistance))
                    {
                        TransformHitBack(ref hit, state, trs);
                        hits[hitCount++] = hit;
                    }
                }

                return hitCount;
            }

            public int CircleOverlaps(Vector2 origin, float radius, Collider2D[] hits, int hitCount)
            {
                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    var col = history.collider;
                    if (!col || !history.MayOverlap(_tick, origin, radius) || !TryGetState(history, out var state))
                        continue;

                    var trs = col.transform;
                    TransformPos(origin, state, trs, out var transformedOrigin);

                    if (OverlapCircleOnly(col, transformedOrigin, radius))
                        hits[hitCount++] = col;
                }

                return hitCount;
            }

            public int BoxOverlaps(Vector2 origin, Vector2 size, float angle, Collider2D[] hits, int hitCount)
            {
                float inflation = (size * 0.5f).magnitude;

                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    var col = history.collider;
                    if (!col || !history.MayOverlap(_tick, origin, inflation) || !TryGetState(history, out var state))
                        continue;

                    var trs = col.transform;
                    TransformPos(origin, state, trs, out var transformedOrigin);
                    float transformedAngle = angle + trs.eulerAngles.z - state.rotation;

                    if (OverlapBoxOnly(col, transformedOrigin, size, transformedAngle))
                        hits[hitCount++] = col;
                }

                return hitCount;
            }

            public int CapsuleOverlaps(Vector2 origin, Vector2 size, CapsuleDirection2D capsuleDirection, float angle,
                Collider2D[] hits, int hitCount)
            {
                float inflation = (size * 0.5f).magnitude;

                for (var i = 0; i < _count && hitCount < hits.Length; i++)
                {
                    var history = _histories[i];
                    var col = history.collider;
                    if (!col || !history.MayOverlap(_tick, origin, inflation) || !TryGetState(history, out var state))
                        continue;

                    var trs = col.transform;
                    TransformPos(origin, state, trs, out var transformedOrigin);
                    float transformedAngle = angle + trs.eulerAngles.z - state.rotation;

                    if (OverlapCapsuleOnly(col, transformedOrigin, size, capsuleDirection, transformedAngle))
                        hits[hitCount++] = col;
                }

                return hitCount;
            }

            private bool RaycastOnly(Collider2D target, Ray2D ray, out RaycastHit2D hit,
                float maxDistance)
            {
                int hitCount = _physicsScene2D.Raycast(ray.origin, ray.direction, maxDistance, _filter,
                    QueryBuffers2D.cachedHits);
                return SelectClosestTargetHit(target, hitCount, out hit);
            }

            private bool CircleCastOnly(Collider2D target, Ray2D ray, float radius, out RaycastHit2D hit,
                float maxDistance)
            {
                int hitCount = _physicsScene2D.CircleCast(ray.origin, radius, ray.direction, maxDistance, _filter,
                    QueryBuffers2D.cachedHits);
                return SelectClosestTargetHit(target, hitCount, out hit);
            }

            private bool BoxCastOnly(Collider2D target, Ray2D ray, Vector2 size, float angle, out RaycastHit2D hit,
                float maxDistance)
            {
                int hitCount = _physicsScene2D.BoxCast(ray.origin, size, angle, ray.direction, maxDistance, _filter,
                    QueryBuffers2D.cachedHits);
                return SelectClosestTargetHit(target, hitCount, out hit);
            }

            private bool CapsuleCastOnly(Collider2D target, Ray2D ray, Vector2 size, CapsuleDirection2D capsuleDirection,
                float angle, out RaycastHit2D hit, float maxDistance)
            {
                int hitCount = _physicsScene2D.CapsuleCast(ray.origin, size, capsuleDirection, angle, ray.direction,
                    maxDistance, _filter, QueryBuffers2D.cachedHits);
                return SelectClosestTargetHit(target, hitCount, out hit);
            }

            private bool OverlapCircleOnly(Collider2D target, Vector2 origin, float radius)
            {
                int hitCount = _physicsScene2D.OverlapCircle(origin, radius, _filter, QueryBuffers2D.cachedColliders);
                return ContainsTarget(target, hitCount);
            }

            private bool OverlapBoxOnly(Collider2D target, Vector2 origin, Vector2 size, float angle)
            {
                int hitCount = _physicsScene2D.OverlapBox(origin, size, angle, _filter, QueryBuffers2D.cachedColliders);
                return ContainsTarget(target, hitCount);
            }

            private bool OverlapCapsuleOnly(Collider2D target, Vector2 origin, Vector2 size,
                CapsuleDirection2D capsuleDirection, float angle)
            {
                int hitCount = _physicsScene2D.OverlapCapsule(origin, size, capsuleDirection, angle, _filter,
                    QueryBuffers2D.cachedColliders);
                return ContainsTarget(target, hitCount);
            }

            private static bool SelectClosestTargetHit(Collider2D target, int hitCount, out RaycastHit2D hit)
            {
                hit = default;
                bool found = false;

                for (var i = 0; i < hitCount; i++)
                {
                    var result = QueryBuffers2D.cachedHits[i];

                    if (result.collider != target)
                        continue;

                    if (!found || result.distance < hit.distance)
                    {
                        hit = result;
                        found = true;
                    }
                }

                return found;
            }

            private static bool ContainsTarget(Collider2D target, int hitCount)
            {
                for (var i = 0; i < hitCount; i++)
                {
                    if (QueryBuffers2D.cachedColliders[i] == target)
                        return true;
                }

                return false;
            }

            static bool PassesFilters(Collider2D col, ContactFilter2D filter)
            {
                if (!filter.isFiltering)
                    return true;

                return !filter.IsFilteringTrigger(col) &&
                       !filter.IsFilteringLayerMask(col.gameObject);
            }

            static Vector2 ToHistoricalLocalPoint(Collider2DState state, Quaternion invRotation, Vector2 point)
            {
                var p = invRotation * (Vector3)(point - state.position);
                return new Vector2(p.x / state.scale.x, p.y / state.scale.y);
            }

            static Vector2 ToHistoricalLocalVector(Collider2DState state, Quaternion invRotation, Vector2 vector)
            {
                var v = invRotation * (Vector3)vector;
                return new Vector2(v.x / state.scale.x, v.y / state.scale.y);
            }

            private static void TransformPos(Vector2 origin, Collider2DState state, Transform trs,
                out Vector2 transformedOrigin)
            {
                var local = ToHistoricalLocalPoint(state, Quaternion.Euler(0f, 0f, -state.rotation), origin);
                transformedOrigin = trs.localToWorldMatrix.MultiplyPoint3x4(local);
            }

            private static float TransformRay(Ray2D ray, Collider2DState state, Transform trs, out Ray2D rayCurrentWorld)
            {
                var invRotation = Quaternion.Euler(0f, 0f, -state.rotation);
                var localOrigin = ToHistoricalLocalPoint(state, invRotation, ray.origin);
                var localDir = ToHistoricalLocalVector(state, invRotation, ray.direction);

                var currentWorldMatrix = trs.localToWorldMatrix;
                Vector2 direction = currentWorldMatrix.MultiplyVector(localDir);
                rayCurrentWorld = new Ray2D(currentWorldMatrix.MultiplyPoint3x4(localOrigin), direction);
                return direction.magnitude;
            }

            private static void TransformHitBack(ref RaycastHit2D hit, Collider2DState state, Transform trs)
            {
                var toLocal = trs.worldToLocalMatrix;
                Vector3 localPoint = toLocal.MultiplyPoint3x4(hit.point);
                Vector3 localNormal = trs.localToWorldMatrix.transpose.MultiplyVector(hit.normal);

                var rotation = Quaternion.Euler(0f, 0f, state.rotation);
                var scaledPoint = new Vector3(localPoint.x * state.scale.x, localPoint.y * state.scale.y, 0f);
                var scaledNormal = new Vector3(localNormal.x / state.scale.x, localNormal.y / state.scale.y, 0f);

                hit.point = (Vector2)(rotation * scaledPoint) + state.position;

                var normal = (Vector2)(rotation * scaledNormal);
                if (normal.sqrMagnitude > 1e-12f)
                    hit.normal = normal.normalized;
            }
        }
    }
}

#endif
