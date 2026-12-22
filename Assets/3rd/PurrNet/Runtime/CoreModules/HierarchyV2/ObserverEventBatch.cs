using System.Collections.Generic;
using PurrNet.Pooling;
using Unity.Profiling;

namespace PurrNet.Modules
{
    // Late observer events are queued until the spawn packets they refer to have been sent.
    internal sealed class ObserverEventBatch
    {
        private static readonly ProfilerMarker _lateObserversMarker = new ProfilerMarker("PurrNet.Hierarchy.LateObservers");

        private struct Entry
        {
            public PlayerID player;
            public NetworkIdentity nid;
            public bool isSpawner;
        }

        private readonly ObserverAction _notify;
        private readonly List<Entry> _items = new();
        // Most despawning identities have no pending callbacks. Avoid a scan per observer.
        private readonly Dictionary<NetworkIdentity, int> _counts = new();
        private readonly Dictionary<(NetworkIdentity nid, bool isSpawner), List<PlayerID>> _observerBatches = new();
        private readonly List<(NetworkIdentity nid, bool isSpawner)> _observerBatchOrder = new();

        public ObserverEventBatch(ObserverAction notify)
        {
            _notify = notify;
        }

        public void Add(PlayerID player, NetworkIdentity nid, bool isSpawner)
        {
            _items.Add(new Entry { player = player, nid = nid, isSpawner = isSpawner });
            if (nid is not null)
                _counts[nid] = _counts.TryGetValue(nid, out var n) ? n + 1 : 1;
        }

        public void Remove(PlayerID player, NetworkIdentity nid)
        {
            if (nid is null || !_counts.ContainsKey(nid))
                return;

            for (var i = 0; i < _items.Count; i++)
            {
                if (_items[i].player == player && _items[i].nid == nid)
                    RemoveAt(i--);
            }
        }

        public void Remove(NetworkIdentity nid)
        {
            if (nid is null || !_counts.ContainsKey(nid))
                return;

            for (var i = _items.Count - 1; i >= 0; i--)
            {
                if (_items[i].nid == nid)
                    RemoveAt(i);
            }
        }

        private void RemoveAt(int index)
        {
            var nid = _items[index].nid;
            _items.RemoveAt(index);
            if (nid is not null && _counts.TryGetValue(nid, out var n))
            {
                if (n <= 1)
                    _counts.Remove(nid);
                else
                    _counts[nid] = n - 1;
            }
        }

        private void ClearPending()
        {
            _items.Clear();
            _counts.Clear();
        }

        // Remote spawns must finish their own callbacks immediately, in queue order.
        public void DrainFor(DisposableList<NetworkIdentity> list)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                var entry = _items[i];
                if (!ListContainsNid(list, entry.nid)) continue;
                if (!entry.nid || !entry.nid.isSpawned) continue;
                entry.nid.TriggerOnObserverAdded(entry.player, entry.isSpawner);
                _notify.Invoke(entry.player, entry.nid);
            }
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (ListContainsNid(list, _items[i].nid))
                    RemoveAt(i);
            }
        }

        private static bool ListContainsNid(DisposableList<NetworkIdentity> list, NetworkIdentity target)
        {
            for (int i = 0; i < list.Count; i++)
                if (list[i] == target) return true;
            return false;
        }

        public void Flush()
        {
            using var _ = _lateObserversMarker.Auto();
            int count = _items.Count;
            if (count == 0)
                return;

            if (count == 1)
            {
                var single = _items[0];
                ClearPending();
                if (single.nid && single.nid.isSpawned)
                {
                    single.nid.TriggerOnObserverAdded(single.player, single.isSpawner);
                    _notify.Invoke(single.player, single.nid);
                }
                return;
            }

            // A spawn queues all of its observers back to back: reuse the previous entry's group
            // instead of a dictionary lookup per (identity, observer).
            NetworkIdentity lastNid = null;
            bool lastSpawner = false;
            List<PlayerID> lastPlayers = null;

            for (var i = 0; i < count; i++)
            {
                var entry = _items[i];
                if (lastPlayers != null && ReferenceEquals(entry.nid, lastNid) && entry.isSpawner == lastSpawner)
                {
                    lastPlayers.Add(entry.player);
                    continue;
                }

                if (!entry.nid || !entry.nid.isSpawned)
                    continue;

                var key = (entry.nid, entry.isSpawner);
                if (!_observerBatches.TryGetValue(key, out var players))
                {
                    players = ListPool<PlayerID>.Instantiate();
                    _observerBatches.Add(key, players);
                    _observerBatchOrder.Add(key);
                }

                players.Add(entry.player);
                lastNid = entry.nid;
                lastSpawner = entry.isSpawner;
                lastPlayers = players;
            }

            ClearPending();

            for (var g = 0; g < _observerBatchOrder.Count; g++)
            {
                var key = _observerBatchOrder[g];
                var players = _observerBatches[key];
                if (key.nid && key.nid.isSpawned)
                {
                    key.nid.TriggerOnObserversAdded(players, key.isSpawner);
                    for (var i = 0; i < players.Count; i++)
                        _notify.Invoke(players[i], key.nid);
                }

                ListPool<PlayerID>.Destroy(players);
            }

            _observerBatches.Clear();
            _observerBatchOrder.Clear();
        }
    }
}
