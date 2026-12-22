using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Pooling;

namespace PurrNet.Modules
{
    // A local spawn has two separate milestones. Notify OnSpawnSent before RPCs
    // flush, then send FinishSpawn packets and drain local OnSpawned callbacks.
    [DontPack]
    internal sealed class SpawnCompletionQueue
    {
        private readonly SceneID _sceneId;
        private readonly IPlayerBroadcaster _players;
        private readonly AsyncObserverTracker _asyncObservers;
        private readonly Action<NetworkIdentity, bool> _completeLocal;

        private HashSet<NetworkIdentity> _pending = new();
        private HashSet<NetworkIdentity> _draining = new();

        // Shared with AsyncObserverTracker so a visibility change can still revoke
        // a Ready transaction up to the moment its finish is grouped for sending.
        private readonly List<SpawnID> _finishes;
        private readonly Dictionary<SpawnID, List<PlayerID>> _targets = new();
        private readonly List<SpawnID> _order = new();

        public SpawnCompletionQueue(SceneID sceneId, IPlayerBroadcaster players, AsyncObserverTracker asyncObservers,
            List<SpawnID> finishes, Action<NetworkIdentity, bool> completeLocal)
        {
            _sceneId = sceneId;
            _players = players;
            _asyncObservers = asyncObservers;
            _finishes = finishes;
            _completeLocal = completeLocal;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnqueueLocal(NetworkIdentity identity) => _pending.Add(identity);

        public bool IsPending(NetworkIdentity identity) => _pending.Contains(identity);

        public void CancelLocal(NetworkIdentity identity)
        {
            _pending.Remove(identity);
            _draining.Remove(identity);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CompleteBeforeDespawn(NetworkIdentity identity, bool isHost)
        {
            if (_pending.Remove(identity) && identity && identity.isSpawned)
                _completeLocal(identity, isHost);
        }

        public void NotifySent()
        {
            if (_pending.Count == 0)
                return;

            var snapshot = ListPool<NetworkIdentity>.Instantiate();
            snapshot.AddRange(_pending);

            for (var i = 0; i < snapshot.Count; i++)
            {
                var nid = snapshot[i];
                if (!nid || !nid.isSpawned)
                    continue;
                nid.TriggerOnSpawnSent();
            }

            ListPool<NetworkIdentity>.Destroy(snapshot);
        }

        public void FlushLocal(bool isHost)
        {
            // User callbacks can enqueue more spawns. Leave those for the next flush.
            var current = _pending;
            _pending = _draining;
            _draining = current;

            foreach (var identity in current)
            {
                if (identity && identity.isSpawned)
                    _completeLocal(identity, isHost);
            }

            current.Clear();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnqueueFinish(SpawnID id) => _finishes.Add(id);

        public void FlushFinishes(bool asServer)
        {
            if (_finishes.Count == 0)
                return;

            if (!asServer)
            {
                if (_finishes.Count == 1)
                {
                    _players.SendToServer(new FinishSpawnPacket
                    {
                        sceneId = _sceneId,
                        packetIdx = _finishes[0]
                    });
                }
                else
                {
                    using var ids = DisposableList<SpawnID>.Create(_finishes.Count);
                    for (var i = 0; i < _finishes.Count; i++)
                        ids.Add(_finishes[i]);

                    _players.SendToServer(new FinishSpawnPacketBatch
                    {
                        sceneId = _sceneId,
                        packetIds = ids
                    });
                }

                _finishes.Clear();
                return;
            }

            for (var i = 0; i < _finishes.Count; i++)
            {
                var toComplete = _finishes[i];
                var key = toComplete.WithTarget(default);
                if (!_targets.TryGetValue(key, out var targets))
                {
                    targets = ListPool<PlayerID>.Instantiate();
                    _targets.Add(key, targets);
                    _order.Add(key);
                }

                targets.Add(toComplete.target);

                _asyncObservers.MarkFinished(toComplete);
            }

            if (_order.Count == 1)
            {
                var key = _order[0];
                var targets = _targets[key];
                var packet = new FinishSpawnPacket
                {
                    sceneId = _sceneId,
                    packetIdx = key
                };

                if (targets.Count == 1)
                    _players.Send(targets[0], packet);
                else
                    _players.Send(targets, packet);
                ListPool<PlayerID>.Destroy(targets);
            }
            else
            {
                // Batch consecutive keys targeting the exact same player set into one FinishSpawnPacketBatch.
                int i = 0;
                while (i < _order.Count)
                {
                    var firstTargets = _targets[_order[i]];
                    int runEnd = i + 1;
                    while (runEnd < _order.Count &&
                           PlayerListsEqual(firstTargets, _targets[_order[runEnd]]))
                    {
                        runEnd++;
                    }

                    int runLen = runEnd - i;
                    if (runLen == 1)
                    {
                        var packet = new FinishSpawnPacket
                        {
                            sceneId = _sceneId,
                            packetIdx = _order[i]
                        };
                        if (firstTargets.Count == 1)
                            _players.Send(firstTargets[0], packet);
                        else
                            _players.Send(firstTargets, packet);
                    }
                    else
                    {
                        using var ids = DisposableList<SpawnID>.Create(runLen);
                        for (int k = i; k < runEnd; k++)
                            ids.Add(_order[k]);

                        var batch = new FinishSpawnPacketBatch
                        {
                            sceneId = _sceneId,
                            packetIds = ids
                        };
                        if (firstTargets.Count == 1)
                            _players.Send(firstTargets[0], batch);
                        else
                            _players.Send(firstTargets, batch);
                    }

                    for (int k = i; k < runEnd; k++)
                        ListPool<PlayerID>.Destroy(_targets[_order[k]]);

                    i = runEnd;
                }
            }

            _targets.Clear();
            _order.Clear();
            _finishes.Clear();
        }

        private static bool PlayerListsEqual(List<PlayerID> a, List<PlayerID> b)
        {
            int count = a.Count;
            if (count != b.Count)
                return false;
            for (int i = 0; i < count; i++)
            {
                if (a[i] != b[i])
                    return false;
            }
            return true;
        }
    }
}
