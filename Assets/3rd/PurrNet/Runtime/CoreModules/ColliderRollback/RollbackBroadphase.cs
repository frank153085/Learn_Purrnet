using UnityEngine;

namespace PurrNet.Modules
{
    // Per-collider historical broadphase: a cached bounding sphere (radius around the transform
    // pivot, rotation-invariant, refreshed only when scale changes) plus a ring of time-chunked
    // AABBs of the pivot position. Queries slab-test the chunk AABB inflated by radius + cast
    // inflation using pure math — no interop, no history lookup — before any narrow-phase work.
    // A chunk with no recorded data answers conservatively (true) and lets the history sample decide.
    internal static class RollbackBroadphase
    {
        public const uint ChunkTicks = 8;

        public static bool Slab(float origin, float dir, float min, float max, ref float tMin, ref float tMax)
        {
            if (dir > -1e-8f && dir < 1e-8f)
                return origin >= min && origin <= max;

            float inv = 1f / dir;
            float t0 = (min - origin) * inv;
            float t1 = (max - origin) * inv;

            if (t0 > t1)
                (t0, t1) = (t1, t0);

            if (t0 > tMin) tMin = t0;
            if (t1 < tMax) tMax = t1;
            return tMin <= tMax;
        }
    }

    // Both dimensions use the same time buckets. Missing endpoints must reach
    // the history lookup, which can interpolate across skipped ticks.
    [DontPack]
    internal sealed class RollbackBoundsHistory
    {
        private struct Chunk
        {
            internal ulong key;
            internal byte ticks;
            internal float radius;
            internal Vector3 min;
            internal Vector3 max;
        }

        private readonly Chunk[] _chunks;
        private ulong _oldestTick;

        public RollbackBoundsHistory(int maxEntries)
        {
            int length = Mathf.Max(2, maxEntries / (int)RollbackBroadphase.ChunkTicks + 2);
            _chunks = new Chunk[length];
        }

        private static byte TickMask(ulong tick) => (byte)(1 << (int)(tick % RollbackBroadphase.ChunkTicks));

        public void Record(ulong tick, ulong oldestTick, Vector3 pivot, float radius)
        {
            _oldestTick = oldestTick;
            ulong key = tick / RollbackBroadphase.ChunkTicks;
            ref var chunk = ref _chunks[(int)(key % (uint)_chunks.Length)];
            if (chunk.ticks == 0 || chunk.key != key)
            {
                chunk.key = key;
                chunk.ticks = TickMask(tick);
                chunk.radius = radius;
                chunk.min = chunk.max = pivot;
                return;
            }

            chunk.ticks |= TickMask(tick);
            // Shrinking the live body must not shrink a previous sample's bounds.
            chunk.radius = Mathf.Max(chunk.radius, radius);
            chunk.min = Vector3.Min(chunk.min, pivot);
            chunk.max = Vector3.Max(chunk.max, pivot);
        }

        public bool TryGetBounds(double preciseTick, out Vector3 min, out Vector3 max, out float radius)
        {
            ulong tick = (ulong)preciseTick;
            ulong key = tick / RollbackBroadphase.ChunkTicks;
            ref readonly var a = ref _chunks[(int)(key % (uint)_chunks.Length)];
            min = a.min;
            max = a.max;
            radius = a.radius;
            // SimpleHistory evicts a prefix in batches. An old bucket can still
            // mention a discarded pose while the nearest surviving pose differs.
            if (tick < _oldestTick || a.key != key || (a.ticks & TickMask(tick)) == 0)
                return false;
            if (preciseTick == tick)
                return true;

            ulong next = tick + 1;
            ulong nextKey = next / RollbackBroadphase.ChunkTicks;
            ref readonly var b = ref _chunks[(int)(nextKey % (uint)_chunks.Length)];
            if (b.key != nextKey || (b.ticks & TickMask(next)) == 0)
                return false;

            // The interpolated pivot can lie outside both individual boxes.
            if (key != nextKey)
            {
                min = Vector3.Min(min, b.min);
                max = Vector3.Max(max, b.max);
                radius = Mathf.Max(radius, b.radius);
            }
            return true;
        }
    }

#if UNITY_PHYSICS_3D
    internal sealed class TrackedBounds3D
    {
        float _radius;
        bool _hasRadius;
        Vector3 _lastScale;

        readonly RollbackBoundsHistory _history;

        public TrackedBounds3D(int maxEntries) => _history = new RollbackBoundsHistory(maxEntries);

        public void Record(ulong tick, ulong oldestTick, Collider col, in Collider3DState state)
        {
            if (state.enabled && (!_hasRadius || _lastScale != state.scale))
            {
                var bounds = col.bounds;
                var extents = bounds.extents;
                var offset = bounds.center - state.position;
                _radius = extents.magnitude + offset.magnitude;
                _lastScale = state.scale;
                _hasRadius = true;
            }
            _history.Record(tick, oldestTick, state.position, state.enabled ? _radius : float.PositiveInfinity);
        }

        public bool MayHitRay(double preciseTick, Ray ray, float maxDistance, float inflation)
        {
            return !_history.TryGetBounds(preciseTick, out var min, out var max, out var radius) ||
                   RayAabb(ray, maxDistance, min, max, radius + inflation);
        }

        public bool MayOverlap(double preciseTick, Vector3 origin, float inflation)
        {
            return !_history.TryGetBounds(preciseTick, out var min, out var max, out var radius) ||
                   PointAabb(origin, min, max, radius + inflation);
        }

        static bool RayAabb(Ray ray, float maxDistance, Vector3 min, Vector3 max, float r)
        {
            var o = ray.origin;
            var d = ray.direction;

            float tMin = 0f, tMax = maxDistance;

            return RollbackBroadphase.Slab(o.x, d.x, min.x - r, max.x + r, ref tMin, ref tMax) &&
                   RollbackBroadphase.Slab(o.y, d.y, min.y - r, max.y + r, ref tMin, ref tMax) &&
                   RollbackBroadphase.Slab(o.z, d.z, min.z - r, max.z + r, ref tMin, ref tMax);
        }

        static bool PointAabb(Vector3 point, Vector3 min, Vector3 max, float r)
        {
            float dx = Mathf.Max(Mathf.Max(min.x - point.x, point.x - max.x), 0f);
            float dy = Mathf.Max(Mathf.Max(min.y - point.y, point.y - max.y), 0f);
            float dz = Mathf.Max(Mathf.Max(min.z - point.z, point.z - max.z), 0f);
            return dx * dx + dy * dy + dz * dz <= r * r;
        }
    }
#endif

#if UNITY_PHYSICS_2D
    internal sealed class TrackedBounds2D
    {
        float _radius;
        bool _hasRadius;
        Vector2 _lastScale;

        readonly RollbackBoundsHistory _history;

        public TrackedBounds2D(int maxEntries) => _history = new RollbackBoundsHistory(maxEntries);

        public void Record(ulong tick, ulong oldestTick, Collider2D col, in Collider2DState state)
        {
            if (state.enabled && (!_hasRadius || _lastScale != state.scale))
            {
                var bounds = col.bounds;
                var extents = (Vector2)bounds.extents;
                var offset = (Vector2)bounds.center - state.position;
                _radius = extents.magnitude + offset.magnitude;
                _lastScale = state.scale;
                _hasRadius = true;
            }
            _history.Record(tick, oldestTick, state.position, state.enabled ? _radius : float.PositiveInfinity);
        }

        public bool MayHitRay(double preciseTick, Ray2D ray, float maxDistance, float inflation)
        {
            return !_history.TryGetBounds(preciseTick, out var min, out var max, out var radius) ||
                   RayAabb(ray, maxDistance, min, max, radius + inflation);
        }

        public bool MayOverlap(double preciseTick, Vector2 origin, float inflation)
        {
            return !_history.TryGetBounds(preciseTick, out var min, out var max, out var radius) ||
                   PointAabb(origin, min, max, radius + inflation);
        }

        static bool RayAabb(Ray2D ray, float maxDistance, Vector2 min, Vector2 max, float r)
        {
            var o = ray.origin;
            var d = ray.direction;

            float tMin = 0f, tMax = maxDistance;

            return RollbackBroadphase.Slab(o.x, d.x, min.x - r, max.x + r, ref tMin, ref tMax) &&
                   RollbackBroadphase.Slab(o.y, d.y, min.y - r, max.y + r, ref tMin, ref tMax);
        }

        static bool PointAabb(Vector2 point, Vector2 min, Vector2 max, float r)
        {
            float dx = Mathf.Max(Mathf.Max(min.x - point.x, point.x - max.x), 0f);
            float dy = Mathf.Max(Mathf.Max(min.y - point.y, point.y - max.y), 0f);
            return dx * dx + dy * dy <= r * r;
        }
    }
#endif
}
