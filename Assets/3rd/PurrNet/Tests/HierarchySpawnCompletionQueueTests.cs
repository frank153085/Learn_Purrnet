using System;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Pooling;
using PurrNet.Transports;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class HierarchySpawnCompletionQueueTests
    {
        private static readonly SceneID Scene = new(3);
        private static readonly PlayerID A = new(1, false);
        private static readonly PlayerID B = new(2, false);

        private sealed class Recorder : IPlayerBroadcaster
        {
            public readonly List<(string target, SpawnID[] ids)> packets = new();
            public DisposableList<SpawnID> lastBatch;
            public Action onSend;

            private void Record<T>(string target, T data)
            {
                if (data is FinishSpawnPacket single)
                {
                    Assert.AreEqual(Scene, single.sceneId);
                    packets.Add((target, new[] { single.packetIdx }));
                }
                else
                {
                    var batch = (FinishSpawnPacketBatch)(object)data;
                    Assert.AreEqual(Scene, batch.sceneId);
                    lastBatch = batch.packetIds;
                    packets.Add((target, lastBatch.list.ToArray()));
                }
                onSend?.Invoke();
            }

            public void SendToServer<T>(T data, Channel method, MTUExceededBehaviour? mtuOverride) =>
                Record("server", data);

            public void Send<T>(PlayerID player, T data, Channel method, MTUExceededBehaviour? mtuOverride) =>
                Record(player.id.value.ToString(), data);

            public void Send<T>(IReadOnlyList<PlayerID> players, T data, Channel method, MTUExceededBehaviour? mtuOverride)
            {
                var ids = new List<ulong>();
                foreach (var player in players)
                    ids.Add(player.id.value);
                Record(string.Join(",", ids), data);
            }

            public void SendToAll<T>(T data, Channel method, MTUExceededBehaviour? mtuOverride) =>
                throw new NotSupportedException();

            public void Subscribe<T>(PlayerBroadcastDelegate<T> callback) where T : new() =>
                throw new NotSupportedException();

            public void Unsubscribe<T>(PlayerBroadcastDelegate<T> callback) where T : new() =>
                throw new NotSupportedException();
        }

        private Recorder _recorder;
        private SpawnCompletionQueue _queue;
        private AsyncObserverTracker _observers;
        private GameObject _go;
        private NetworkIdentity _first, _second;
        private readonly List<(NetworkIdentity identity, bool host)> _completed = new();
        private Action _onComplete;

        [SetUp]
        public void SetUp()
        {
            _recorder = new Recorder();
            _completed.Clear();
            _onComplete = null;
            var finishes = new List<SpawnID>();
            _observers = new AsyncObserverTracker(finishes, (_, _) => { }, (_, _) => { }, null, null, null);
            _queue = new SpawnCompletionQueue(Scene, _recorder, _observers, finishes, (identity, host) =>
            {
                _completed.Add((identity, host));
                _onComplete?.Invoke();
            });

            _go = new GameObject("Spawn completion tests");
            _go.SetActive(false);
            _first = _go.AddComponent<NetworkIdentity>();
            _second = _go.AddComponent<NetworkIdentity>();
            _first.SetIsSpawned(true, true);
            _second.SetIsSpawned(true, true);
        }

        [TearDown]
        public void TearDown()
        {
            _observers.Clear();
            _first.SetIsSpawned(false, true);
            _second.SetIsSpawned(false, true);
            Object.DestroyImmediate(_go);
        }

        private static SpawnID Id(ulong index, PlayerID target = default, PlayerID scope = default) =>
            new(index, target, scope);

        private void AssertPacket(int index, string target, params SpawnID[] ids)
        {
            Assert.AreEqual(target, _recorder.packets[index].target);
            CollectionAssert.AreEqual(ids, _recorder.packets[index].ids);
        }

        [Test]
        public void ClientPreservesIdsAndReleasesFailedBatchBeforeRetry()
        {
            _queue.EnqueueFinish(Id(1, A, B));
            _queue.FlushFinishes(false);
            AssertPacket(0, "server", Id(1, A, B));

            _queue.EnqueueFinish(Id(2, A));
            _queue.EnqueueFinish(Id(3, B));
            _recorder.onSend = () => throw new InvalidOperationException("Send failure");
            Assert.Throws<InvalidOperationException>(() => _queue.FlushFinishes(false));
            Assert.IsTrue(_recorder.lastBatch.isDisposed);
            _recorder.onSend = null;
            _queue.FlushFinishes(false);
            _queue.FlushFinishes(false);
            Assert.AreEqual(3, _recorder.packets.Count);
            AssertPacket(1, "server", Id(2, A), Id(3, B));
            AssertPacket(2, "server", Id(2, A), Id(3, B));
            Assert.IsTrue(_recorder.lastBatch.isDisposed);
        }

        [Test]
        public void ServerCombinesOnlyAdjacentKeysWithIdenticalOrderedRecipients()
        {
            foreach (var id in new[]
                     {
                         Id(1, A), Id(2, A), Id(1, B), Id(2, B), Id(3, B), Id(4, A), Id(3, A), Id(4, B),
                         Id(4, A, B), Id(5, A, B)
                     })
                _queue.EnqueueFinish(id);
            _queue.FlushFinishes(true);
            _queue.FlushFinishes(true);

            Assert.AreEqual(4, _recorder.packets.Count);
            AssertPacket(0, "1,2", Id(1), Id(2));
            AssertPacket(1, "2,1", Id(3));
            AssertPacket(2, "1,2", Id(4));
            AssertPacket(3, "1", Id(4, default, B), Id(5, default, B));
            Assert.IsTrue(_recorder.lastBatch.isDisposed);
        }

        [Test]
        public void SingleServerKeyPreservesDuplicateTargetsAndFirstSeenOrder()
        {
            _queue.EnqueueFinish(Id(1, B));
            _queue.EnqueueFinish(Id(1, B));
            _queue.EnqueueFinish(Id(1, A));
            _queue.FlushFinishes(true);
            Assert.AreEqual(1, _recorder.packets.Count);
            AssertPacket(0, "2,2,1", Id(1));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AsyncFinishCanBeRevokedUntilGroupingAndIsRetiredBeforeSend(bool revoke)
        {
            var identities = new List<NetworkIdentity> { _first };
            var id = Id(1, A);
            Assert.IsTrue(_first.TryAddObserver(A));
            Assert.IsTrue(_observers.MoveToPending(id, A, identities));
            _observers.MarkSent(id);
            _observers.ReceiveReady(A, id, true);
            Assert.IsTrue(_observers.HasActive);

            if (revoke)
                _observers.CancelIntersecting(A, identities);
            _recorder.onSend = () => Assert.IsFalse(_observers.HasActive);
            _queue.FlushFinishes(true);
            Assert.IsFalse(_observers.HasActive);
            Assert.AreEqual(revoke ? 0 : 1, _recorder.packets.Count);
            if (!revoke)
                AssertPacket(0, "1", Id(1));
        }

        [Test]
        public void LocalCallbacksCanQueueMoreWorkForTheNextFlush()
        {
            _queue.EnqueueLocal(_first);
            _queue.EnqueueLocal(_first);
            _onComplete = () =>
            {
                Assert.IsFalse(_queue.IsPending(_first));
                _queue.EnqueueLocal(_second);
            };
            _queue.NotifySent();
            _queue.FlushLocal(true);
            Assert.IsTrue(_queue.IsPending(_second));
            CollectionAssert.AreEqual(new[] { (_first, true) }, _completed);

            _onComplete = null;
            _queue.FlushLocal(false);
            _queue.FlushLocal(false);
            CollectionAssert.AreEqual(new[] { (_first, true), (_second, false) }, _completed);
        }

        [Test]
        public void EarlyDespawnCompletesOnceAndSkipsUnspawnedIdentities()
        {
            _queue.EnqueueLocal(_first);
            _queue.EnqueueLocal(_second);
            _second.SetIsSpawned(false, true);
            _queue.CompleteBeforeDespawn(_first, true);
            _queue.CompleteBeforeDespawn(_first, false);
            _queue.CompleteBeforeDespawn(_second, true);
            Assert.IsFalse(_queue.IsPending(_second));
            _queue.FlushLocal(false);
            CollectionAssert.AreEqual(new[] { (_first, true) }, _completed);
        }

        [Test]
        public void RollbackAfterCallbackExceptionRemovesBothBuffers()
        {
            _queue.EnqueueLocal(_first);
            _onComplete = () =>
            {
                _queue.EnqueueLocal(_first);
                throw new InvalidOperationException("Spawn callback");
            };
            Assert.Throws<InvalidOperationException>(() => _queue.FlushLocal(false));
            _queue.CancelLocal(_first);
            _onComplete = null;
            _queue.FlushLocal(false);
            _queue.FlushLocal(false);
            Assert.AreEqual(1, _completed.Count);
        }
    }
}
