using System;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Pooling;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class HierarchyPendingSpawnQueueTests
    {
        private static readonly PlayerID Sender = new(1, false);
        private static readonly PlayerID Scope = new(2, false);
        private static readonly SpawnID Id = new(3, Sender, Scope);

        private readonly List<PlayerID> _finished = new();
        private readonly List<DespawnPacket> _despawned = new();
        private PendingSpawnQueue _queue;
        private ulong _ticket;
        private bool _relayed;
        private GameObject _go;
        private NetworkIdentity _root, _child;

        [SetUp]
        public void SetUp()
        {
            _finished.Clear();
            _despawned.Clear();
            _relayed = false;
            _go = new GameObject("Pending spawn tests");
            _go.SetActive(false);
            _root = _go.AddComponent<NetworkIdentity>();
            _child = _go.AddComponent<NetworkIdentity>();
            _root.SetIsSpawned(true, true);
            _child.SetIsSpawned(true, true);
            _queue = new PendingSpawnQueue((id, spawner, list, relay) =>
            {
                Assert.IsFalse(_queue.Contains(id));
                Assert.AreEqual(2, list.Count);
                _relayed = relay;
                Assert.AreSame(_root, list[0]);
                _finished.Add(spawner);
            }, _despawned.Add);
        }

        [TearDown]
        public void TearDown()
        {
            _queue.ClearLocalEchoes();
            if (_root)
                _root.SetIsSpawned(false, true);
            _child.SetIsSpawned(false, true);
            Object.DestroyImmediate(_go);
        }

        private DisposableList<NetworkIdentity> Stage(SpawnID id, PendingSpawnQueue.Mode mode = PendingSpawnQueue.Mode.Normal)
        {
            var list = DisposableList<NetworkIdentity>.Create();
            list.Add(_root);
            list.Add(_child);
            _ticket = _queue.Stage(id, list, mode);
            Assert.AreNotEqual(0ul, _ticket);
            return list;
        }

        [Test]
        public void FinishMatchesTheEntireIdAndReplaysOnlyTheNewestMatchingSender()
        {
            var other = Id.WithTarget(Scope);
            var newer = new PlayerID(4, false);
            _queue.ReceiveFinish(Id, Sender);
            _queue.ReceiveFinish(other, Scope);
            _queue.ReceiveFinish(Id, newer);

            var first = Stage(Id);
            _queue.ReplayFinish(Id, _ticket);
            Assert.IsTrue(first.isDisposed);
            CollectionAssert.AreEqual(new[] { newer }, _finished);

            Stage(Id);
            _queue.ReplayFinish(Id, _ticket);
            Stage(other);
            _queue.ReplayFinish(other, _ticket);
            Stage(Id);
            _queue.ReceiveFinish(Id, Sender);
            CollectionAssert.AreEqual(new[] { newer, Sender, Scope, Scope }, _finished);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void CallbackExceptionReleasesListAndDoesNotRestoreTransaction(bool buffered)
        {
            _queue = new PendingSpawnQueue((id, _, list, relay) =>
            {
                Assert.IsFalse(_queue.Contains(id));
                Assert.IsFalse(list.isDisposed);
                throw new InvalidOperationException("User callback");
            }, _despawned.Add);

            if (buffered)
                _queue.ReceiveFinish(Id, Sender);
            var identities = Stage(Id);
            if (buffered)
                Assert.Throws<InvalidOperationException>(() => _queue.ReplayFinish(Id, _ticket));
            else
                Assert.Throws<InvalidOperationException>(() => _queue.ReceiveFinish(Id, Sender));
            Assert.IsTrue(identities.isDisposed);
            Assert.IsFalse(_queue.Contains(Id));
        }

        [Test]
        public void OnlyBufferedFinishRestagesALiveUnspawnedRoot()
        {
            _root.SetIsSpawned(false, true);
            _queue.ReceiveFinish(Id, Sender);
            var list = Stage(Id, PendingSpawnQueue.Mode.Relay);
            _queue.ReplayFinish(Id, _ticket);
            Assert.IsTrue(_queue.Contains(Id));
            Assert.IsFalse(list.isDisposed);

            _queue.ReceiveFinish(Id, Sender);
            Assert.IsTrue(list.isDisposed);
            Assert.IsFalse(_queue.Contains(Id));
            Assert.IsFalse(_relayed);
            Assert.IsEmpty(_finished);
        }

        [Test]
        public void BufferedFinishBeforeRegistrationKeepsAsyncRootCancellable()
        {
            _root.SetIsSpawned(false, true);
            _queue.ReceiveFinish(Id, Sender);
            var list = Stage(Id, PendingSpawnQueue.Mode.AsyncRoot);
            _queue.ReplayFinish(Id, _ticket);
            Assert.IsTrue(_queue.Contains(Id));
            Assert.IsFalse(list.isDisposed);

            _queue.CancelAsyncRoot(_root);
            Assert.IsFalse(_queue.Contains(Id));
            Assert.IsTrue(list.isDisposed);
            Assert.IsEmpty(_finished);
        }

        [Test]
        public void DestroyedRootDropsBufferedFinishAndReleasesList()
        {
            _queue.ReceiveFinish(Id, Sender);
            var list = Stage(Id, PendingSpawnQueue.Mode.Relay);
            _root.SetIsSpawned(false, true);
            Object.DestroyImmediate(_root);
            _queue.ReplayFinish(Id, _ticket);
            Assert.IsTrue(list.isDisposed);
            Assert.IsFalse(_queue.Contains(Id));
            Assert.IsFalse(_relayed);
            Assert.IsEmpty(_finished);
        }

        [Test]
        public void OnlyAsyncRootCancellationDropsBothIdentitiesAndAllBufferedFinishes()
        {
            _queue.ReceiveFinish(Id, Sender);
            _queue.ReceiveFinish(Id, Sender);
            var list = Stage(Id, PendingSpawnQueue.Mode.AsyncRoot);
            _queue.CancelAsyncRoot(_child);
            Assert.IsFalse(list.isDisposed);
            Assert.IsTrue(_queue.Contains(Id));
            _queue.CancelAsyncRoot(_root);
            Assert.IsTrue(list.isDisposed);

            Stage(Id);
            _queue.ReplayFinish(Id, _ticket);
            _queue.CancelAsyncRoot(_root);
            Assert.IsTrue(_queue.Contains(Id));
            Assert.IsEmpty(_finished);
            _queue.ReceiveFinish(Id, Sender);
            CollectionAssert.AreEqual(new[] { Scope }, _finished);
        }

        [Test]
        public void DuplicateRollbackKeepsOriginalAsyncRootCancellable()
        {
            var original = Stage(Id, PendingSpawnQueue.Mode.AsyncRoot);
            using var duplicate = DisposableList<NetworkIdentity>.Create();
            var failed = _queue.Stage(Id, duplicate);
            Assert.AreEqual(0ul, failed);
            Assert.IsFalse(_queue.TryRollback(Id, failed));
            _queue.CancelAsyncRoot(_root);
            Assert.IsFalse(_queue.Contains(Id));
            Assert.IsTrue(original.isDisposed);
            Assert.IsFalse(duplicate.isDisposed);
        }

        [Test]
        public void DuplicateRollbackCannotDisposeOriginalAndOwnedRollbackTransfersTheLease()
        {
            var original = Stage(Id, PendingSpawnQueue.Mode.Relay);
            using var duplicate = DisposableList<NetworkIdentity>.Create();
            var failed = _queue.Stage(Id, duplicate);
            Assert.AreEqual(0ul, failed);
            Assert.IsFalse(_queue.TryRollback(Id, failed));
            Assert.IsTrue(_queue.Contains(Id));
            Assert.IsFalse(original.isDisposed);
            Assert.IsTrue(_queue.TryRollback(Id, _ticket));
            Assert.IsFalse(_queue.TryRollback(Id, _ticket));
            Assert.IsFalse(_queue.Contains(Id));
            Assert.IsFalse(original.isDisposed);
            original.Dispose();
            Assert.IsTrue(original.isDisposed);
        }

        [Test]
        public void CompletedTicketCannotConsumeFinishOrRollbackAReusedId()
        {
            Stage(Id);
            ulong old = _ticket;
            _queue.ReceiveFinish(Id, Sender);
            _queue.ReceiveFinish(Id, Sender);
            var replacement = Stage(Id, PendingSpawnQueue.Mode.Relay);
            _queue.ReplayFinish(Id, old);
            Assert.IsFalse(_queue.TryRollback(Id, old));
            Assert.IsFalse(replacement.isDisposed);
            _queue.ReplayFinish(Id, _ticket);
            Assert.IsTrue(replacement.isDisposed);
            Assert.IsTrue(_relayed);
            CollectionAssert.AreEqual(new[] { Scope, Sender }, _finished);
        }

        [Test]
        public void RejectionConsumesOneFinishAndResetClearsOnlyAsyncMarkers()
        {
            var original = Stage(Id);
            _queue.Reject(Id);
            _queue.ReceiveFinish(Id, Sender);
            Assert.IsFalse(original.isDisposed);
            _queue.ReceiveFinish(Id, Sender);
            Assert.IsTrue(original.isDisposed);

            Stage(Id, PendingSpawnQueue.Mode.AsyncRoot);
            _queue.Reject(Id);
            _queue.ClearAsyncMarkers();
            _queue.CancelAsyncRoot(_root);
            Assert.IsTrue(_queue.Contains(Id));
            Assert.IsFalse(_relayed);
            _queue.ReceiveFinish(Id, Sender);
            CollectionAssert.AreEqual(new[] { Scope, Scope }, _finished);
        }

        [Test]
        public void ReplayDetachesMatchesBeforeCallbacksAndConsumesOneEchoPerId()
        {
            var first = new NetworkID(7);
            var second = new NetworkID(8);
            var unmatched = new NetworkID(9);
            using var prototype = new GameObjectPrototype
            {
                framework = DisposableList<GameObjectFrameworkPiece>.Create()
            };
            prototype.framework.Add(new GameObjectFrameworkPiece(default, default, first, 0, true, null));
            prototype.framework.Add(new GameObjectFrameworkPiece(default, default, second, 0, true, null));
            _queue = new PendingSpawnQueue(null, packet =>
            {
                _despawned.Add(packet);
                if (_despawned.Count == 1)
                    _queue.BufferDespawn(new DespawnPacket { parentId = first });
            });

            _queue.TrackLocalEcho(first);
            _queue.TrackLocalEcho(first);
            _queue.BufferDespawn(new DespawnPacket { parentId = first });
            _queue.BufferDespawn(new DespawnPacket { parentId = second });
            _queue.BufferDespawn(new DespawnPacket { parentId = unmatched });
            _queue.BufferDespawn(new DespawnPacket { parentId = first, destroyAsync = true });
            _queue.ReplayDespawns(prototype);

            Assert.AreEqual(2, _despawned.Count);
            Assert.AreEqual(second, _despawned[0].parentId);
            Assert.AreEqual(first, _despawned[1].parentId);
            Assert.IsTrue(_despawned[1].destroyAsync);
            Assert.IsTrue(_queue.RemoveBufferedDespawnsFor(unmatched));
            Assert.IsFalse(_queue.RemoveBufferedDespawnsFor(unmatched));

            _queue.ReplayDespawns(prototype);
            Assert.AreEqual(3, _despawned.Count);
            Assert.AreEqual(first, _despawned[2].parentId);
            Assert.IsFalse(_despawned[2].destroyAsync);
        }
    }
}
