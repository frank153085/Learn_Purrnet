using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Pooling;
using UnityEngine;

namespace PurrNet.Modules
{
    public partial class HierarchyV2
    {
        // Owns parent changes for one scene. Read the hierarchy's live role because
        // a client hierarchy can be promoted while its packet handler is bound.
        private sealed class ParentChanges
        {
            private readonly HierarchyV2 _hierarchy;
            private readonly HashSet<NetworkIdentity> _pendingReverts = new();

            public ParentChanges(HierarchyV2 hierarchy) => _hierarchy = hierarchy;

            public void HandleLocal(NetworkIdentity identity, Transform parent, bool worldPositionStays)
            {
                var players = _hierarchy._playersManager;
                if (!_hierarchy._asServer)
                {
                    if (!players.localPlayerId.HasValue)
                        return;

                    if (!identity.HasChangeParentAuthority(players.localPlayerId.Value, _hierarchy._asServer))
                    {
                        QueueRevert(identity);
                        return;
                    }
                }

                if (parent && parent.gameObject.scene.handle != _hierarchy._scene.handle)
                {
                    PurrLogger.LogError($"Change parent failed for '{identity.gameObject.name}'.\n" +
                                        $"Moving networked objects to a different scene is not supported.\n" +
                                        $"Original scene: `{parent.gameObject.scene.name}`, new parent's scene: `{_hierarchy._scene.name}`\n" +
                                        $"Try moving the player spawner to it's own game object in the scene or toggle off `DontDestroyOnLoad` on the `NetworkManager`.",
                        identity.gameObject, filePath: SpawnLogSource);
                    return;
                }

                // Unity has already moved the transform. Derive the path from its new position.
                var nearest = ClosestParent(parent);
                var previous = identity.parent;
                var first = SetSiblingParents(identity, nearest, null, recalculatePath: true);
                UpdateChildIndex(first, previous, nearest);
                RefreshVisibility(first, nearest, flushRpcs: true);

                if (!identity.id.HasValue)
                    return;

                var packet = new ChangeParentPacket
                {
                    sceneId = _hierarchy._sceneId,
                    childId = identity.id.Value,
                    newParentId = nearest?.id,
                    path = identity.invertedPathToNearestParentArray,
                    worldPositionStays = worldPositionStays
                };

                _hierarchy._manager.FlushBatchedRPCs();
                if (_hierarchy._asServer)
                    players.Send(identity.observers, packet);
                else players.SendToServer(packet);
            }

            public void HandlePacket(PlayerID player, ChangeParentPacket data, bool asServer)
            {
                // The server hierarchy handles both sides of a host.
                if (!_hierarchy._asServer && _hierarchy._manager.isServer)
                    return;
                if (data.sceneId != _hierarchy._sceneId)
                    return;
                if (!_hierarchy.TryGetIdentity(data.childId, out var identity))
                    return;

                if (_hierarchy._asServer && !identity.HasChangeParentAuthority(player, !_hierarchy._asServer))
                {
                    PurrLogger.LogError(
                        $"Change parent failed for '{identity.gameObject.name}' due to lack of permissions.",
                        identity.gameObject, filePath: SpawnLogSource);
                    return;
                }

                NetworkIdentity parent = null;
                if (data.newParentId.HasValue && !_hierarchy.TryGetIdentity(data.newParentId.Value, out parent))
                {
                    PurrLogger.LogError($"Change parent failed for '{identity.gameObject.name}'. Parent `{data.newParentId.Value}` not found.",
                        identity.gameObject, filePath: SpawnLogSource);
                    return;
                }

                if (parent && parent.transform.IsChildOf(identity.transform))
                {
                    PurrLogger.LogError($"Change parent failed for '{identity.gameObject.name}'. Parent `{data.newParentId.Value}` is the object itself or one of its children.",
                        identity.gameObject, filePath: SpawnLogSource);
                    return;
                }

                var first = Apply(identity, parent, data.path, data.worldPositionStays);
                RefreshVisibility(first, parent, flushRpcs: false);

                if (!_hierarchy._asServer)
                    return;

                var players = _hierarchy._playersManager;
                using var observers = DisposableList<PlayerID>.Create(identity.observers);
                observers.Remove(player);
                if (players.localPlayerId.HasValue)
                    observers.Remove(players.localPlayerId.Value);
                players.Send(observers.list, data);
            }

            private void QueueRevert(NetworkIdentity identity)
            {
                if (!_pendingReverts.Add(identity))
                    return;

                var rules = identity.networkRules;
                var localPlayer = _hierarchy._playersManager.localPlayerId;
                bool isOwner = identity.owner.HasValue && identity.owner == localPlayer;

                PurrLogger.LogError(
                    $"Parent change of '{identity.gameObject.name}' was ignored and will be reverted: " +
                    $"local player {localPlayer}{(isOwner ? " (owner)" : " (not the owner)")} lacks change-parent authority " +
                    $"under rules '{(rules && !string.IsNullOrEmpty(rules.name) ? rules.name : "<unnamed>")}'.\n" +
                    "Reparent from the server, use NetworkRules whose 'changeParentAuth' includes this peer, " +
                    "or call StartIgnoringParentChanges() on the NetworkTransform for intentional local-only parenting.",
                    identity.gameObject, filePath: SpawnLogSource);
            }

            public void ClearPendingReverts() => _pendingReverts.Clear();

            public void RevertUnauthorized()
            {
                if (_pendingReverts.Count == 0)
                    return;

                // Reentrant changes are queued for the next message cycle.
                var batch = ListPool<NetworkIdentity>.Instantiate();
                try
                {
                    batch.AddRange(_pendingReverts);
                    _pendingReverts.Clear();
                    for (var i = 0; i < batch.Count; i++)
                    {
                        var identity = batch[i];
                        if (identity && identity.isSpawned)
                            Apply(identity, identity.parent, identity.invertedPathToNearestParentArray);
                    }
                }
                finally
                {
                    ListPool<NetworkIdentity>.Destroy(batch);
                }
            }

            private static NetworkIdentity ClosestParent(Transform parent)
            {
                while (parent)
                {
                    if (parent.TryGetComponent<NetworkIdentity>(out var identity) && identity.isSpawned)
                        return identity;
                    parent = parent.parent;
                }

                return null;
            }

            // Spawns, rollbacks and received packets already have a path. Parent callbacks
            // must run before the transform moves and before either child index changes.
            public static NetworkIdentity Apply(NetworkIdentity identity, NetworkIdentity parent, int[] path,
                bool worldPositionStays = true, bool applyToTransform = true)
            {
                var transform = identity.transform;
                var previous = identity.parent;
                var first = SetSiblingParents(identity, parent, path, recalculatePath: false);

                if (applyToTransform)
                {
                    var nt = identity.GetComponent<NetworkTransform>();
                    if (nt) nt.StartIgnoringParentChanges();

                    var nrb = identity.GetComponent<NetworkRigidbodyBase>();
                    if (nrb) nrb.StartIgnoringParentChanges();

                    if (parent)
                        HierarchyPool.WalkThePath(parent.transform, transform, path, worldPositionStays);
                    else
                        transform.SetParent(null, worldPositionStays);

                    if (nt) nt.StopIgnoringParentChanges();
                    if (nrb) nrb.StopIgnoringParentChanges();
                }

                UpdateChildIndex(first, previous, parent);
                return first;
            }

            private static NetworkIdentity SetSiblingParents(NetworkIdentity identity, NetworkIdentity parent,
                int[] path, bool recalculatePath)
            {
                var siblings = ListPool<NetworkIdentity>.Instantiate();
                try
                {
                    identity.GetComponents(siblings);
                    var first = siblings[0];
                    first.parent = parent;
                    if (recalculatePath)
                        first.RecalculateNearestPath();
                    else
                        first.invertedPathToNearestParentArray = path;

                    for (var i = 1; i < siblings.Count; i++)
                    {
                        var sibling = siblings[i];
                        sibling.parent = parent;
                        sibling.invertedPathToNearestParentArray = recalculatePath
                            ? first.invertedPathToNearestParentArray
                            : path;
                    }

                    return first;
                }
                finally
                {
                    ListPool<NetworkIdentity>.Destroy(siblings);
                }
            }

            private static void UpdateChildIndex(NetworkIdentity first, NetworkIdentity previous, NetworkIdentity parent)
            {
                if (parent)
                    parent.AddDirectChild(first);
                if (previous && parent != previous)
                    previous.RemoveDirectChild(first);
            }

            private void RefreshVisibility(NetworkIdentity first, NetworkIdentity parent, bool flushRpcs)
            {
                if (!_hierarchy._asServer ||
                    !_hierarchy._scenePlayers.TryGetPlayersInScene(_hierarchy._sceneId, out var players))
                    return;

                for (var i = 0; i < players.Count; i++)
                    _hierarchy._visibility.RefreshVisibilityForGameObject(players[i], first, parent);

                if (flushRpcs)
                    _hierarchy._manager.FlushBatchedRPCs();
                _hierarchy._spawnBatches.Flush();
            }
        }
    }
}
