using System.Collections.Generic;
using UnityEngine;

namespace PurrNet.Modules
{
    public partial class GlobalOwnershipModule
    {
        // Incoming requests can precede their identity. Outgoing per-player updates
        // have different flush rules and never enter this queue.
        [DontPack]
        private readonly struct PendingOwnershipQueue
        {
            private const int ClientLimit = 1024;
            private const float TimeoutSeconds = 5f;
            private readonly List<Request> _requests;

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

            public void Remove(SceneID scene, NetworkID id)
            {
                for (int i = 0; i < _requests.Count; ++i)
                {
                    var request = _requests[i];
                    if (request.scene == scene && request.change.identity == id)
                        _requests.RemoveAt(i--);
                }
            }

            public void Process(GlobalOwnershipModule owner)
            {
                for (int i = 0; i < _requests.Count; ++i)
                {
                    var request = _requests[i];
                    if (Time.time - request.timeAdded > TimeoutSeconds)
                    {
                        _requests.RemoveAt(i--);
                        continue;
                    }

                    if (!owner._hierarchy.TryGetIdentity(request.scene, request.change.identity, out _))
                        continue;

                    // Remove before callbacks. They can cancel later entries or append
                    // new work that must remain eligible during this same pass.
                    _requests.RemoveAt(i--);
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
