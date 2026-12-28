using System;
using System.Collections.Generic;
using PurrNet.Pooling;

namespace PurrNet.Modules
{
    // One scene's received spawns, from identity registration until FinishSpawn.
    // The queue owns the pooled identity lists until completion, cancellation or rollback.
    [DontPack]
    internal sealed class PendingSpawnQueue
    {
        internal enum Mode : byte { Normal, AsyncRoot, Relay }

        // A packet ID can be reused while its previous Finish callback is unwinding.
        // Only the invocation that staged this particular entry may take it back.
        private readonly Dictionary<SpawnID, (ulong ticket, DisposableList<NetworkIdentity> list, Mode mode)> _pending = new();
        private readonly HashSet<SpawnID> _async = new();
        private ulong _sequence;
        private readonly HashSet<SpawnID> _cancelled = new();
        private readonly List<(SpawnID packetIdx, PlayerID sender)> _finishes = new();
        private readonly List<DespawnPacket> _despawns = new();
        private DisposableList<NetworkID> _localEchoes;

        private readonly Action<SpawnID, PlayerID, DisposableList<NetworkIdentity>, bool> _finish;
        private readonly Action<DespawnPacket> _despawn;

        public PendingSpawnQueue(Action<SpawnID, PlayerID, DisposableList<NetworkIdentity>, bool> finish,
            Action<DespawnPacket> despawn)
        {
            _finish = finish;
            _despawn = despawn;
        }

        public ulong Stage(SpawnID id, DisposableList<NetworkIdentity> identities, Mode mode = Mode.Normal)
        {
            ulong ticket = ++_sequence;
            if (!_pending.TryAdd(id, (ticket, identities, mode)))
                return 0;

            if (mode != Mode.Normal)
                _async.Add(id);
            return ticket;
        }

        public bool Contains(SpawnID id) => _pending.ContainsKey(id);

        public void Reject(SpawnID id) => _cancelled.Add(id);

        // On success the caller regains ownership of the original list.
        public bool TryRollback(SpawnID id, ulong ticket)
        {
            if (!_pending.TryGetValue(id, out var entry) || entry.ticket != ticket)
                return false;

            _pending.Remove(id);
            _async.Remove(id);
            return true;
        }

        public void ReceiveFinish(SpawnID id, PlayerID sender)
        {
            if (_cancelled.Count > 0 && _cancelled.Remove(id))
                return;

            if (!TryFinish(id, id.scope))
                _finishes.Add((id, sender));
        }

        private bool TryFinish(SpawnID id, PlayerID spawner)
        {
            if (!_pending.Remove(id, out var entry))
                return false;

            _async.Remove(id);
            using var list = entry.list;
            if (list.Count == 0 || (list[0] && list[0].isSpawned))
                _finish(id, spawner, list, entry.mode == Mode.Relay);
            return true;
        }

        public void ReplayFinish(SpawnID id, ulong ticket)
        {
            if (_finishes.Count == 0 || !_pending.TryGetValue(id, out var entry) || entry.ticket != ticket)
                return;

            // Immediate Finish uses the scope. A buffered Finish uses its recorded sender.
            for (int i = _finishes.Count - 1; i >= 0; i--)
            {
                var (idx, sender) = _finishes[i];
                if (!idx.Equals(id))
                    continue;

                _finishes.RemoveAt(i);
                var list = entry.list;
                if (list.Count == 0 || !list[0] || list[0].isSpawned)
                    TryFinish(id, sender);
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
            if (!identity)
                return;

            // A nested despawn must still finish the surviving identities.
            foreach (var id in _async)
            {
                var entry = _pending[id];
                if (entry.mode != Mode.AsyncRoot || entry.list.Count == 0 || entry.list[0] != identity)
                    continue;

                _pending.Remove(id);
                _async.Remove(id);
                entry.list.Dispose();
                RemoveBufferedFinishes(id);
                return;
            }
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
            foreach (var id in _async)
            {
                var entry = _pending[id];
                _pending[id] = (entry.ticket, entry.list, Mode.Normal);
            }
            _async.Clear();
            _cancelled.Clear();
        }
    }
}
