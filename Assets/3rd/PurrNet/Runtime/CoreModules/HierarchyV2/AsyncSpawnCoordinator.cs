using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Logging;
using PurrNet.Pooling;
using UnityEngine;

namespace PurrNet.Modules
{
    // The hierarchy retains scene and host lookups, parent changes and lifecycle callbacks.
    // These properties must reflect the current role, including transfers mid-operation.
    internal interface IAsyncSpawnHost
    {
        bool isServer { get; }
        bool isActive { get; }
        bool TryGetIdentity(NetworkID id, out NetworkIdentity identity);
        bool TryGetPrefabData(PrefabID id, out PrefabData prefab);
        void SendReady(AsyncSpawnReadyPacket packet);
        void ApplyParent(NetworkIdentity identity, NetworkIdentity parent, int[] path);
        GameObject FinalizeInstance(GameObject instance, GameObjectPrototype prototype, bool shouldActivate);
        bool CompleteInstance(SpawnPacket packet, bool flushData, GameObject instance,
            DisposableList<NetworkIdentity> identities);
    }

    // Client-side remote spawns own a packet copy and reserve all its network IDs
    // until instantiation completes, fails or is cancelled. A retired operation may
    // still receive a Unity completion callback after the root ID has been reused.
    [DontPack]
    internal sealed class AsyncSpawnCoordinator
    {
        private readonly IAsyncSpawnHost _host;
        private readonly SceneID _sceneId;
        private readonly SpawnedIdentityRegistry _registry;
        private readonly PendingSpawnQueue _pendingSpawns;
        private readonly HashSet<NetworkID> _failedRoots = new();
        private readonly List<(float dueTime, AsyncSpawnReadyPacket packet)> _heldReadies = new();

#if PURRNET_UNITY_INSTANTIATE_ASYNC
        private sealed class PendingInstantiation
        {
            public SpawnPacket packet;
            public AsyncInstantiateOperation<GameObject> operation;
            public GameObject result;
            public bool flushData;
            public bool cancelled;
            bool _packetDisposed;

            public void DisposePacket()
            {
                if (_packetDisposed)
                    return;
                _packetDisposed = true;
                packet.Dispose();
            }
        }

        private readonly Dictionary<NetworkID, PendingInstantiation> _pending = new();
        private readonly HashSet<NetworkID> _reservedIds = new();

        private readonly struct Orphan
        {
            public readonly NetworkIdentity identity;
            public readonly int[] path;
            public readonly Vector3 position;
            public readonly Quaternion rotation;
            public readonly Vector3 scale;

            public Orphan(NetworkIdentity identity, GameObjectPrototype prototype)
            {
                this.identity = identity;
                position = prototype.position;
                rotation = prototype.rotation;
                scale = prototype.scale;

                var source = prototype.path;
                if (source == null || source.Length == 0)
                {
                    path = Array.Empty<int>();
                }
                else
                {
                    path = new int[source.Length];
                    Array.Copy(source, path, source.Length);
                }
            }
        }

        /// <summary>
        /// Spawned identities whose parent id is reserved by a pending InstantiateAsync. They are
        /// applied and live immediately (traffic keeps flowing to them) but stay parked at the
        /// scene root until the parent's async instantiation registers its identities.
        /// </summary>
        private readonly Dictionary<NetworkID, List<Orphan>> _orphans = new();
#endif

        public AsyncSpawnCoordinator(IAsyncSpawnHost host, SceneID sceneId, SpawnedIdentityRegistry registry,
            PendingSpawnQueue pendingSpawns)
        {
            _host = host;
            _sceneId = sceneId;
            _registry = registry;
            _pendingSpawns = pendingSpawns;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void OnRegistering(NetworkIdentity identity)
        {
            if (_failedRoots.Count > 0 && identity.id.HasValue)
                _failedRoots.Remove(identity.id.Value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ResumeWaiting()
        {
#if PURRNET_UNITY_INSTANTIATE_ASYNC
            if (_pending.Count > 0)
                ResumeInstantiations();
            AttachOrphans();
#endif
        }

        public void Clear()
        {
            _failedRoots.Clear();
            _heldReadies.Clear();

#if PURRNET_UNITY_INSTANTIATE_ASYNC
            if (_orphans.Count > 0)
            {
                foreach (var orphans in _orphans.Values)
                    ListPool<Orphan>.Destroy(orphans);
                _orphans.Clear();
            }

            if (_pending.Count > 0)
            {
                var states = new List<PendingInstantiation>(_pending.Values);
                _pending.Clear();
                _reservedIds.Clear();

                for (var i = 0; i < states.Count; i++)
                {
                    var state = states[i];
                    state.cancelled = true;
                    try { state.operation?.Cancel(); }
                    catch { /* teardown must continue */ }
                    if (state.result)
                        UnityProxy.DestroyDirectly(state.result);
                    state.result = null;
                    state.DisposePacket();
                }
            }
#endif
        }

        public void SendReady(SpawnID packetIdx, bool success)
        {
            if (_host.isServer || !_host.isActive)
                return;

            var packet = new AsyncSpawnReadyPacket
            {
                sceneId = _sceneId,
                packetIdx = packetIdx,
                success = success
            };

            if (HierarchyV2.debugHoldAsyncSpawnReadySeconds > 0f)
            {
                _heldReadies.Add((Time.realtimeSinceStartup + HierarchyV2.debugHoldAsyncSpawnReadySeconds, packet));
                return;
            }

            _host.SendReady(packet);
        }

        public void FlushHeldReadies()
        {
            if (_host.isServer || _heldReadies.Count == 0)
                return;

            float now = Time.realtimeSinceStartup;
            for (var i = 0; i < _heldReadies.Count; i++)
            {
                if (now < _heldReadies[i].dueTime)
                    continue;

                if (_host.isActive)
                    _host.SendReady(_heldReadies[i].packet);
                _heldReadies.RemoveAt(i--);
            }
        }

        public void Reject(SpawnPacket packet)
        {
            // A rejected packet must not complete a later spawn that reuses its ID.
            // A duplicate can also be rejected while the original still owns the entry.
            if (!_pendingSpawns.Contains(packet.packetIdx))
                _pendingSpawns.RemoveBufferedFinishes(packet.packetIdx);

            if (packet.prototype.framework.Count > 0)
            {
                var rootId = packet.prototype.framework[0].id;
                _failedRoots.Add(rootId);
#if PURRNET_UNITY_INSTANTIATE_ASYNC
                FailDependants(packet);
#endif
                if (_pendingSpawns.RemoveBufferedDespawnsFor(rootId))
                    _failedRoots.Remove(rootId);
            }
            SendReady(packet.packetIdx, false);
        }

        public void Begin(SpawnPacket data, bool flushData)
        {
#if PURRNET_UNITY_INSTANTIATE_ASYNC
            if (data.prototype.framework.Count == 0)
            {
                Reject(data);
                return;
            }

            var reserved = ListPool<NetworkID>.Instantiate();
            for (var i = 0; i < data.prototype.framework.Count; i++)
            {
                var id = data.prototype.framework[i].id;
                if (_registry.Contains(id) || !_reservedIds.Add(id))
                {
                    for (var j = 0; j < reserved.Count; j++)
                        _reservedIds.Remove(reserved[j]);
                    ListPool<NetworkID>.Destroy(reserved);
                    PurrLogger.LogError($"Async spawn packet {data.packetIdx} contains an identity id that is already active or pending: {id}.",
                        filePath: HierarchyV2.SpawnLogSource);
                    Reject(data);
                    return;
                }
                reserved.Add(id);
            }
            ListPool<NetworkID>.Destroy(reserved);

            var prefabId = data.prototype.framework[0].pid.prefabId;
            if (!_host.TryGetPrefabData(prefabId, out var prefabData) || !prefabData.prefab)
            {
                ReleaseReservations(data);
                Reject(data);
                return;
            }

            var packetCopy = new SpawnPacket
            {
                sceneId = data.sceneId,
                packetIdx = data.packetIdx,
                bypassPool = true,
                isAsync = true,
                prototype = data.prototype.Clone(),
                customData = data.customData.Duplicate()
            };

            var rootId = packetCopy.prototype.framework[0].id;
            var state = new PendingInstantiation
            {
                packet = packetCopy,
                flushData = flushData
            };

            try
            {
                state.operation = UnityProxy.InstantiateAsyncDirectly(prefabData.prefab);
                _pending.Add(rootId, state);
                state.operation.completed += _ => OnCompleted(rootId, state, prefabData.prefab);
            }
            catch (Exception e)
            {
                _pending.Remove(rootId);
                ReleaseReservations(packetCopy);
                state.DisposePacket();
                PurrLogger.LogError($"Failed to start remote InstantiateAsync for `{prefabData.prefab.name}`: {e.Message}",
                    filePath: HierarchyV2.SpawnLogSource);
                Reject(data);
            }
#else
            PurrLogger.LogError("Received an asynchronous spawn on a Unity version that does not support Object.InstantiateAsync.",
                filePath: HierarchyV2.SpawnLogSource);
            Reject(data);
#endif
        }

#if PURRNET_UNITY_INSTANTIATE_ASYNC
        private void OnCompleted(NetworkID rootId, PendingInstantiation state,
            GameObject prefab)
        {
            GameObject result = null;
            try
            {
                var results = state.operation.Result;
                if (results != null && results.Length > 0)
                    result = results[0];

                if (results != null)
                {
                    for (var i = 1; i < results.Length; i++)
                    {
                        if (results[i])
                            UnityProxy.DestroyDirectly(results[i]);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Cancellation is an expected outcome when visibility is revoked mid-operation.
            }
            catch (Exception e)
            {
                PurrLogger.LogError($"Remote InstantiateAsync for `{prefab.name}` failed: {e.Message}",
                    filePath: HierarchyV2.SpawnLogSource);
            }

            if (state.cancelled ||
                !_pending.TryGetValue(rootId, out var current) || current != state)
            {
                if (result)
                    UnityProxy.DestroyDirectly(result);
                return;
            }

            if (!_host.isActive)
            {
                _pending.Remove(rootId);
                ReleaseReservations(state.packet);
                if (result)
                    UnityProxy.DestroyDirectly(result);
                state.DisposePacket();
                return;
            }

            if (!result)
            {
                FailInstantiation(rootId, state, null);
                return;
            }

            var prefabId = state.packet.prototype.framework[0].pid.prefabId;
            var identities = ListPool<NetworkIdentity>.Instantiate();
            try
            {
                result.GetComponentsInChildren(true, identities);
                NetworkManager.SetupPrefabInfo(result, prefabId, false, identities);
                if (!AsyncNetworkShapeValidator.shared.Validate(prefab, result, identities))
                {
                    FailInstantiation(rootId, state, result);
                    return;
                }
            }
            finally
            {
                ListPool<NetworkIdentity>.Destroy(identities);
            }

            state.result = result;
            TryComplete(rootId, state);
        }

        private void TryComplete(NetworkID rootId, PendingInstantiation state)
        {
            if (state.cancelled || !state.result || !_host.isActive ||
                !_pending.TryGetValue(rootId, out var current) || current != state)
                return;

            if (state.packet.prototype.parentID.HasValue &&
                !_host.TryGetIdentity(state.packet.prototype.parentID.Value, out _))
            {
                if (_failedRoots.Contains(state.packet.prototype.parentID.Value))
                    FailInstantiation(rootId, state, state.result);
                return;
            }

            ReleaseReservations(state.packet);

            for (var i = 0; i < state.packet.prototype.framework.Count; i++)
            {
                if (!_host.TryGetIdentity(state.packet.prototype.framework[i].id, out _))
                    continue;
                FailInstantiation(rootId, state, state.result);
                return;
            }

            var createdNids = DisposableList<NetworkIdentity>.Create(16);
            if (!HierarchyV2.TryApplyPrototypeToExisting(state.result, state.packet.prototype, createdNids.list,
                    out var shouldActivate))
            {
                createdNids.Dispose();
                PurrLogger.LogError(
                    $"`InstantiateAsync` could not apply spawn packet {state.packet.packetIdx} because the receiver got a partial or mismatched NetworkIdentity hierarchy.",
                    state.result, filePath: HierarchyV2.SpawnLogSource);
                FailInstantiation(rootId, state, state.result);
                return;
            }

            var result = _host.FinalizeInstance(state.result, state.packet.prototype, shouldActivate);
            _pending.Remove(rootId);
            state.result = null;

            bool completed = _host.CompleteInstance(state.packet, state.flushData, result, createdNids);
            if (!completed)
            {
                DropOrphans(state.packet);
                Reject(state.packet);
            }
            state.DisposePacket();
        }
#endif

        // A synchronously spawned child remains live at the scene root while the
        // parent's IDs are reserved but not yet registered. Preserve arrival order.
        public bool TryParkOrphan(GameObject result, GameObjectPrototype prototype)
        {
#if PURRNET_UNITY_INSTANTIATE_ASYNC
            if (!prototype.parentID.HasValue)
                return false;
            var parent = prototype.parentID.Value;
            if (!_reservedIds.Contains(parent) ||
                !result.TryGetComponent<NetworkIdentity>(out var orphan))
                return false;

            if (!_orphans.TryGetValue(parent, out var orphans))
            {
                orphans = ListPool<Orphan>.Instantiate();
                _orphans.Add(parent, orphans);
            }
            orphans.Add(new Orphan(orphan, prototype));
            return true;
#else
            return false;
#endif
        }

#if PURRNET_UNITY_INSTANTIATE_ASYNC
        private void AttachOrphans()
        {
            if (_orphans.Count == 0)
                return;

            List<NetworkID> readyParents = null;
            foreach (var pair in _orphans)
            {
                if (!_host.TryGetIdentity(pair.Key, out _))
                    continue;
                readyParents ??= ListPool<NetworkID>.Instantiate();
                readyParents.Add(pair.Key);
            }

            if (readyParents == null)
                return;

            for (var i = 0; i < readyParents.Count; i++)
            {
                if (!_orphans.Remove(readyParents[i], out var orphans))
                    continue;

                if (_host.TryGetIdentity(readyParents[i], out var parent) && parent)
                {
                    // Same sequence as the FinalizePrototypeInstance happy path: parked children
                    // attach in arrival (server spawn) order, so their recorded sibling indices
                    // apply without clamping.
                    for (var j = 0; j < orphans.Count; j++)
                    {
                        var orphan = orphans[j];
                        var identity = orphan.identity;
                        if (!identity || !identity.isSpawned)
                            continue;

                        identity.transform.SetParent(parent.transform, false);
                        _host.ApplyParent(identity, parent, orphan.path);
                        HierarchyV2.SetLocalPosAndRot(identity.transform, orphan.position, orphan.rotation, orphan.scale);
                    }
                }

                ListPool<Orphan>.Destroy(orphans);
            }

            ListPool<NetworkID>.Destroy(readyParents);
        }

        private void DropOrphans(SpawnPacket packet)
        {
            if (_orphans.Count == 0)
                return;

            for (var i = 0; i < packet.prototype.framework.Count; i++)
            {
                if (!_orphans.Remove(packet.prototype.framework[i].id, out var orphans))
                    continue;

                for (var j = 0; j < orphans.Count; j++)
                {
                    var identity = orphans[j].identity;
                    if (identity)
                    {
                        PurrLogger.LogError(
                            $"Failed to find parent for '{identity.name}' with id " +
                            $"'{packet.prototype.framework[i].id}'.",
                            identity, filePath: HierarchyV2.SpawnLogSource);
                    }
                }

                ListPool<Orphan>.Destroy(orphans);
            }
        }

        private void ResumeInstantiations()
        {
            if (_pending.Count == 0)
                return;

            var ready = ListPool<(NetworkID id, PendingInstantiation state)>.Instantiate();
            foreach (var pair in _pending)
            {
                var state = pair.Value;
                if (!state.result)
                    continue;
                if (!state.packet.prototype.parentID.HasValue ||
                    _host.TryGetIdentity(state.packet.prototype.parentID.Value, out _))
                    ready.Add((pair.Key, state));
            }

            for (var i = 0; i < ready.Count; i++)
                TryComplete(ready[i].id, ready[i].state);
            ListPool<(NetworkID id, PendingInstantiation state)>.Destroy(ready);
        }

        private void FailInstantiation(NetworkID rootId, PendingInstantiation state,
            GameObject result)
        {
            _pending.Remove(rootId);
            ReleaseReservations(state.packet);
            if (result)
                UnityProxy.DestroyDirectly(result);
            state.result = null;
            DropOrphans(state.packet);
            Reject(state.packet);
            state.DisposePacket();
        }

        private void FailDependants(SpawnPacket failedParent)
        {
            if (_pending.Count == 0)
                return;

            // A separately spawned child may point to any piece in the parent packet.
            // A rejected duplicate must not cancel children of another live reservation.
            var framework = failedParent.prototype.framework;
            using var dependants = DisposableList<(NetworkID id, PendingInstantiation state)>.Create();
            foreach (var pair in _pending)
            {
                var parent = pair.Value.packet.prototype.parentID;
                if (!parent.HasValue || _reservedIds.Contains(parent.Value) || _registry.Contains(parent.Value))
                    continue;

                for (var i = 0; i < framework.Count; i++)
                {
                    if (framework[i].id != parent.Value)
                        continue;
                    dependants.Add((pair.Key, pair.Value));
                    break;
                }
            }

            for (var i = 0; i < dependants.Count; i++)
            {
                var dependant = dependants[i];
                if (_pending.TryGetValue(dependant.id, out var current) &&
                    current == dependant.state)
                    FailInstantiation(dependant.id, dependant.state, dependant.state.result);
            }
        }

        private void ReleaseReservations(SpawnPacket packet)
        {
            for (var i = 0; i < packet.prototype.framework.Count; i++)
                _reservedIds.Remove(packet.prototype.framework[i].id);
        }
#endif

        public bool TryConsumeDespawn(NetworkID rootId)
        {
            if (_failedRoots.Count > 0 && _failedRoots.Remove(rootId))
                return true;

#if PURRNET_UNITY_INSTANTIATE_ASYNC
            if (_pending.Count == 0)
                return false;

            if (!_pending.Remove(rootId, out var state))
                return false;

            state.cancelled = true;
            var packetIdx = state.packet.packetIdx;
            _failedRoots.Add(rootId);
            ReleaseReservations(state.packet);
            try
            {
                state.operation?.Cancel();
            }
            catch (Exception e)
            {
                PurrLogger.LogWarning($"Cancelling remote InstantiateAsync failed: {e.Message}",
                    filePath: HierarchyV2.SpawnLogSource);
            }

            if (state.result)
                UnityProxy.DestroyDirectly(state.result);
            state.result = null;
            FailDependants(state.packet);
            _failedRoots.Remove(rootId);
            DropOrphans(state.packet);
            state.DisposePacket();

            _pendingSpawns.RemoveBufferedFinishes(packetIdx);
            return true;
#else
            return false;
#endif
        }
    }
}
