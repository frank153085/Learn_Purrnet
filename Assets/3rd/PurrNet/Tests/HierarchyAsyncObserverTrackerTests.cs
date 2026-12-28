using System;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class HierarchyAsyncObserverTrackerTests
    {
        private static readonly PlayerID Player = new(1, false);
        private static readonly PlayerID Other = new(2, false);
        private static readonly SpawnID Id = new(3, Player, default);

        private sealed class RecordedFinishes : List<SpawnID>, ISpawnFinishQueue
        {
            public void EnqueueFinish(SpawnID id) => Add(id);
            public void RevokeFinish(SpawnID id) => Remove(id);
        }

        private readonly RecordedFinishes _finishes = new();
        private readonly List<string> _events = new();
        private AsyncObserverTracker _tracker;
        private List<NetworkIdentity> _transaction;
        private NetworkIdentity _root, _child;
        private Action _duringPromotion;

        [SetUp]
        public void SetUp()
        {
            _finishes.Clear();
            _events.Clear();
            _duringPromotion = null;
            var go = new GameObject("Root");
            go.SetActive(false);
            var child = new GameObject("Child");
            child.transform.SetParent(go.transform);
            _root = go.AddComponent<NetworkIdentity>();
            _child = child.AddComponent<NetworkIdentity>();
            _child.parent = _root;
            _root.RecalculateDirectChildren();
            _child.RecalculateDirectChildren();
            _root.SetID(new NetworkID(7));
            _child.SetID(new NetworkID(8));
            _root.SetIsSpawned(true, true);
            _child.SetIsSpawned(true, true);
            _transaction = new List<NetworkIdentity> { _root, _child };

            _tracker = new AsyncObserverTracker(_finishes, (player, identity) =>
            {
                Assert.IsTrue(identity.IsObserver(player));
                _events.Add(identity.name);
                _duringPromotion?.Invoke();
            }, (player, identities) =>
            {
                CollectionAssert.AreEqual(_transaction, identities);
                _events.Add("State");
            }, (player, root) => _events.Add("Despawn " + root.name),
                (player, transform) => _events.Add("Retry " + transform.name),
                id => id == _root.id.Value ? _root : null);
        }

        [TearDown]
        public void TearDown()
        {
            _tracker.Clear();
            _root.SetIsSpawned(false, true);
            _child.SetIsSpawned(false, true);
            Object.DestroyImmediate(_root.gameObject);
        }

        private SpawnID Stage(PlayerID player)
        {
            var id = Id.WithTarget(player);
            Assert.IsTrue(_root.TryAddObserver(player));
            Assert.IsTrue(_child.TryAddObserver(player));
            Assert.IsTrue(_tracker.MoveToPending(id, player, _transaction));
            Assert.IsFalse(_root.IsObserver(player));
            Assert.IsTrue(_root.IsObserverOrPending(player));
            return id;
        }

        [Test]
        public void OnlySentTransactionAcceptsReadyFromItsPlayerAndQueuesOneFinish()
        {
            Assert.IsFalse(_tracker.MoveToPending(Id, Player, _transaction));
            Stage(Player);
            _tracker.ReceiveReady(Player, Id, true);
            _tracker.MarkSent(Id);
            _tracker.ReceiveReady(Other, Id, true);
            _tracker.ReceiveReady(Player, Id.WithTarget(Other), true);
            Assert.IsEmpty(_events);
            Assert.IsTrue(_tracker.IsPending(Id));

            _tracker.ReceiveReady(Player, Id, true);
            _tracker.ReceiveReady(Player, Id, true);
            CollectionAssert.AreEqual(new[] { "Root", "Child", "State" }, _events);
            CollectionAssert.AreEqual(new[] { Id }, _finishes);
            Assert.IsTrue(_tracker.HasActive);
            Assert.IsFalse(_tracker.IsPending(Id));
            _tracker.BeginFinish(Id);
            _tracker.EndFinishBatch();
            Assert.IsFalse(_tracker.HasActive);
            Assert.IsTrue(_root.IsObserver(Player));
            Assert.IsFalse(_child.pendingObserverStorageAllocated);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CancellingChildRemovesEntireTransactionOnlyForItsPlayer(bool ready)
        {
            Stage(Player);
            var other = Stage(Other);
            _tracker.MarkSent(Id);
            if (ready)
                _tracker.ReceiveReady(Player, Id, true);

            var pending = new HashSet<NetworkIdentity>();
            var confirmed = new List<NetworkIdentity>();
            var roots = new List<NetworkIdentity>();
            _tracker.CancelIntersecting(Player, new List<NetworkIdentity> { _child }, pending, roots, confirmed);

            Assert.IsTrue(_tracker.IsPending(other));
            Assert.IsFalse(_root.IsObserverOrPending(Player));
            Assert.IsFalse(_child.IsObserverOrPending(Player));
            Assert.IsTrue(_child.IsObserverOrPending(Other));
            Assert.IsEmpty(_finishes);
            CollectionAssert.AreEqual(new[] { _root }, roots);
            if (ready)
            {
                Assert.IsEmpty(pending);
                CollectionAssert.AreEqual(_transaction, confirmed);
            }
            else
            {
                Assert.IsEmpty(confirmed);
                CollectionAssert.AreEquivalent(_transaction, pending);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CancellationDuringPromotionSuppressesFinishAndRestoresDepthEvenOnException(bool fail)
        {
            Stage(Player);
            _tracker.MarkSent(Id);
            _duringPromotion = () =>
            {
                _tracker.CancelIntersecting(Player, _transaction);
                Assert.IsTrue(_tracker.HasActive);
                if (fail)
                    throw new InvalidOperationException("Observer callback");
            };

            if (fail)
                Assert.Throws<InvalidOperationException>(() => _tracker.ReceiveReady(Player, Id, true));
            else
                _tracker.ReceiveReady(Player, Id, true);

            Assert.IsFalse(_tracker.HasActive);
            Assert.IsEmpty(_finishes);
            CollectionAssert.AreEqual(fail ? new[] { "Root" } : new[] { "Root", "State" }, _events);
        }

        [Test]
        public void LateReadyCannotPromoteTheSameIdentitiesInANewTransaction()
        {
            Stage(Player);
            _tracker.MarkSent(Id);
            _tracker.CancelIntersecting(Player, _transaction);
            var replacement = new SpawnID(4, Player, default);
            Assert.IsTrue(_root.TryAddObserver(Player));
            Assert.IsTrue(_child.TryAddObserver(Player));
            Assert.IsTrue(_tracker.MoveToPending(replacement, Player, _transaction));
            _tracker.MarkSent(replacement);

            _tracker.ReceiveReady(Player, Id, true);
            _tracker.ReceiveReady(Player, Id, false);
            Assert.IsTrue(_tracker.IsPending(replacement));
            Assert.IsFalse(_root.IsObserver(Player));
            Assert.IsEmpty(_events);
            Assert.IsEmpty(_finishes);

            _tracker.ReceiveReady(Player, replacement, true);
            _tracker.ReceiveReady(Player, replacement, true);
            CollectionAssert.AreEqual(new[] { "Root", "Child", "State" }, _events);
            CollectionAssert.AreEqual(new[] { replacement }, _finishes);
        }

        [Test]
        public void ExplicitFailureSuppressesRetryUntilVisibilityLossOfADescendant()
        {
            Stage(Player);
            _tracker.MarkSent(Id);
            _tracker.ReceiveReady(Player, Id, false);
            _tracker.ReceiveReady(Player, Id, true);
            Assert.IsFalse(_root.TryAddObserver(Player));
            CollectionAssert.AreEqual(new[] { "Despawn Root" }, _events);

            var roots = new List<NetworkIdentity>();
            var unconfirmed = new HashSet<NetworkIdentity>();
            _tracker.ConsumeFailedRoots(Other, _transaction, roots);
            Assert.IsEmpty(roots);
            _tracker.ConsumeFailedRoots(Player, new List<NetworkIdentity> { _child }, roots, unconfirmed);
            CollectionAssert.AreEqual(new[] { _root }, roots);
            CollectionAssert.AreEquivalent(_transaction, unconfirmed);
            Assert.IsFalse(_tracker.HasActive);
            Assert.IsTrue(_root.TryAddObserver(Player));
        }

        [Test]
        public void TimeoutOnlyRetriesSentTransactionsAndIgnoresLateReady()
        {
            float original = HierarchyV2.asyncSpawnReadyTimeoutSeconds;
            try
            {
                HierarchyV2.asyncSpawnReadyTimeoutSeconds = 0;
                Stage(Player);
                _tracker.ExpireTimedOut();
                Assert.IsTrue(_tracker.IsPending(Id));
                _tracker.MarkSent(Id);
                _tracker.ExpireTimedOut();
                _tracker.ReceiveReady(Player, Id, true);
                CollectionAssert.AreEqual(new[] { "Despawn Root", "Retry Root" }, _events);
                Assert.IsFalse(_root.IsObserverOrPending(Player));
                Assert.IsFalse(_tracker.HasActive);
                Assert.IsEmpty(_finishes);
            }
            finally
            {
                HierarchyV2.asyncSpawnReadyTimeoutSeconds = original;
            }
        }

        [Test]
        public void CollateralRetriesWaitOnePassAndSkipDespawnedRoots()
        {
            _tracker.ScheduleRetry(Player, _root);
            _tracker.ScheduleRetry(Player, _child);
            _tracker.RetryCollateralCancelledSpawns();
            Assert.IsEmpty(_events);
            _child.SetIsSpawned(false, true);
            _tracker.RetryCollateralCancelledSpawns();
            _tracker.RetryCollateralCancelledSpawns();
            CollectionAssert.AreEqual(new[] { "Retry Root" }, _events);
        }

        [Test]
        public void ClearReleasesReadyPendingAndFailedObserversWhilePreservingUnrelatedFinishes()
        {
            var unrelated = new SpawnID(99, Player, default);
            _finishes.EnqueueFinish(unrelated);
            Stage(Player);
            _tracker.MarkSent(Id);
            _tracker.ReceiveReady(Player, Id, true);
            var failed = Stage(Other);
            _tracker.MarkSent(failed);
            _tracker.ReceiveReady(Other, failed, false);
            Stage(new PlayerID(3, false));
            _tracker.ScheduleRetry(Player, _root);
            _tracker.RetryCollateralCancelledSpawns();
            _events.Clear();

            _tracker.Clear();
            _tracker.RetryCollateralCancelledSpawns();
            Assert.IsFalse(_tracker.HasActive);
            Assert.IsEmpty(_events);
            CollectionAssert.AreEqual(new[] { unrelated }, _finishes);
            foreach (var identity in _transaction)
            {
                Assert.IsEmpty(identity.observers);
                Assert.IsFalse(identity.pendingObserverStorageAllocated);
            }
        }
    }
}
