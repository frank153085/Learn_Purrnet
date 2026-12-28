using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Pooling;
using Unity.Profiling;

namespace PurrNet.Modules
{
    // Owns outgoing packets and their pooled lists for one scene. SpawnPacketBatch
    // remains the wire format. The hierarchy handles per-identity lifecycle callbacks.
    internal sealed class SpawnPacketBatcher
    {
        private static readonly ProfilerMarker _flushSpawnMarker = new ProfilerMarker("PurrNet.Hierarchy.FlushSpawn");

        private readonly SceneID _sceneId;
        private readonly IPlayerBroadcaster _players;
        private readonly Action<PlayerID, DisposableList<SpawnPacket>, int, bool> _onProcessed;
        private readonly Action _clearPrototypeCache;
        private readonly Action<PlayerID> _kickFailedPlayer;

        private ulong _nextPacketIdx;
        private readonly Dictionary<PlayerID, SpawnPacketBatch> _spawnPackets = new();
        private readonly Dictionary<NetworkID, ulong> _spawnIdxByRoot = new();

        private readonly HashSet<NetworkID> _despawnedSinceFlush = new();
        private bool _spawnFlushDeferred;

        private readonly List<(PlayerID player, DisposableList<DespawnPacket> despawns)> _heldDespawns = new();
        private readonly List<NetworkID> _heldDespawnedIds = new();
        private readonly List<(PlayerID first, List<PlayerID> members)> _batchGroups = new();

        // Failed players are excluded from subsequent batches until the end of
        // PostNetworkMessages. Kicking inside Flush would re-enter the hierarchy.
        private readonly HashSet<PlayerID> _spawnFlushFailedPlayers = new();
        private readonly List<PlayerID> _spawnFlushFailedScratch = new();

        public SpawnPacketBatcher(SceneID sceneId, IPlayerBroadcaster players,
            Action<PlayerID, DisposableList<SpawnPacket>, int, bool> onProcessed, Action clearPrototypeCache,
            Action<PlayerID> kickFailedPlayer)
        {
            _sceneId = sceneId;
            _players = players;
            _onProcessed = onProcessed;
            _clearPrototypeCache = clearPrototypeCache;
            _kickFailedPlayer = kickFailedPlayer;
        }

        public ulong AllocateIndex(List<NetworkIdentity> identities, bool groupByRoot)
        {
            if (!groupByRoot) return NextIndex();

            FlushIfRespawningDespawnedId(identities);
            if (identities.Count == 0 || !identities[0]) return NextIndex();

            var root = identities[0].id;
            return root.HasValue ? IndexForRoot(root.Value) : NextIndex();
        }

        public void SendImmediate(PlayerID player, SpawnPacket packet)
        {
            try
            {
                if (player.isServer) _players.SendToServer(packet);
                else _players.Send(player, packet);
            }
            finally
            {
                packet.Dispose();
            }
        }

        public ulong NextIndex() => _nextPacketIdx++;

        public ulong IndexForRoot(NetworkID rootId)
        {
            if (!_spawnIdxByRoot.TryGetValue(rootId, out var idx))
            {
                idx = _nextPacketIdx++;
                _spawnIdxByRoot.Add(rootId, idx);
            }
            return idx;
        }

        public void AddSpawn(PlayerID player, in SpawnPacket packet)
        {
            if (_spawnPackets.TryGetValue(player, out var batch))
            {
                batch.spawnPackets.Add(packet);
                return;
            }

            batch = new SpawnPacketBatch(_sceneId, DisposableList<SpawnPacket>.Create(),
                DisposableList<DespawnPacket>.Create());
            batch.spawnPackets.Add(packet);
            _spawnPackets.Add(player, batch);
        }

        public void AddDespawn(PlayerID player, in DespawnPacket packet)
        {
            if (_spawnPackets.TryGetValue(player, out var batch))
            {
                batch.despawnPackets.Add(packet);
                return;
            }

            batch = new SpawnPacketBatch(_sceneId, DisposableList<SpawnPacket>.Create(),
                DisposableList<DespawnPacket>.Create());
            batch.despawnPackets.Add(packet);
            _spawnPackets.Add(player, batch);
        }

        // Catch-up sends this batch directly and assumes responsibility for disposal.
        public void FlushHostView(ISpawnFinishQueue finishes)
        {
            if (!TryTakeHostView(out var batch))
                return;

            try
            {
                _players.Send(PlayerID.hostView, batch);

                for (var i = 0; i < batch.spawnPackets.Count; i++)
                    finishes.EnqueueFinish(batch.spawnPackets[i].packetIdx);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogException(e);
            }
            finally
            {
                batch.Dispose();
            }
        }

        public bool TryTakeHostView(out SpawnPacketBatch batch) =>
            _spawnPackets.Remove(PlayerID.hostView, out batch);

        public void DeferFlush() => _spawnFlushDeferred = true;

        public void RecordDespawn(NetworkID id) => _despawnedSinceFlush.Add(id);

        // Sends the tick's deferred spawns ahead of another reliable-ordered message. Queued
        // despawns stay queued: RPCs about to be flushed for those objects must still precede them.
        public void FlushDeferredSpawns()
        {
            if (!_spawnFlushDeferred)
                return;

            _heldDespawns.Clear();
            foreach (var (player, batch) in _spawnPackets)
            {
                if (batch.despawnPackets.Count > 0)
                    _heldDespawns.Add((player, batch.despawnPackets));
            }

            for (var i = 0; i < _heldDespawns.Count; i++)
            {
                var player = _heldDespawns[i].player;
                var batch = _spawnPackets[player];
                if (batch.spawnPackets.Count == 0)
                {
                    batch.spawnPackets.Dispose();
                    _spawnPackets.Remove(player);
                    continue;
                }

                batch.despawnPackets = DisposableList<DespawnPacket>.Create();
                _spawnPackets[player] = batch;
            }

            _heldDespawnedIds.Clear();
            _heldDespawnedIds.AddRange(_despawnedSinceFlush);

            try
            {
                Flush();
            }
            finally
            {
                // A failed spawn send must not drop unrelated despawns or their ordering barrier.
                RestoreHeldDespawns();
            }
        }

        private void RestoreHeldDespawns()
        {
            for (var i = 0; i < _heldDespawns.Count; i++)
            {
                var (player, despawns) = _heldDespawns[i];
                _spawnPackets[player] = new SpawnPacketBatch(_sceneId, DisposableList<SpawnPacket>.Create(), despawns);
            }

            for (var i = 0; i < _heldDespawnedIds.Count; i++)
                _despawnedSinceFlush.Add(_heldDespawnedIds[i]);

            _heldDespawns.Clear();
            _heldDespawnedIds.Clear();
        }

        // Batches carry all spawns before all despawns, so an id despawned earlier in this
        // flush window must be sent before it is spawned again.
        public void FlushIfRespawningDespawnedId(List<NetworkIdentity> spawned)
        {
            if (_despawnedSinceFlush.Count == 0)
                return;

            for (var i = 0; i < spawned.Count; i++)
            {
                var id = spawned[i] ? spawned[i].id : null;
                if (id.HasValue && _despawnedSinceFlush.Contains(id.Value))
                {
                    Flush();
                    return;
                }
            }
        }

        private static bool SamePrototype(in GameObjectPrototype a, in GameObjectPrototype b)
        {
            if (a.framework.list != null && ReferenceEquals(a.framework.list, b.framework.list) &&
                ReferenceEquals(a.path, b.path))
                return true;

            if (a.position != b.position || a.rotation != b.rotation || a.scale != b.scale ||
                !Nullable.Equals(a.parentID, b.parentID) || a.defaultParentSiblingIndex != b.defaultParentSiblingIndex)
                return false;

            if (!SameInts(a.path, b.path))
                return false;

            var fa = a.framework;
            var fb = b.framework;
            if (fa.list != null && ReferenceEquals(fa.list, fb.list))
                return true;

            if (fa.Count != fb.Count)
                return false;

            for (var i = 0; i < fa.Count; i++)
            {
                var pa = fa[i];
                var pb = fb[i];
                if (!pa.pid.Equals(pb.pid) || !pa.id.Equals(pb.id) || pa.childCount.value != pb.childCount.value ||
                    pa.isActive != pb.isActive || !pa.localTransform.Equals(pb.localTransform) ||
                    !SameInts(pa.inversedRelativePath, pb.inversedRelativePath))
                    return false;
            }

            return true;
        }

        private static bool SameInts(int[] a, int[] b)
        {
            int la = a?.Length ?? 0;
            int lb = b?.Length ?? 0;
            if (la != lb)
                return false;
            for (var i = 0; i < la; i++)
            {
                if (a![i] != b![i])
                    return false;
            }

            return true;
        }

        private static bool SameBatch(in SpawnPacketBatch a, in SpawnPacketBatch b)
        {
            var sa = a.spawnPackets;
            var sb = b.spawnPackets;
            if (sa.Count != sb.Count)
                return false;

            for (var i = 0; i < sa.Count; i++)
            {
                var pa = sa[i];
                var pb = sb[i];
                if (!pa.packetIdx.SameWire(pb.packetIdx) || pa.isAsync != pb.isAsync || pa.bypassPool != pb.bypassPool ||
                    !pa.customData.Equals(pb.customData) || !SamePrototype(pa.prototype, pb.prototype))
                    return false;
            }

            var da = a.despawnPackets;
            var db = b.despawnPackets;
            if (da.Count != db.Count)
                return false;

            for (var i = 0; i < da.Count; i++)
            {
                if (!da[i].parentId.Equals(db[i].parentId) || da[i].destroyAsync != db[i].destroyAsync)
                    return false;
            }

            return true;
        }

        public void Flush()
        {
            using var _ = _flushSpawnMarker.Auto();
            _spawnFlushDeferred = false;
            _spawnIdxByRoot.Clear();
            _despawnedSinceFlush.Clear();

            if (_spawnPackets.Count == 0)
            {
                _clearPrototypeCache();
                return;
            }

            // Whatever happens below, the queued batches must be released and cleared. Leaving them
            // queued after a failed send makes every later flush fail again with a bigger batch.
            try
            {
                GroupByPayload();
                SendGroups();

                // Run per-player callbacks only after all groups have been sent. Server-bound
                // batches are ungrouped and are sent here in the original queue order.
                foreach (var (player, batch) in _spawnPackets)
                {
                    int count = batch.spawnPackets.Count;
                    // Client-bound despawns were already sent and have no spawn callbacks.
                    if (count == 0 && !player.isServer)
                        continue;

                    bool failed = _spawnFlushFailedPlayers.Contains(player);
                    if (player.isServer)
                        _players.SendToServer(batch);
                    _onProcessed(player, batch.spawnPackets, count, failed);
                }
            }
            finally
            {
                for (var g = 0; g < _batchGroups.Count; g++)
                    ListPool<PlayerID>.Destroy(_batchGroups[g].members);
                _batchGroups.Clear();

                foreach (var pair in _spawnPackets)
                {
                    try
                    {
                        pair.Value.Dispose();
                    }
                    catch (Exception e)
                    {
                        PurrLogger.LogException(e);
                    }
                }

                _spawnPackets.Clear();
                _clearPrototypeCache();
            }
        }

        private void GroupByPayload()
        {
            foreach (var (player, batch) in _spawnPackets)
            {
                if (player.isServer || _spawnFlushFailedPlayers.Contains(player))
                    continue;

                bool grouped = false;
                for (var g = 0; g < _batchGroups.Count && !grouped; g++)
                {
                    var group = _batchGroups[g];
                    if (SameBatch(_spawnPackets[group.first], batch))
                    {
                        group.members.Add(player);
                        grouped = true;
                    }
                }

                if (!grouped)
                {
                    var members = ListPool<PlayerID>.Instantiate();
                    members.Add(player);
                    _batchGroups.Add((player, members));
                }
            }
        }

        private void SendGroups()
        {
            for (var g = 0; g < _batchGroups.Count; g++)
            {
                var (first, members) = _batchGroups[g];
                var batch = _spawnPackets[first];
                try
                {
                    if (members.Count == 1)
                        _players.Send(first, batch);
                    else
                        _players.Send(members, batch);
                }
                catch (Exception e)
                {
                    // Swallowed on purpose: the exception would otherwise abort the host code
                    // that triggered this flush (a spawn, despawn or parent change) half-way.
                    // For a group send the exception does not say which members got the batch,
                    // so the whole group is treated as failed.
                    for (var m = 0; m < members.Count; m++)
                        _spawnFlushFailedPlayers.Add(members[m]);

                    PurrLogger.LogError(
                        $"Failed to send spawn batch ({batch.spawnPackets.Count} spawns, {batch.despawnPackets.Count} despawns) " +
                        $"in scene {_sceneId} to {string.Join(", ", members)}. " +
                        $"These players are missing objects and will be kicked. Error: {e.Message}",
                        filePath: HierarchyV2.SpawnLogSource);
                }
            }
        }

        public void KickFailedPlayers()
        {
            if (_spawnFlushFailedPlayers.Count == 0)
                return;

            _spawnFlushFailedScratch.Clear();
            _spawnFlushFailedScratch.AddRange(_spawnFlushFailedPlayers);
            _spawnFlushFailedPlayers.Clear();

            for (var i = 0; i < _spawnFlushFailedScratch.Count; i++)
            {
                _kickFailedPlayer(_spawnFlushFailedScratch[i]);
            }

            _spawnFlushFailedScratch.Clear();
        }
    }
}
