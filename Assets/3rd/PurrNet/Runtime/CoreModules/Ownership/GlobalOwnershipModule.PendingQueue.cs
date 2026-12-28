using System.Collections.Generic;
using UnityEngine;

namespace PurrNet.Modules
{
    public partial class GlobalOwnershipModule
    {
        // Incoming requests can precede their identity. Outgoing per-player updates
        // have different flush rules and never enter this queue.
        [DontPack]
        private sealed class PendingOwnershipQueue
        {
            private const int ClientLimit = 1024;
            private const float TimeoutSeconds = 5f;
            private readonly List<Request> _requests;
            private int _next = -1;

            // OwnershipChange owns a pooled list. Only retain this identity's values.
            private struct Request
            {
                public PlayerID actor;
                public SceneID scene;
                public OwnershipInfo change;
                public bool isAdding;
                public bool isSpawner;
                public bool fromClient;
                public float timeAdded;
            }

            public PendingOwnershipQueue(int initialCapacity) => _requests = new(initialCapacity);

            public void Enqueue(PlayerID actor, OwnershipChange change, NetworkID id, bool fromClient)
            {
                // Limit client submissions against the entire queue, including server entries.
                if (fromClient && _requests.Count >= ClientLimit)
                    return;

                _requests.Add(new Request
                {
                    actor = actor,
                    scene = change.sceneId,
                    change = new OwnershipInfo { identity = id, player = change.player },
                    isAdding = change.isAdding,
                    isSpawner = change.isSpawner,
                    fromClient = fromClient,
                    timeAdded = Time.time
                });
            }

            public void Clear()
            {
                _requests.Clear();
                if (_next >= 0)
                    _next = 0;
            }

            public void Remove(SceneID scene, NetworkID? id = null)
            {
                for (int i = _requests.Count - 1; i >= 0; --i)
                {
                    var request = _requests[i];
                    if (request.scene == scene && (!id.HasValue || request.change.identity == id.Value))
                        RemoveAt(i);
                }
            }

            public void RemoveClient(PlayerID player, SceneID? scene)
            {
                for (int i = _requests.Count - 1; i >= 0; --i)
                {
                    var request = _requests[i];
                    if (request.fromClient && request.actor == player && (!scene.HasValue || request.scene == scene.Value))
                        RemoveAt(i);
                }
            }

            // A callback may remove a still unresolved identity earlier in the list.
            // Keep the next unread entry aligned even in that case.
            private void RemoveAt(int index)
            {
                _requests.RemoveAt(index);
                if (index < _next)
                    --_next;
            }

            public void Process(GlobalOwnershipModule owner)
            {
                if (_next >= 0 || _requests.Count == 0)
                    return;

                _next = 0;
                try
                {
                    ProcessAvailable(owner);
                }
                finally
                {
                    _next = -1;
                }
            }

            private void ProcessAvailable(GlobalOwnershipModule owner)
            {
                while (_next < _requests.Count)
                {
                    var request = _requests[_next];
                    if (Time.time - request.timeAdded > TimeoutSeconds)
                    {
                        RemoveAt(_next);
                        continue;
                    }

                    if (!owner._hierarchy.TryGetIdentity(request.scene, request.change.identity, out _))
                    {
                        ++_next;
                        continue;
                    }

                    // Remove before callbacks. They can cancel later entries or append
                    // new work that must remain eligible during this same pass.
                    RemoveAt(_next);
                    var change = new OwnershipChange
                    {
                        sceneId = request.scene,
                        player = request.change.player,
                        isAdding = request.isAdding,
                        isSpawner = request.isSpawner
                    };
                    owner.ApplyPendingOwnership(request.actor, change, request.change.identity, request.fromClient);
                }
            }
        }
    }
}
