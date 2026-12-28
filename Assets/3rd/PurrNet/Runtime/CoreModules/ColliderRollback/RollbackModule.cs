using System.Collections.Generic;
using JetBrains.Annotations;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PurrNet.Modules
{
    [PackerDependencies]
    public partial class RollbackModule : INetworkModule
    {
        readonly TickManager _tickManager;
        readonly HashSet<Component> _trackedColliders = new();

        ulong _lastWrittenTick = ulong.MaxValue;

        const double MaxSampleGapTicks = RollbackBroadphase.ChunkTicks;

#if UNITY_PHYSICS_3D
        PhysicsScene _physicsScene;
        private readonly ColliderIndex<Collider, Collider3DState, TrackedBounds3D> _index3D;
#endif

#if UNITY_PHYSICS_2D
        PhysicsScene2D _physicsScene2D;
        private readonly ColliderIndex<Collider2D, Collider2DState, TrackedBounds2D> _index2D;
#endif

        public RollbackModule(TickManager tick, Scene scene)
        {
            _tickManager = tick;
#if UNITY_PHYSICS_3D
            _physicsScene = scene.GetPhysicsScene();
            _index3D = new ColliderIndex<Collider, Collider3DState, TrackedBounds3D>(_trackedColliders);
#endif
#if UNITY_PHYSICS_2D
            _physicsScene2D = scene.GetPhysicsScene2D();
            _index2D = new ColliderIndex<Collider2D, Collider2DState, TrackedBounds2D>(_trackedColliders);
#endif
        }

        public void Enable(bool asServer)
        {
        }

        public void Disable(bool asServer)
        {
        }

#if UNITY_PHYSICS_2D
        /// <summary>
        /// Tries to get the state of a collider at a precise tick in the past.
        /// </summary>
        [UsedImplicitly]
        public bool TryGetColliderState(double preciseTick, Collider2D collider, out Collider2DState state)
        {
            if (collider && _index2D.historyByCollider.TryGetValue(collider, out var history))
                return Sample(history, preciseTick, out state);

            state = default;
            return false;
        }

        static bool Sample(SimpleHistory<Collider2DState> history, double preciseTick, out Collider2DState state)
        {
            if (!TryGetBracket(history, preciseTick, out var before, out var after, out var fraction))
            {
                state = default;
                return false;
            }

            state = before == after ? history[before] : history[before].Interpolate(history[after], fraction);
            return true;
        }
#endif

#if UNITY_PHYSICS_3D
        /// <summary>
        /// Tries to get the state of a collider at a precise tick in the past.
        /// </summary>
        [UsedImplicitly]
        public bool TryGetColliderState(double preciseTick, Collider collider, out Collider3DState state)
        {
            if (collider && _index3D.historyByCollider.TryGetValue(collider, out var history))
                return Sample(history, preciseTick, out state);

            state = default;
            return false;
        }

        static bool Sample(SimpleHistory<Collider3DState> history, double preciseTick, out Collider3DState state)
        {
            if (!TryGetBracket(history, preciseTick, out var before, out var after, out var fraction))
            {
                state = default;
                return false;
            }

            state = before == after ? history[before] : history[before].Interpolate(history[after], fraction);
            return true;
        }
#endif

        // One ordered lookup covers exact samples, skipped ticks and manual captures.
        // Keep the full tick width: Capture accepts ticks past uint.MaxValue.
        private static bool TryGetBracket<T>(SimpleHistory<T> history, double tick,
            out int before, out int after, out float fraction) where T : struct
        {
            before = after = 0;
            fraction = 0;
            if (history.Count == 0 || !(tick >= 0 && tick < (double)ulong.MaxValue))
                return false;

            ulong floor = (ulong)tick;
            bool found = history.Find(floor, out int index);
            if (found && tick == floor)
            {
                before = after = index;
                return true;
            }

            before = found ? index : index - 1;
            after = before + 1;
            double left = before >= 0 ? tick - history.GetEntryTick(before) : double.PositiveInfinity;
            double right = after < history.Count ? history.GetEntryTick(after) - tick : double.PositiveInfinity;
            if (left > MaxSampleGapTicks)
            {
                before = after;
                return right <= MaxSampleGapTicks;
            }

            if (right > MaxSampleGapTicks)
                after = before;
            else
                fraction = (float)(left / (left + right));

            return true;
        }

#if UNITY_PHYSICS_3D
        private static void SyncPhysicsTransforms3D() => Physics.SyncTransforms();
#endif

#if UNITY_PHYSICS_2D
        private static void SyncPhysicsTransforms2D() => Physics2D.SyncTransforms();
#endif

        public void OnPostTick()
        {
            var tick = _tickManager.localTick;

            // on host the server and client factories share the same module instance
            if (tick == _lastWrittenTick)
                return;

            _lastWrittenTick = tick;

#if UNITY_PHYSICS_3D
            for (var i = 0; i < _index3D.colliders.Count; i++)
            {
                var col = _index3D.colliders[i];

                if (!col)
                {
                    _index3D.RemoveDestroyed(i--);
                    continue;
                }

                var state = new Collider3DState(col);
                var history = _index3D.histories[i];
                history.Write(tick, state);
                _index3D.bounds[i].Record(tick, history.OldestTick, col, state);
            }
#endif

#if UNITY_PHYSICS_2D
            for (var i = 0; i < _index2D.colliders.Count; i++)
            {
                var col = _index2D.colliders[i];

                if (!col)
                {
                    _index2D.RemoveDestroyed(i--);
                    continue;
                }

                var state = new Collider2DState(col);
                var history = _index2D.histories[i];
                history.Write(tick, state);
                _index2D.bounds[i].Record(tick, history.OldestTick, col, state);
            }
#endif
        }

#if UNITY_PHYSICS_3D
        /// <summary>
        /// Records the collider's current pose as its state at <paramref name="tick"/>, replacing
        /// any state already recorded for that tick. Returns false when the collider is not tracked.
        /// For a module the network manager does not tick, this is the only capture, so the caller
        /// chooses both when a pose is recorded and the tick it is recorded under.
        /// </summary>
        public bool Capture(ulong tick, Collider collider)
        {
            if (!collider ||
                !_index3D.historyByCollider.TryGetValue(collider, out var history) ||
                !_index3D.boundsByCollider.TryGetValue(collider, out var bounds))
                return false;

            var state = new Collider3DState(collider);
            history.Write(tick, state);
            bounds.Record(tick, history.OldestTick, collider, state);
            return true;
        }
#endif

#if UNITY_PHYSICS_2D
        /// <summary>
        /// Records the collider's current pose as its state at <paramref name="tick"/>, replacing
        /// any state already recorded for that tick. Returns false when the collider is not tracked.
        /// For a module the network manager does not tick, this is the only capture, so the caller
        /// chooses both when a pose is recorded and the tick it is recorded under.
        /// </summary>
        public bool Capture(ulong tick, Collider2D collider)
        {
            if (!collider ||
                !_index2D.historyByCollider.TryGetValue(collider, out var history) ||
                !_index2D.boundsByCollider.TryGetValue(collider, out var bounds))
                return false;

            var state = new Collider2DState(collider);
            history.Write(tick, state);
            bounds.Record(tick, history.OldestTick, collider, state);
            return true;
        }
#endif

        public void Register(ColliderRollback component)
        {
#if UNITY_PHYSICS_3D
            var colliders3d = component.colliders3D;
            if (colliders3d != null)
            {
                for (var i = 0; i < colliders3d.Length; i++)
                    Register(colliders3d[i], component.storeHistoryInSeconds);
            }
#endif

#if UNITY_PHYSICS_2D
            var colliders2d = component.colliders2D;
            if (colliders2d != null)
            {
                for (var i = 0; i < colliders2d.Length; i++)
                    Register(colliders2d[i], component.storeHistoryInSeconds);
            }
#endif
        }

#if UNITY_PHYSICS_3D
        public void Register(Collider collider, float storeHistoryInSeconds)
        {
            if (!_index3D.TryReserve(collider))
                return;

            int maxEntries = Mathf.CeilToInt(_tickManager.tickRate * storeHistoryInSeconds);
            var history = new SimpleHistory<Collider3DState>(maxEntries);
            var bounds = new TrackedBounds3D(maxEntries);
            _index3D.AddReserved(collider, history, bounds);
        }

        public void Unregister(Collider collider) => _index3D.Unregister(collider);
#endif

#if UNITY_PHYSICS_2D
        public void Register(Collider2D collider, float storeHistoryInSeconds)
        {
            if (!_index2D.TryReserve(collider))
                return;

            int maxEntries = Mathf.CeilToInt(_tickManager.tickRate * storeHistoryInSeconds);
            var history = new SimpleHistory<Collider2DState>(maxEntries);
            var bounds = new TrackedBounds2D(maxEntries);
            _index2D.AddReserved(collider, history, bounds);
        }

        public void Unregister(Collider2D collider) => _index2D.Unregister(collider);
#endif

        public void Unregister(ColliderRollback component)
        {
#if UNITY_PHYSICS_3D
            var colliders3d = component.colliders3D;
            if (colliders3d != null)
            {
                for (var i = 0; i < colliders3d.Length; i++)
                {
                    if (colliders3d[i])
                        Unregister(colliders3d[i]);
                }
            }
#endif

#if UNITY_PHYSICS_2D
            var colliders2d = component.colliders2D;
            if (colliders2d != null)
            {
                for (var i = 0; i < colliders2d.Length; i++)
                {
                    if (colliders2d[i])
                        Unregister(colliders2d[i]);
                }
            }
#endif
        }

#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
        // Keep the hot loops on separate lists. An early broadphase rejection only needs
        // the collider and bounds, while manual capture needs lookup by collider.
        [DontPack]
        private readonly struct ColliderIndex<TCollider, TState, TBounds>
            where TCollider : Component
            where TState : struct
            where TBounds : class
        {
            private readonly HashSet<Component> _tracked;
            public readonly List<TCollider> colliders;
            public readonly List<SimpleHistory<TState>> histories;
            public readonly List<TBounds> bounds;
            public readonly Dictionary<TCollider, SimpleHistory<TState>> historyByCollider;
            public readonly Dictionary<TCollider, TBounds> boundsByCollider;

            public ColliderIndex(HashSet<Component> tracked)
            {
                _tracked = tracked;
                colliders = new();
                histories = new();
                bounds = new();
                historyByCollider = new();
                boundsByCollider = new();
            }

            public bool TryReserve(TCollider collider) => collider && _tracked.Add(collider);

            public void AddReserved(TCollider collider, SimpleHistory<TState> history, TBounds trackedBounds)
            {
                historyByCollider.Add(collider, history);
                boundsByCollider.Add(collider, trackedBounds);
                colliders.Add(collider);
                histories.Add(history);
                bounds.Add(trackedBounds);
            }

            public void Unregister(TCollider collider)
            {
                if (!collider || !_tracked.Remove(collider))
                    return;

                historyByCollider.Remove(collider);
                boundsByCollider.Remove(collider);
                int index = colliders.IndexOf(collider);
                if (index >= 0)
                    RemoveAt(index);
            }

            public void RemoveDestroyed(int index)
            {
                var collider = colliders[index];
                historyByCollider.Remove(collider);
                boundsByCollider.Remove(collider);
                _tracked.Remove(collider);
                RemoveAt(index);
            }

            private void RemoveAt(int index)
            {
                colliders.RemoveAt(index);
                histories.RemoveAt(index);
                bounds.RemoveAt(index);
            }
        }
#endif
    }
}
