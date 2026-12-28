using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Pooling;

namespace PurrNet.Modules
{
    // Ready transactions may enqueue or revoke a finish until grouping starts.
    internal interface ISpawnFinishQueue
    {
        void EnqueueFinish(SpawnID id);
        void RevokeFinish(SpawnID id);
    }

    // A local spawn has two separate milestones. Notify OnSpawnSent before RPCs
    // flush, then send FinishSpawn packets and drain local OnSpawned callbacks.
    [DontPack]
    internal sealed class SpawnCompletionQueue : ISpawnFinishQueue
    {
        private readonly SceneID _sceneId;
        private readonly IPlayerBroadcaster _players;
        private readonly Action<NetworkIdentity, bool> _completeLocal;

        private HashSet<NetworkIdentity> _pending = new();
        private HashSet<NetworkIdentity> _draining = new();
        private readonly HashSet<NetworkIdentity> _notified = new();
        private bool _flushingLocal;

        private readonly List<SpawnID> _finishes = new();
        private readonly Dictionary<SpawnID, List<PlayerID>> _targets = new();
        private readonly List<SpawnID> _order = new();
        private bool _flushingFinishes;

        public SpawnCompletionQueue(SceneID sceneId, IPlayerBroadcaster players,
            Action<NetworkIdentity, bool> completeLocal)
        {
            _sceneId = sceneId;
            _players = players;
            _completeLocal = completeLocal;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnqueueLocal(NetworkIdentity identity)
        {
            if (!_flushingLocal || !_draining.Contains(identity))
                _pending.Add(identity);
        }

        public bool IsPending(NetworkIdentity identity) =>
            _pending.Contains(identity) || (_flushingLocal && _draining.Contains(identity));

        public bool TryBeginHostCatchup(NetworkIdentity identity)
        {
            if (identity is null || !identity.isSpawned || identity.IsSpawned(false) ||
                !identity.id.HasValue || IsPending(identity))
                return false;

            identity.SetIsSpawned(true, false);
            identity.TriggerEarlySpawnEvent(false);
            return true;
        }

        public void CancelLocal(NetworkIdentity identity)
        {
            _pending.Remove(identity);
            _draining.Remove(identity);
            _notified.Remove(identity);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CompleteBeforeDespawn(NetworkIdentity identity, bool isHost)
        {
            if (!_pending.Remove(identity) && !_draining.Remove(identity))
                return;

            _notified.Remove(identity);
            if (identity && identity.isSpawned)
                _completeLocal(identity, isHost);
        }

        public void NotifySent()
        {
            // A failed FinishSpawn leaves the local spawns pending until the next flush.
            if (_flushingLocal || _pending.Count == _notified.Count)
                return;

            var snapshot = ListPool<NetworkIdentity>.Instantiate(_pending.Count);
            try
            {
                snapshot.AddRange(_pending);
                for (var i = 0; i < snapshot.Count; i++)
                {
                    var nid = snapshot[i];
                    if (nid && nid.isSpawned && _pending.Contains(nid) && _notified.Add(nid))
                        nid.TriggerOnSpawnSent();
                }
            }
            finally
            {
                ListPool<NetworkIdentity>.Destroy(snapshot);
            }
        }

        public void FlushLocal(bool isHost)
        {
            if (_flushingLocal || _pending.Count == 0)
                return;

            // Iterate a snapshot so cancellations can remove later entries. A
            // re-enqueued identity belongs to the next flush, even after reuse.
            var snapshot = ListPool<NetworkIdentity>.Instantiate(_pending.Count);
            _flushingLocal = true;
            (_pending, _draining) = (_draining, _pending);
            try
            {
                snapshot.AddRange(_draining);
                foreach (var identity in snapshot)
                {
                    if (!_draining.Remove(identity))
                        continue;

                    // Commit before calling user code. Even a throwing callback
                    // may have already completed both host roles.
                    _notified.Remove(identity);
                    if (identity && identity.isSpawned)
                        _completeLocal(identity, isHost);
                }
            }
            finally
            {
                // Only untouched entries keep their OnSpawnSent state for retry.
                if (_draining.Count != 0)
                    _pending.UnionWith(_draining);
                _draining.Clear();
                _flushingLocal = false;
                ListPool<NetworkIdentity>.Destroy(snapshot);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnqueueFinish(SpawnID id) => _finishes.Add(id);

        // Preserve duplicate targets. Each cancelled transaction revokes one occurrence.
        void ISpawnFinishQueue.RevokeFinish(SpawnID id) => _finishes.Remove(id);

        public void FlushFinishes(bool asServer, AsyncObserverTracker asyncObservers)
        {
            int count = _finishes.Count;
            if (count == 0 || _flushingFinishes)
                return;

            _flushingFinishes = true;
            try
            {
                if (asServer)
                    FlushServer(count, asyncObservers);
                else
                    FlushClient(count);

                // A synchronous send can append work for the next flush.
                _finishes.RemoveRange(0, count);
            }
            finally
            {
                _flushingFinishes = false;
            }
        }

        private void FlushClient(int count)
        {
            if (count == 1)
            {
                _players.SendToServer(FinishPacket(_finishes[0]));
                return;
            }

            using var ids = DisposableList<SpawnID>.Create(count);
            for (int i = 0; i < count; i++)
                ids.Add(_finishes[i]);

            _players.SendToServer(new FinishSpawnPacketBatch { sceneId = _sceneId, packetIds = ids });
        }

        private void FlushServer(int count, AsyncObserverTracker asyncObservers)
        {
            int sent = 0;
            try
            {
                // One finish needs neither a grouping table nor a rented recipient list.
                if (count == 1)
                {
                    var id = _finishes[0];
                    asyncObservers.BeginFinish(id);
                    _players.Send(id.target, FinishPacket(id.WithTarget(default)));
                    return;
                }

                GroupFinishes(count, asyncObservers);
                while (sent < _order.Count)
                {
                    // Only adjacent keys with the same ordered recipients can share a packet.
                    var targets = _targets[_order[sent]];
                    int end = sent + 1;
                    while (end < _order.Count && PlayerListsEqual(targets, _targets[_order[end]]))
                        end++;

                    SendGroup(sent, end, targets);
                    sent = end;
                }
            }
            catch
            {
                RetainUnsent(count, sent, asyncObservers);
                throw;
            }
            finally
            {
                asyncObservers.EndFinishBatch();
                if (_targets.Count > 0)
                {
                    foreach (var targets in _targets.Values)
                        ListPool<PlayerID>.Destroy(targets);
                    _targets.Clear();
                    _order.Clear();
                }
            }
        }

        private FinishSpawnPacket FinishPacket(SpawnID id) => new() { sceneId = _sceneId, packetIdx = id };

        private void GroupFinishes(int count, AsyncObserverTracker asyncObservers)
        {
            for (int i = 0; i < count; i++)
            {
                var id = _finishes[i];
                var key = id.WithTarget(default);
                if (!_targets.TryGetValue(key, out var targets))
                {
                    targets = ListPool<PlayerID>.Instantiate();
                    _targets.Add(key, targets);
                    _order.Add(key);
                }

                targets.Add(id.target);
                asyncObservers.BeginFinish(id);
            }
        }

        private void SendGroup(int start, int end, List<PlayerID> targets)
        {
            if (end == start + 1)
            {
                var packet = FinishPacket(_order[start]);
                if (targets.Count == 1)
                    _players.Send(targets[0], packet);
                else
                    _players.Send(targets, packet);
                return;
            }

            using var ids = DisposableList<SpawnID>.Create(end - start);
            for (int i = start; i < end; i++)
                ids.Add(_order[i]);

            var batch = new FinishSpawnPacketBatch { sceneId = _sceneId, packetIds = ids };
            if (targets.Count == 1)
                _players.Send(targets[0], batch);
            else
                _players.Send(targets, batch);
        }

        private void RetainUnsent(int count, int sent, AsyncObserverTracker asyncObservers)
        {
            // One key can occur at multiple positions in the original queue. Remove
            // successful keys from the lookup before compacting the original prefix.
            for (int i = 0; i < sent; i++)
            {
                if (_targets.Remove(_order[i], out var targets))
                    ListPool<PlayerID>.Destroy(targets);
            }

            int kept = 0;
            for (int i = 0; i < count; i++)
            {
                var id = _finishes[i];
                if (sent > 0 && !_targets.ContainsKey(id.WithTarget(default)))
                    continue;

                if (asyncObservers.TryRestoreFinish(id))
                    _finishes[kept++] = id;
            }
            _finishes.RemoveRange(kept, count - kept);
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
