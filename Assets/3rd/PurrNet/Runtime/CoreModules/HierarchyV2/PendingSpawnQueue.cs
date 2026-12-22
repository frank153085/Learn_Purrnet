using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Pooling;

namespace PurrNet.Modules
{
    // One scene's received spawns, from identity registration until FinishSpawn.
    // The queue owns the pooled identity lists until completion, cancellation or rollback.
    [DontPack]
    internal sealed class PendingSpawnQueue
    {
        private readonly Dictionary<SpawnID, DisposableList<NetworkIdentity>> _pending = new();
        private readonly HashSet<SpawnID> _asyncPending = new();
        private readonly HashSet<SpawnID> _asyncRelays = new();
        private readonly HashSet<SpawnID> _cancelled = new();
        private readonly List<(SpawnID packetIdx, PlayerID sender)> _finishes = new();
        private readonly List<DespawnPacket> _despawns = new();
        private DisposableList<NetworkID> _localEchoes;

        private readonly Action<SpawnID, PlayerID, DisposableList<NetworkIdentity>, int> _finish;
        private readonly Action<DespawnPacket> _despawn;

        public PendingSpawnQueue(Action<SpawnID, PlayerID, DisposableList<NetworkIdentity>, int> finish,
            Action<DespawnPacket> despawn)
        {
            _finish = finish;
            _despawn = despawn;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryStage(SpawnID id, DisposableList<NetworkIdentity> identities) =>
            _pending.TryAdd(id, identities);

        public bool Contains(SpawnID id) => _pending.ContainsKey(id);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void MarkAsync(SpawnID id) => _asyncPending.Add(id);

        public void MarkAsyncRelay(SpawnID id) => _asyncRelays.Add(id);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool ConsumeAsyncRelay(SpawnID id) => _asyncRelays.Count > 0 && _asyncRelays.Remove(id);

        public void Reject(SpawnID id) => _cancelled.Add(id);

        // A duplicate packet never acquired the original transaction's list.
        // The caller needs the identities for rollback and returns the list to the pool.
        public DisposableList<NetworkIdentity> Rollback(SpawnID id, bool ownsPendingEntry)
        {
            DisposableList<NetworkIdentity> identities = default;
            if (ownsPendingEntry)
                _pending.Remove(id, out identities);

            _asyncPending.Remove(id);
            _asyncRelays.Remove(id);
            return identities;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool TryTake(SpawnID id, out DisposableList<NetworkIdentity> identities)
        {
            if (!_pending.Remove(id, out identities))
                return false;

            if (_asyncPending.Count > 0)
                _asyncPending.Remove(id);
            return true;
        }

        public void ReceiveFinish(SpawnID id, PlayerID sender)
        {
            if (_cancelled.Count > 0 && _cancelled.Remove(id))
                return;

            if (!TryTake(id, out var list))
            {
                _finishes.Add((id, sender));
                return;
            }

            using (list)
            {
                int count = list.Count;
                if (count > 0 && (!list[0] || !list[0].isSpawned))
                {
                    ConsumeAsyncRelay(id);
                    return;
                }

                _finish(id, id.scope, list, count);
            }
        }

        public void ReplayFinish(SpawnID id)
        {
            // Only the newest matching Finish is consumed. A buffered Finish uses
            // its recorded sender, whereas an immediate Finish uses the spawn scope.
            for (int i = _finishes.Count - 1; i >= 0; i--)
            {
                var (idx, sender) = _finishes[i];
                if (!idx.Equals(id))
                    continue;

                _finishes.RemoveAt(i);
                if (!TryTake(id, out var list))
                    return;

                bool disposeList = true;
                try
                {
                    int count = list.Count;
                    if (count > 0 && !list[0])
                        return;

                    // A live root can still be awaiting registration. Transfer its
                    // list back to the queue until another Finish arrives.
                    if (count > 0 && !list[0].isSpawned)
                    {
                        _pending.Add(id, list);
                        disposeList = false;
                        return;
                    }

                    _finish(id, sender, list, count);
                }
                finally
                {
                    if (disposeList && !list.isDisposed)
                        list.Dispose();
                }
                return;
            }
        }

        public void RemoveBufferedFinishes(SpawnID id)
        {
            for (int i = _finishes.Count - 1; i >= 0; i--)
            {
                if (_finishes[i].packetIdx.Equals(id))
                    _finishes.RemoveAt(i);
            }
        }

        public void CancelAsyncRoot(NetworkIdentity identity)
        {
            if (_asyncPending.Count == 0 || !identity)
                return;

            // A nested despawn is part of the staged transaction: FinishSpawn must still
            // complete its surviving identities. Only cancelling the async root removes
            // the whole transaction because the server may intentionally omit its Finish.
            SpawnID found = default;
            DisposableList<NetworkIdentity> list = default;
            bool hasFound = false;

            foreach (var packetIdx in _asyncPending)
            {
                if (!_pending.TryGetValue(packetIdx, out var pending) ||
                    pending.Count == 0 || pending[0] != identity)
                    continue;

                found = packetIdx;
                list = pending;
                hasFound = true;
                break;
            }

            if (!hasFound)
                return;

            _pending.Remove(found);
            if (!list.isDisposed)
                list.Dispose();
            _asyncPending.Remove(found);

            RemoveBufferedFinishes(found);
        }

        public void BufferDespawn(DespawnPacket packet)
        {
            if (!ConsumeLocalEcho(packet.parentId))
                _despawns.Add(packet);
        }

        public void ReplayDespawns(GameObjectPrototype prototype)
        {
            // Detach every match before invoking callbacks. Reentrant despawns stay
            // queued for a later replay, and the original packets run in arrival order.
            List<DespawnPacket> matched = null;
            for (int i = _despawns.Count - 1; i >= 0; i--)
            {
                var packet = _despawns[i];
                for (int j = 0; j < prototype.framework.Count; j++)
                {
                    if (prototype.framework[j].id != packet.parentId)
                        continue;

                    _despawns.RemoveAt(i);
                    matched ??= new List<DespawnPacket>();
                    matched.Add(packet);
                    break;
                }
            }

            if (matched == null)
                return;

            for (int i = matched.Count - 1; i >= 0; i--)
                _despawn(matched[i]);
        }

        public bool RemoveBufferedDespawnsFor(NetworkID rootId)
        {
            bool removed = false;
            for (var i = _despawns.Count - 1; i >= 0; i--)
            {
                if (_despawns[i].parentId != rootId)
                    continue;

                _despawns.RemoveAt(i);
                removed = true;
            }
            return removed;
        }

        public void TrackLocalEcho(NetworkID identityId)
        {
            if (_localEchoes.isDisposed)
                _localEchoes = DisposableList<NetworkID>.Create(1);
            if (!_localEchoes.Contains(identityId))
                _localEchoes.Add(identityId);
        }

        private bool ConsumeLocalEcho(NetworkID identityId)
        {
            if (_localEchoes.isDisposed ||
                !_localEchoes.Remove(identityId))
                return false;

            if (_localEchoes.Count == 0)
                _localEchoes.Dispose();
            return true;
        }

        public void ClearLocalEchoes() => _localEchoes.Dispose();

        public void ClearAsyncMarkers()
        {
            _asyncRelays.Clear();
            _cancelled.Clear();
            _asyncPending.Clear();
        }
    }
}
