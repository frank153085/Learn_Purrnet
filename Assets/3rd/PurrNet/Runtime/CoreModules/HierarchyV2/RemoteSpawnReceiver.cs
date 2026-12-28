using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Utils;
using UnityEngine;

namespace PurrNet.Modules
{
    // Registration and destruction belong to the live scene, not to the packet buffer.
    internal interface IRemoteSpawnScene : IAsyncSpawnHost
    {
        void ReplacePartialLocalHierarchy(GameObjectPrototype prototype);
        GameObject Instantiate(GameObjectPrototype prototype, List<NetworkIdentity> identities, bool unpooled);
        void RegisterRemote(SpawnPacket data, GameObject instance, DisposableList<NetworkIdentity> identities);
        void RollbackFailedIdentity(NetworkIdentity identity);
    }

    [DontPack]
    internal sealed class RemoteSpawnReceiver
    {
        private readonly IRemoteSpawnScene _scene;
        private readonly NetworkManager _manager;
        private readonly SceneID _sceneId;
        private readonly PlayersManager _playersManager;
        private readonly List<ValidateSpawnAction> _validators;
        private readonly SpawnPacketBatcher _spawnBatches;
        public readonly PendingSpawnQueue pending;
        public readonly AsyncSpawnCoordinator asyncSpawns;
        private int _session;

        public RemoteSpawnReceiver(IRemoteSpawnScene scene, NetworkManager manager, SceneID sceneId,
            PlayersManager players, SpawnedIdentityRegistry registry, PendingSpawnQueue queue,
            SpawnPacketBatcher batches, List<ValidateSpawnAction> validators)
        {
            _scene = scene;
            _manager = manager;
            _sceneId = sceneId;
            _playersManager = players;
            _validators = validators;
            _spawnBatches = batches;
            pending = queue;
            asyncSpawns = new AsyncSpawnCoordinator(scene, sceneId, registry, queue);
        }

        public void EndSession()
        {
            ++_session;
            pending.ClearAsyncMarkers();
            asyncSpawns.Clear();
        }

        public SpawnID RestoreTarget(SpawnID id, PlayerID sender) =>
            _scene.isServer && !id.scope.Equals(sender) ? id.WithTarget(sender) : id;

        public void OnFinishSpawnPacketBatch(PlayerID player, FinishSpawnPacketBatch data, bool asServer)
        {
            using (data)
            {
                if (data.sceneId != _sceneId || data.packetIds.isDisposed)
                    return;

                for (int i = 0; i < data.packetIds.Count; i++)
                    pending.ReceiveFinish(RestoreTarget(data.packetIds[i], player), player);
            }
        }

        public void OnFinishSpawnPacket(PlayerID player, FinishSpawnPacket data, bool asServer)
        {
            if (data.sceneId == _sceneId)
                pending.ReceiveFinish(RestoreTarget(data.packetIdx, player), player);
        }

        public void OnSpawnPacket(PlayerID player, SpawnPacket data, bool asServer) =>
            HandleSpawn(player, data, true);

        public void HandleSpawn(PlayerID player, SpawnPacket data, bool flushData)
        {
            if (data.sceneId != _sceneId)
                return;

            if (_scene.isServer)
            {
                data.packetIdx.scope = player;
                if (!_manager.networkRules.HasSpawnAuthority(_manager, false))
                {
                    PurrLogger.LogError("Spawn failed from client due to lack of permissions.");
                    RollbackSpawnOnClient(player, data);
                    return;
                }
            }
            else if (_manager.isServer)
                return;

            _scene.ReplacePartialLocalHierarchy(data.prototype);
            if (HasConflict(player, data))
            {
                RejectAsyncSpawn(data);
                return;
            }
            if (_scene.isServer && !Validate(player, data))
            {
                RollbackSpawnOnClient(player, data);
                return;
            }

            if (data.prototype.framework.Count > 0)
            {
                var prefab = data.prototype.framework[0].pid.prefabId;
                if (_manager.prefabResolver.NeedsLoad(prefab))
                {
                    if (!data.isAsync)
                        LoadThenSpawn(data, flushData, prefab);
                    else
                    {
                        PurrLogger.LogError($"InstantiateAsync spawn {data.packetIdx} was rejected because prefab {prefab} is not loaded on this peer. Preload it before instantiating so reliable ordered traffic can be applied immediately.");
                        RejectAsyncSpawn(data);
                    }
                    return;
                }
            }
            CompleteReceivedSpawn(data, flushData);
        }

        private bool HasConflict(PlayerID player, SpawnPacket data)
        {
            for (int i = 0; i < data.prototype.framework.Count; i++)
            {
                var piece = data.prototype.framework[i];
                if (!_scene.TryGetIdentity(piece.id, out var existing))
                    continue;
                PurrLogger.LogError(
                    $"Spawn failed for player `{player}`. Identity with id `{piece.id}` already exists: `{existing.gameObject.name}`",
                    existing);
                return true;
            }
            return false;
        }

        private bool Validate(PlayerID player, SpawnPacket data)
        {
            for (int i = 0; i < _validators.Count; i++)
            {
                var validator = _validators[i];
                if (validator(player, data))
                    continue;

                var source = $"{validator.Method.DeclaringType?.Name}.{validator.Method.Name}";
                if (data.prototype.framework.Count > 0 && _manager.prefabResolver.TryGetPrefabData(
                        data.prototype.framework[0].pid.prefabId, out var entry) && entry.prefab)
                    PurrLogger.LogWarning($"Spawn validation of `{entry.prefab.name}` failed for player `{player}` by `{source}`");
                else
                    PurrLogger.LogWarning($"Spawn validation failed for player `{player}` by `{source}`");
                return false;
            }
            return true;
        }

        // Only regular spawns may wait for a prefab. Never retain the transport's buffers.
        private async void LoadThenSpawn(SpawnPacket data, bool flushData, PrefabID prefabId)
        {
            int session = _session;
            bool asServer = _scene.isServer;
            try
            {
                using var prototype = data.prototype.Clone();
                using var customData = data.customData.Duplicate();
                var loaded = await _manager.prefabResolver.LoadPrefabAsync(prefabId);
                if (session != _session || !_scene.isActive || _scene.isServer != asServer)
                    return;
                if (!loaded.prefab)
                {
                    PurrLogger.LogError($"ProcessSpawnWhenLoadedAsync: failed to load prefab {prefabId}.");
                    return;
                }
                data.prototype = prototype;
                data.customData = customData;
                CompleteReceivedSpawn(data, flushData);
            }
            catch (Exception e)
            {
                PurrLogger.LogError($"ProcessSpawnWhenLoadedAsync: exception for prefab {prefabId}: {e.Message}\n{e.StackTrace}");
            }
        }

        private void RejectAsyncSpawn(SpawnPacket packet)
        {
            if (!packet.isAsync)
                return;

            if (_scene.isServer)
                RollbackSpawnOnClient(packet.packetIdx.scope, packet);
            else
                asyncSpawns.Reject(packet);
        }

        private void CompleteReceivedSpawn(SpawnPacket data, bool flushData)
        {
            if (!data.isAsync)
            {
                CompleteSpawn(data, flushData, data.bypassPool);
                return;
            }

            if (_scene.isServer)
            {
                // Client-authoritative async spawns are integrated synchronously on the server so
                // reliable packets sent immediately after the source operation cannot overtake the
                // server identity. They still bypass pooling and relay asynchronously to observers.
                if (!CompleteSpawn(data, flushData, true))
                    RollbackSpawnOnClient(data.packetIdx.scope, data);
                return;
            }

            asyncSpawns.Begin(data, flushData);
        }

        private bool CompleteSpawn(SpawnPacket data, bool flushData, bool forceUnpooled = false)
        {
            var createdNids = DisposableList<NetworkIdentity>.Create(16);
            var go = _scene.Instantiate(data.prototype, createdNids.list, forceUnpooled);

            if (!go || createdNids.Count == 0)
            {
                PurrLogger.LogError($"CompleteSpawn: CreatePrototype failed for packet {data.packetIdx}.");
                createdNids.Dispose();
                if (go)
                    UnityProxy.DestroyDirectly(go);
                return false;
            }

            return CompleteSpawnWithInstance(data, flushData, go, createdNids);
        }

        public bool CompleteSpawnWithInstance(SpawnPacket data, bool flushData, GameObject go,
            DisposableList<NetworkIdentity> createdNids)
        {
            ulong ticket = 0;
            try
            {
                _scene.RegisterRemote(data, go, createdNids);
                var mode = !data.isAsync ? PendingSpawnQueue.Mode.Normal :
                    _scene.isServer ? PendingSpawnQueue.Mode.Relay : PendingSpawnQueue.Mode.AsyncRoot;
                ticket = pending.Stage(data.packetIdx, createdNids, mode);
                if (ticket == 0)
                {
                    PurrLogger.LogError($"CompleteSpawn: failed to add spawn packet {data.packetIdx} to pending spawns.");
                    RollbackFailedSpawn(go, createdNids);
                    return false;
                }

                if (mode == PendingSpawnQueue.Mode.AsyncRoot)
                    asyncSpawns.SendReady(data.packetIdx, true);

                asyncSpawns.ResumeWaiting();
                pending.ReplayFinish(data.packetIdx, ticket);
                pending.ReplayDespawns(data.prototype);
            }
            catch (Exception e)
            {
                PurrLogger.LogError($"CompleteSpawn: exception for packet {data.packetIdx}: {e.Message}\n{e.StackTrace}");

                // A Finish callback can commit and reuse the same ID before throwing.
                if (ticket != 0 && !pending.TryRollback(data.packetIdx, ticket))
                    return true;

                RollbackFailedSpawn(go, createdNids);
                return false;
            }

            if (flushData)
                _spawnBatches.Flush();
            return true;
        }

        private void RollbackFailedSpawn(GameObject go, DisposableList<NetworkIdentity> createdNids)
        {
            if (!createdNids.isDisposed)
            {
                for (var i = 0; i < createdNids.Count; i++)
                    _scene.RollbackFailedIdentity(createdNids[i]);
            }
            else if (go)
            {
                var identities = ListPool<NetworkIdentity>.Instantiate();
                go.GetComponentsInChildren(true, identities);
                for (var i = 0; i < identities.Count; i++)
                    _scene.RollbackFailedIdentity(identities[i]);
                ListPool<NetworkIdentity>.Destroy(identities);
            }

            if (!createdNids.isDisposed)
                createdNids.Dispose();

            if (go)
                UnityProxy.DestroyDirectly(go);
        }

        private void RollbackSpawnOnClient(PlayerID player, SpawnPacket data)
        {
            if (_scene.isServer)
                pending.Reject(data.packetIdx);

            if (data.prototype.framework.Count > 0)
            {
                var packet = new DespawnPacket
                {
                    sceneId = _sceneId,
                    parentId = data.prototype.framework[0].id
                };
                _playersManager.Send(player, packet);
            }
        }

    }
}
