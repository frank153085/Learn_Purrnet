using System;
using System.Collections.Generic;
using UnityEngine;

namespace PurrNet.Modules
{
    // Only the outermost callback batch may release deferred objects.
    [DontPack]
    internal sealed class SpawnLifecycle
    {
        private readonly Func<NetworkIdentity, NetworkID?> _registeredId;
        private readonly Action<NetworkIdentity> _manual;
        private readonly Action<GameObject, bool, bool, bool, float> _despawn;

        public SpawnLifecycle(Func<NetworkIdentity, NetworkID?> registeredId, Action<NetworkIdentity> manual,
            Action<GameObject, bool, bool, bool, float> despawn)
        {
            _registeredId = registeredId;
            _manual = manual;
            _despawn = despawn;
        }

        // Cache a stable snapshot on subscription changes, not once per identity.
        // A failed listener must not prevent other modules from observing the spawn.
        [DontPack]
        internal struct IdentityListeners
        {
            private IdentityAction _listeners;
            private Delegate[] _snapshot;

            public void Add(IdentityAction listener)
            {
                _listeners += listener;
                _snapshot = _listeners?.GetInvocationList();
            }

            public void Remove(IdentityAction listener)
            {
                _listeners -= listener;
                _snapshot = _listeners?.GetInvocationList();
            }

            public void Notify(NetworkIdentity identity, bool requireSpawned = true)
            {
                var snapshot = _snapshot;
                if (snapshot == null) return;
                foreach (IdentityAction listener in snapshot)
                {
                    if (requireSpawned && (!identity || !identity.isSpawned)) return;
                    try { listener(identity); }
                    catch (Exception exception) { Debug.LogException(exception); }
                }
            }
        }

        public IdentityListeners early;
        public IdentityListeners added;
        public IdentityListeners removed;

        // A shared spawn callback may run between the two host roles. Returning
        // the object here would let the second role write into the next lifetime.
        private int _lifecycleDepth;
        private List<DespawnRequest> _deferredDespawns;
        private bool _drainingDespawns;

        public LifecycleBatch BeginBatch() => new(this);

        [DontPack]
        public readonly struct LifecycleBatch : IDisposable
        {
            private readonly SpawnLifecycle _owner;

            public LifecycleBatch(SpawnLifecycle owner)
            {
                _owner = owner;
                ++owner._lifecycleDepth;
            }

            public void Dispose()
            {
                if (--_owner._lifecycleDepth == 0)
                    _owner.DrainDespawns();
            }
        }

        [DontPack]
        private struct DespawnRequest
        {
            public NetworkIdentity identity;
            public NetworkID id;
            public GameObject tree; // null for a manual registration, whose pool is external
            public bool bypassPermissions;
            public bool bypassBroadcast;
            public bool destroyAsync;
            public float msPerFrame;
        }

        public bool TryDefer(NetworkIdentity identity, GameObject tree, List<NetworkIdentity> children,
            bool bypassPermissions = false, bool bypassBroadcast = false, bool destroyAsync = false, float msPerFrame = 0)
        {
            if (_lifecycleDepth == 0)
                return false;

            // During callbacks an obsolete or duplicate request is consumed, never run inline.
            var id = _registeredId(identity);
            if (!id.HasValue)
                return true;

            _deferredDespawns ??= new List<DespawnRequest>();
            int index = _deferredDespawns.Count;
            for (int i = 0; i < _deferredDespawns.Count; i++)
            {
                var previous = _deferredDespawns[i].identity;
                if (ReferenceEquals(previous, identity))
                    return true;

                // A parent goes first. Keep the child's request until unregister
                // in case a later callback moves it out of this network tree.
                if (i < index && children != null && children.Contains(previous))
                    index = i;
            }

            _deferredDespawns.Insert(index, new DespawnRequest
            {
                id = id.Value, identity = identity, tree = tree, bypassPermissions = bypassPermissions,
                bypassBroadcast = bypassBroadcast, destroyAsync = destroyAsync, msPerFrame = msPerFrame
            });
            return true;
        }

        // Called before removal listeners. A listener may re-register even the
        // same object with the same ID, so an ID check at drain time isn't enough.
        public void Cancel(NetworkIdentity identity)
        {
            if (_deferredDespawns == null)
                return;
            for (int i = 0; i < _deferredDespawns.Count; i++)
            {
                if (!ReferenceEquals(_deferredDespawns[i].identity, identity))
                    continue;
                _deferredDespawns.RemoveAt(i);
                return;
            }
        }

        private void DrainDespawns()
        {
            if (_drainingDespawns || _deferredDespawns == null || _deferredDespawns.Count == 0)
                return;

            _drainingDespawns = true;
            try
            {
                while (_deferredDespawns.Count > 0)
                {
                    var request = _deferredDespawns[0];
                    _deferredDespawns.RemoveAt(0);
                    try
                    {
                        var identity = request.identity;
                        if (!identity || _registeredId(identity) != request.id)
                            continue;

                        if (request.tree is null)
                            _manual(identity);
                        else if (request.tree)
                            _despawn(request.tree, request.bypassPermissions, request.bypassBroadcast,
                                request.destroyAsync, request.msPerFrame);
                    }
                    catch (Exception exception)
                    {
                        // A failed request must not discard unrelated or newly queued work.
                        Debug.LogException(exception);
                    }
                }
            }
            finally
            {
                _drainingDespawns = false;
            }
        }
    }
}
