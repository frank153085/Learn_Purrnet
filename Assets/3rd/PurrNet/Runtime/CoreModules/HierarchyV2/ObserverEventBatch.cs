using System;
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

        private readonly ObserverAction _onAdded;
        private readonly ObserverAction _notify;
        private readonly List<Entry> _items = new();
        // Most despawning identities have no pending callbacks. Avoid a scan per observer.
        private readonly Dictionary<NetworkIdentity, int> _counts = new();
        private readonly Dictionary<(NetworkIdentity nid, bool isSpawner), List<PlayerID>> _observerBatches = new();
        private readonly List<(NetworkIdentity nid, bool isSpawner)> _observerBatchOrder = new();
        private readonly List<(NetworkIdentity nid, PlayerID? player)> _cancelled = new();
        private int _dispatchDepth;
        private bool _flushing;

        // Removing an observer must also cancel the undelivered part of each active
        // snapshot. A nested drain starts after earlier cancellations, so a new
        // registration of the same object/player can be notified independently.
        [DontPack]
        internal readonly struct Delivery : IDisposable
        {
            private readonly ObserverEventBatch _owner;
            private readonly int _start;

            public Delivery(ObserverEventBatch owner)
            {
                _owner = owner;
                _start = owner._cancelled.Count;
                ++owner._dispatchDepth;
            }

            public bool Cancelled(NetworkIdentity identity, PlayerID player)
            {
                if (_owner == null) return false;
                if (!identity || !identity.isSpawned) return true;
                for (int i = _start; i < _owner._cancelled.Count; ++i)
                {
                    var removed = _owner._cancelled[i];
                    if (ReferenceEquals(removed.nid, identity) && (!removed.player.HasValue || removed.player == player))
                        return true;
                }
                return false;
            }

            public void Dispose()
            {
                if (--_owner._dispatchDepth == 0)
                    _owner._cancelled.Clear();
            }
        }

        public ObserverEventBatch(ObserverAction notify, ObserverAction onAdded = null)
        {
            _notify = notify;
            _onAdded = onAdded;
        }

        public bool Add(PlayerID player, NetworkIdentity nid, bool isSpawner, bool immediate = false)
        {
            // Removal during either callback invalidates this admission, even if the same
            // identity and player are admitted again before the callback returns.
            using var admission = new Delivery(this);
            _onAdded?.Invoke(player, nid);
            if (admission.Cancelled(nid, player)) return false;
            nid.TriggerOnPreObserverAdded(player, isSpawner);
            if (admission.Cancelled(nid, player)) return false;

            var entry = new Entry { player = player, nid = nid, isSpawner = isSpawner };
            if (immediate)
            {
                // Manual spawns send synchronously. Keep the original admission
                // alive through the late callback before reporting a successful send.
                Deliver(entry, admission);
                return !admission.Cancelled(nid, player);
            }

            _items.Add(entry);
            _counts[nid] = _counts.TryGetValue(nid, out var n) ? n + 1 : 1;
            return true;
        }

        public void Remove(PlayerID player, NetworkIdentity nid)
        {
            if (_dispatchDepth > 0) _cancelled.Add((nid, player));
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
            if (_dispatchDepth > 0) _cancelled.Add((nid, null));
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
            if (_items.Count == 0) return;
            using var selected = DisposableList<Entry>.Create();
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (!ListContainsNid(list, _items[i].nid)) continue;
                selected.Add(_items[i]);
                RemoveAt(i);
            }
            using var delivery = new Delivery(this);
            for (int i = selected.Count - 1; i >= 0; --i)
                Deliver(selected[i], delivery);
        }

        private void Deliver(Entry entry, Delivery delivery)
        {
            if (delivery.Cancelled(entry.nid, entry.player)) return;
            entry.nid.TriggerOnObserverAdded(entry.player, entry.isSpawner, delivery);
            Notify(entry.player, entry.nid, delivery);
        }

        private void Notify(PlayerID player, NetworkIdentity nid, Delivery delivery)
        {
            if (delivery.Cancelled(nid, player)) return;
            try { _notify.Invoke(player, nid); }
            catch (Exception exception) { UnityEngine.Debug.LogException(exception); }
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
            if (count == 0 || _flushing)
                return;

            _flushing = true;
            using var delivery = new Delivery(this);
            try
            {
                FlushSnapshot(count, delivery);
            }
            finally
            {
                foreach (var key in _observerBatchOrder)
                    ListPool<PlayerID>.Destroy(_observerBatches[key]);
                _observerBatches.Clear();
                _observerBatchOrder.Clear();
                _flushing = false;
            }
        }

        private void FlushSnapshot(int count, Delivery delivery)
        {
            if (count == 1)
            {
                var single = _items[0];
                ClearPending();
                Deliver(single, delivery);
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
                if (_cancelled.Count > 0)
                {
                    for (var i = players.Count - 1; i >= 0; --i)
                        if (delivery.Cancelled(key.nid, players[i]))
                            players.RemoveAt(i);
                }

                if (!key.nid || !key.nid.isSpawned || players.Count == 0) continue;
                key.nid.TriggerOnObserversAdded(players, key.isSpawner, delivery);
                for (var i = 0; i < players.Count; i++)
                    Notify(players[i], key.nid, delivery);
            }
        }
    }
}
