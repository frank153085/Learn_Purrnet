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

        ulong _lastWrittenTick = ulong.MaxValue;

#if UNITY_PHYSICS_3D
        PhysicsScene _physicsScene;
        private readonly ColliderIndex<Collider, ColliderHistory3D> _index3D = new();
#endif

#if UNITY_PHYSICS_2D
        PhysicsScene2D _physicsScene2D;
        private readonly ColliderIndex<Collider2D, ColliderHistory2D> _index2D = new();
#endif

        public RollbackModule(TickManager tick, Scene scene)
        {
            _tickManager = tick;
#if UNITY_PHYSICS_3D
            _physicsScene = scene.GetPhysicsScene();
#endif
#if UNITY_PHYSICS_2D
            _physicsScene2D = scene.GetPhysicsScene2D();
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
            if (collider && _index2D.TryGet(collider, out var history))
                return history.TrySample(preciseTick, out state);

            state = default;
            return false;
        }
#endif

#if UNITY_PHYSICS_3D
        /// <summary>
        /// Tries to get the state of a collider at a precise tick in the past.
        /// </summary>
        [UsedImplicitly]
        public bool TryGetColliderState(double preciseTick, Collider collider, out Collider3DState state)
        {
            if (collider && _index3D.TryGet(collider, out var history))
                return history.TrySample(preciseTick, out state);

            state = default;
            return false;
        }
#endif

        public void OnPostTick()
        {
            var tick = _tickManager.localTick;

            // on host the server and client factories share the same module instance
            if (tick == _lastWrittenTick)
                return;

            _lastWrittenTick = tick;

#if UNITY_PHYSICS_3D
            for (var i = 0; i < _index3D.Count; i++)
            {
                var history = _index3D[i];
                if (history.collider)
                    history.Capture(tick);
                else
                    _index3D.RemoveDestroyed(history.collider, i--);
            }
#endif

#if UNITY_PHYSICS_2D
            for (var i = 0; i < _index2D.Count; i++)
            {
                var history = _index2D[i];
                if (history.collider)
                    history.Capture(tick);
                else
                    _index2D.RemoveDestroyed(history.collider, i--);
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
            if (!collider || !_index3D.TryGet(collider, out var history))
                return false;

            history.Capture(tick);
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
            if (!collider || !_index2D.TryGet(collider, out var history))
                return false;

            history.Capture(tick);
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
            if (!collider || _index3D.Contains(collider))
                return;

            int maxEntries = Mathf.CeilToInt(_tickManager.tickRate * storeHistoryInSeconds);
            _index3D.Add(collider, new ColliderHistory3D(collider, maxEntries));
        }

        public void Unregister(Collider collider) => _index3D.Unregister(collider);
#endif

#if UNITY_PHYSICS_2D
        public void Register(Collider2D collider, float storeHistoryInSeconds)
        {
            if (!collider || _index2D.Contains(collider))
                return;

            int maxEntries = Mathf.CeilToInt(_tickManager.tickRate * storeHistoryInSeconds);
            _index2D.Add(collider, new ColliderHistory2D(collider, maxEntries));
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
    }

    // Captures and historical queries walk registration order. Manual capture and
    // live-hit removal use the same dictionary so membership cannot drift.
    internal sealed class ColliderIndex<TCollider, THistory>
        where TCollider : Component
        where THistory : class
    {
        private readonly List<THistory> _ordered = new();
        private readonly Dictionary<TCollider, THistory> _tracked = new();

        public int Count => _ordered.Count;
        public THistory this[int i] => _ordered[i];
        public bool Contains(TCollider collider) => _tracked.ContainsKey(collider);
        public bool TryGet(TCollider collider, out THistory history) => _tracked.TryGetValue(collider, out history);

        public void Add(TCollider collider, THistory history)
        {
            _tracked.Add(collider, history);
            _ordered.Add(history);
        }

        public void Unregister(TCollider collider)
        {
            if (!collider || !_tracked.TryGetValue(collider, out var history))
                return;

            _tracked.Remove(collider);
            _ordered.Remove(history);
        }

        public void RemoveDestroyed(TCollider collider, int index)
        {
            _tracked.Remove(collider);
            _ordered.RemoveAt(index);
        }

        // Preserve the existing swap-with-last order and recheck the replacement slot.
        public int RemoveTracked(int count, TCollider[] hits)
        {
            for (int i = 0; i < count; i++)
            {
                if (hits[i] && Contains(hits[i]))
                    hits[i--] = hits[--count];
            }

            return count;
        }
    }
}
