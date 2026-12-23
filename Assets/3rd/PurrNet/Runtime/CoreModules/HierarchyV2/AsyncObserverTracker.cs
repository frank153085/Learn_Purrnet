using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Pooling;
using UnityEngine;

namespace PurrNet.Modules
{
    // Server-side Ready handshake. Ownership of each transaction moves from pending
    // to ready before callbacks run, then ends when FinishSpawn succeeds or is cancelled.
    [DontPack]
    internal sealed class AsyncObserverTracker
    {
        private readonly List<SpawnID> _toCompleteNextFrame;
        private readonly ObserverAction _observerAdded;
        private readonly Action<PlayerID, List<NetworkIdentity>> _sendObserverState;
        private readonly ObserverAction _despawn;
        private readonly Action<PlayerID, Transform> _evaluateVisibility;
        private readonly Func<NetworkID, NetworkIdentity> _resolve;

        private readonly Dictionary<SpawnID, Transaction> _pending = new();
        private readonly Dictionary<SpawnID, Transaction> _ready = new();
        private Dictionary<SpawnID, Transaction> _sending;
        private bool _discardSending;
        private readonly HashSet<(PlayerID player, NetworkID root)> _failedRoots = new();
        private NetworkID _rootFilter;
        private Predicate<(PlayerID player, NetworkID root)> _rootPredicate;
        private int _promotionDepth;
        private readonly List<(PlayerID player, NetworkIdentity root)> _retries = new();
        private readonly List<(PlayerID player, NetworkIdentity root)> _armedRetries = new();

        public bool HasActive =>
            _promotionDepth > 0 ||
            _pending.Count > 0 ||
            _ready.Count > 0 ||
            _failedRoots.Count > 0;

        private sealed class Transaction
        {
            public readonly PlayerID player;
            public readonly List<NetworkIdentity> identities;
            public readonly float createdAt;
            public bool sent;

            public Transaction(PlayerID player, List<NetworkIdentity> identities)
            {
                this.player = player;
                this.identities = identities;
                createdAt = Time.realtimeSinceStartup;
            }
        }

        public AsyncObserverTracker(List<SpawnID> toCompleteNextFrame, ObserverAction observerAdded,
            Action<PlayerID, List<NetworkIdentity>> sendObserverState, ObserverAction despawn,
            Action<PlayerID, Transform> evaluateVisibility, Func<NetworkID, NetworkIdentity> resolve)
        {
            _toCompleteNextFrame = toCompleteNextFrame;
            _observerAdded = observerAdded;
            _sendObserverState = sendObserverState;
            _despawn = despawn;
            _evaluateVisibility = evaluateVisibility;
            _resolve = resolve;
        }

        public bool IsPending(SpawnID id) => _pending.ContainsKey(id);

        public void MarkSent(SpawnID id)
        {
            if (_pending.TryGetValue(id, out var pending))
                pending.sent = true;
        }

        // Grouped finishes are no longer cancellable during synchronous Send callbacks.
        // Retain the transaction until Send returns so a failed group can be cancelled again.
        public void BeginFinish(in SpawnID id)
        {
            if (_ready.Count > 0 && _ready.Remove(id, out var ready))
                (_sending ??= new())[id] = ready;
        }

        public bool TryRestoreFinish(in SpawnID id)
        {
            if (_sending == null || !_sending.TryGetValue(id, out var ready))
                return true; // Ordinary synchronous finish.

            // Clear can run inside Send during shutdown or migration. The old identities
            // may have been reused already. Discard every occurrence of this old ID.
            if (_discardSending)
                return false;

            _ready.TryAdd(id, ready);
            return true;
        }

        public void EndFinishBatch()
        {
            _sending?.Clear();
            _discardSending = false;
        }

        public bool MoveToPending(SpawnID spawnId, PlayerID player, List<NetworkIdentity> identities)
        {
            var pendingIdentities = new List<NetworkIdentity>(identities.Count);
            for (var i = 0; i < identities.Count; i++)
            {
                var identity = identities[i];
                if (identity && identity.TryMoveObserverToPending(player))
                    pendingIdentities.Add(identity);
            }

            if (pendingIdentities.Count == 0)
                return false;

            _pending[spawnId] = new Transaction(player, pendingIdentities);
            return true;
        }

        public void ReceiveReady(PlayerID player, SpawnID id, bool success)
        {
            if (!_pending.TryGetValue(id, out var pending) ||
                pending.player != player || !pending.sent)
                return;

            _pending.Remove(id);

            if (!success)
            {
                var root = MarkFailed(pending);
                // Clear the receiver's failure tombstone and any dependent staged spawns. The
                // identities remain pending until visibility turns false, suppressing retries.
                if (root)
                    _despawn(player, root);
                return;
            }

            // Make the ready transaction visible before invoking user callbacks. A callback may
            // remove visibility or despawn the root; that cancellation must suppress FinishSpawn.
            _ready[id] = pending;

            _promotionDepth++;
            try
            {
                for (var i = 0; i < pending.identities.Count; i++)
                {
                    var identity = pending.identities[i];
                    if (!identity || !identity.isSpawned || !identity.TryPromotePendingObserver(player))
                        continue;

                    _observerAdded(player, identity);
                }

                _sendObserverState(player, pending.identities);

                // Finish must be sent only after observer-state packets produced above have flushed,
                // and only if no callback cancelled the transaction while it was being promoted.
                if (_ready.ContainsKey(id))
                    _toCompleteNextFrame.Add(id);
            }
            finally
            {
                _promotionDepth--;
            }
        }

        private NetworkIdentity MarkFailed(Transaction pending)
        {
            var root = pending.identities.Count > 0 ? pending.identities[0] : null;

            if (root && root.id.HasValue)
                _failedRoots.Add((pending.player, root.id.Value));
            return root;
        }

        public void CancelIntersecting(PlayerID player, List<NetworkIdentity> identities,
            HashSet<NetworkIdentity> unconfirmed = null, List<NetworkIdentity> cancelledRoots = null,
            List<NetworkIdentity> confirmedRemoved = null)
        {
            if (_pending.Count == 0 && _ready.Count == 0)
                return;

            var pendingIds = ListPool<SpawnID>.Instantiate();
            var readyIds = ListPool<SpawnID>.Instantiate();

            foreach (var pair in _pending)
            {
                var pending = pair.Value;
                if (pending.player == player && Intersects(pending.identities, identities))
                    pendingIds.Add(pair.Key);
            }

            foreach (var pair in _ready)
            {
                var ready = pair.Value;
                if (ready.player == player && Intersects(ready.identities, identities))
                    readyIds.Add(pair.Key);
            }

            for (var keyIndex = 0; keyIndex < pendingIds.Count; keyIndex++)
            {
                if (!_pending.Remove(pendingIds[keyIndex], out var pending))
                    continue;

                AddRoot(pending, cancelledRoots);

                for (var i = 0; i < pending.identities.Count; i++)
                {
                    var identity = pending.identities[i];
                    if (identity)
                    {
                        unconfirmed?.Add(identity);
                        identity.TryRemovePendingObserver(player);
                    }
                }
            }

            for (var keyIndex = 0; keyIndex < readyIds.Count; keyIndex++)
            {
                var key = readyIds[keyIndex];
                if (!_ready.Remove(key, out var ready))
                    continue;
                _toCompleteNextFrame.Remove(key);
                AddRoot(ready, cancelledRoots);

                for (var i = 0; i < ready.identities.Count; i++)
                {
                    var identity = ready.identities[i];
                    if (identity && identity.TryRemoveObserver(player))
                        confirmedRemoved?.Add(identity);
                }
            }

            ListPool<SpawnID>.Destroy(pendingIds);
            ListPool<SpawnID>.Destroy(readyIds);
        }

        private static void AddRoot(Transaction pending, List<NetworkIdentity> roots)
        {
            if (roots == null || pending.identities.Count == 0)
                return;

            var root = pending.identities[0];
            if (root && !roots.Contains(root))
                roots.Add(root);
        }

        public void ConsumeFailedRoots(PlayerID player, List<NetworkIdentity> candidates,
            List<NetworkIdentity> failedRoots, HashSet<NetworkIdentity> unconfirmed = null)
        {
            if (_failedRoots.Count == 0)
                return;

            for (var i = 0; i < candidates.Count; i++)
            {
                var current = candidates[i];
                while (current)
                {
                    if (current.id.HasValue &&
                        _failedRoots.Remove((player, current.id.Value)) &&
                        !failedRoots.Contains(current))
                        failedRoots.Add(current);
                    current = current.parent;
                }
            }

            var transaction = ListPool<NetworkIdentity>.Instantiate();
            for (var i = 0; i < failedRoots.Count; i++)
            {
                var root = failedRoots[i];
                if (!root)
                    continue;
                transaction.Clear();
                HierarchyV2.GetComponentsInChildren(root.gameObject, transaction);
                for (var j = 0; j < transaction.Count; j++)
                {
                    var member = transaction[j];
                    if (!member)
                        continue;
                    member.TryRemovePendingObserver(player);
                    unconfirmed?.Add(member);
                }
            }
            ListPool<NetworkIdentity>.Destroy(transaction);
        }

        private static bool Intersects(List<NetworkIdentity> transaction,
            List<NetworkIdentity> identities)
        {
            for (var i = 0; i < identities.Count; i++)
            {
                if (transaction.Contains(identities[i]))
                    return true;
            }
            return false;
        }

        public void RemoveFailedRoot(NetworkID root)
        {
            if (_failedRoots.Count == 0)
                return;

            _rootFilter = root;
            _rootPredicate ??= MatchesRootFilter;
            _failedRoots.RemoveWhere(_rootPredicate);
        }

        private bool MatchesRootFilter((PlayerID player, NetworkID root) pair)
        {
            return pair.root == _rootFilter;
        }

        public void ExpireTimedOut()
        {
            if (_pending.Count == 0)
                return;

            float now = Time.realtimeSinceStartup;
            var expired = ListPool<SpawnID>.Instantiate();
            foreach (var pair in _pending)
            {
                var pending = pair.Value;
                if (!pending.sent || now - pending.createdAt < HierarchyV2.asyncSpawnReadyTimeoutSeconds)
                    continue;

                expired.Add(pair.Key);
            }

            for (var i = 0; i < expired.Count; i++)
            {
                if (!_pending.Remove(expired[i], out var pending))
                    continue;

                var root = pending.identities.Count > 0 ? pending.identities[0] : null;

                for (var j = 0; j < pending.identities.Count; j++)
                {
                    var identity = pending.identities[j];
                    if (identity)
                        identity.TryRemovePendingObserver(pending.player);
                }

                PurrLogger.LogWarning(
                    $"InstantiateAsync spawn {expired[i]} did not become ready on player {pending.player} within " +
                    $"{HierarchyV2.asyncSpawnReadyTimeoutSeconds:0} seconds. The remote operation was cancelled and the spawn " +
                    "is resent synchronously.", root, filePath: HierarchyV2.SpawnLogSource);

                if (!root)
                    continue;

                _despawn(pending.player, root);

                // A timeout is transient (slow remote instantiate, congested link), unlike an
                // explicit receiver failure it must not tombstone the player, or the identity
                // stays invisible to them for its entire lifetime. The pending state was cleared
                // above, so re-evaluating resends the spawn synchronously: no ready handshake,
                // no second timeout, and a late Ready for the old transaction is ignored.
                if (root.isSpawned)
                    _evaluateVisibility(pending.player, root.transform);
            }

            ListPool<SpawnID>.Destroy(expired);
        }

        // A cancelled sibling becomes eligible for visibility evaluation on the
        // next pass, after its despawn has had a chance to flush.
        public void ScheduleRetry(PlayerID player, NetworkIdentity root) => _retries.Add((player, root));

        public void RetryCollateralCancelledSpawns()
        {
            for (var i = 0; i < _armedRetries.Count; i++)
            {
                var (player, root) = _armedRetries[i];
                if (!root || !root.isSpawned)
                    continue;

                _evaluateVisibility(player, root.transform);
            }
            _armedRetries.Clear();

            if (_retries.Count > 0)
            {
                _armedRetries.AddRange(_retries);
                _retries.Clear();
            }
        }

        public void Clear()
        {
            foreach (var pending in _pending.Values)
            {
                for (var i = 0; i < pending.identities.Count; i++)
                {
                    var identity = pending.identities[i];
                    if (identity)
                        identity.TryRemovePendingObserver(pending.player);
                }
            }
            _pending.Clear();

            foreach (var pair in _ready)
            {
                var ready = pair.Value;
                _toCompleteNextFrame.Remove(pair.Key);
                for (var i = 0; i < ready.identities.Count; i++)
                {
                    var identity = ready.identities[i];
                    if (identity)
                        identity.TryRemoveObserver(ready.player);
                }
            }
            _ready.Clear();
            _discardSending = _sending is { Count: > 0 };

            foreach (var failed in _failedRoots)
            {
                var root = _resolve(failed.root);
                if (!root)
                    continue;

                var identities = ListPool<NetworkIdentity>.Instantiate();
                HierarchyV2.GetComponentsInChildren(root.gameObject, identities);
                for (var i = 0; i < identities.Count; i++)
                {
                    var identity = identities[i];
                    if (identity)
                        identity.TryRemovePendingObserver(failed.player);
                }
                ListPool<NetworkIdentity>.Destroy(identities);
            }
            _failedRoots.Clear();
            _retries.Clear();
            _armedRetries.Clear();
        }
    }
}
