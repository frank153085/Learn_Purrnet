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

        private sealed class SpawnProbe : NetworkIdentity
        {
            public int notifications;
            public readonly List<bool> spawnedRoles = new();
            public readonly List<bool> despawnedRoles = new();
            public int sharedDespawns;

            protected override void OnSpawnSent() => notifications++;
            protected override void OnSpawned(bool asServer) => spawnedRoles.Add(asServer);
            protected override void OnDespawned(bool asServer) => despawnedRoles.Add(asServer);
            protected override void OnDespawned() => sharedDespawns++;
        }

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
            _queue = new SpawnCompletionQueue(Scene, _recorder, (identity, host) =>
            {
                _completed.Add((identity, host));
                _onComplete?.Invoke();
            });
            _observers = new AsyncObserverTracker(_queue, (_, _) => { }, (_, _) => { }, null, null, null);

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
        public void FailedDespawnStillDrainsTheNextRequestInTheSameBatch()
        {
            var processed = new List<NetworkIdentity>();
            var lifecycle = new SpawnLifecycle(identity => new NetworkID(identity == _first ? 1UL : 2UL),
                identity =>
                {
                    processed.Add(identity);
                    if (identity == _first) throw new InvalidOperationException("despawn request failed");
                }, null);

            UnityEngine.TestTools.LogAssert.Expect(LogType.Exception,
                new System.Text.RegularExpressions.Regex("despawn request failed"));
            using (lifecycle.BeginBatch())
            {
                Assert.IsTrue(lifecycle.TryDefer(_first, null, null));
                Assert.IsTrue(lifecycle.TryDefer(_second, null, null));
                Assert.IsEmpty(processed);
            }
            CollectionAssert.AreEqual(new[] { _first, _second }, processed);
        }

        [Test]
        public void ClientPreservesIdsAndReleasesFailedBatchBeforeRetry()
        {
            _queue.EnqueueFinish(Id(1, A, B));
            _queue.FlushFinishes(false, _observers);
            AssertPacket(0, "server", Id(1, A, B));

            _queue.EnqueueFinish(Id(2, A));
            _queue.EnqueueFinish(Id(3, B));
            _recorder.onSend = () => throw new InvalidOperationException("Send failure");
            Assert.Throws<InvalidOperationException>(() => _queue.FlushFinishes(false, _observers));
            Assert.IsTrue(_recorder.lastBatch.isDisposed);
            _recorder.onSend = null;
            _queue.FlushFinishes(false, _observers);
            _queue.FlushFinishes(false, _observers);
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
            _queue.FlushFinishes(true, _observers);
            _queue.FlushFinishes(true, _observers);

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
            _queue.FlushFinishes(true, _observers);
            Assert.AreEqual(1, _recorder.packets.Count);
            AssertPacket(0, "2,2,1", Id(1));
        }

        [Test]
        public void ServerRetriesKeepTheOriginalRecipientsAfterRepeatedFailures()
        {
            _queue.EnqueueFinish(Id(1, B));
            _queue.EnqueueFinish(Id(1, B));
            _queue.EnqueueFinish(Id(1, A));
            _recorder.onSend = () => throw new InvalidOperationException("Send failure");
            Assert.Throws<InvalidOperationException>(() => _queue.FlushFinishes(true, _observers));
            Assert.Throws<InvalidOperationException>(() => _queue.FlushFinishes(true, _observers));
            _recorder.onSend = null;
            _queue.FlushFinishes(true, _observers);
            _queue.FlushFinishes(true, _observers);

            Assert.AreEqual(3, _recorder.packets.Count);
            for (int i = 0; i < 3; i++)
                AssertPacket(i, "2,2,1", Id(1));
        }

        [Test]
        public void ServerRetriesOnlyFailedAndUnsentGroupsAheadOfNewWork()
        {
            foreach (var id in new[] { Id(1, A), Id(2, B), Id(1, B), Id(3, B), Id(4, A, B) })
                _queue.EnqueueFinish(id);

            _recorder.onSend = () =>
            {
                if (_recorder.packets.Count != 2) return;
                _queue.EnqueueFinish(Id(5, B));
                throw new InvalidOperationException("Second send failed");
            };
            Assert.Throws<InvalidOperationException>(() => _queue.FlushFinishes(true, _observers));
            Assert.IsTrue(_recorder.lastBatch.isDisposed);
            _recorder.onSend = null;
            _queue.FlushFinishes(true, _observers);
            _queue.FlushFinishes(true, _observers);

            Assert.AreEqual(5, _recorder.packets.Count);
            AssertPacket(0, "1,2", Id(1));
            AssertPacket(1, "2", Id(2), Id(3));
            AssertPacket(2, "2", Id(2), Id(3));
            AssertPacket(3, "1", Id(4, default, B));
            AssertPacket(4, "2", Id(5));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void SendCallbackQueuesWorkForTheNextFlush(bool asServer)
        {
            _queue.EnqueueFinish(Id(1, A));
            _recorder.onSend = () =>
            {
                _recorder.onSend = null;
                _queue.EnqueueFinish(Id(2, B));
                _queue.FlushFinishes(asServer, _observers);
            };
            _queue.FlushFinishes(asServer, _observers);
            Assert.AreEqual(1, _recorder.packets.Count);
            _queue.FlushFinishes(asServer, _observers);
            Assert.AreEqual(2, _recorder.packets.Count);
            AssertPacket(1, asServer ? "2" : "server", asServer ? Id(2) : Id(2, B));
        }

        [Test]
        public void SingleAsyncFinishRetriesWithItsOriginalScopeAndCommitsOnSuccess()
        {
            var id = Id(7, A, B);
            Assert.IsTrue(_first.TryAddObserver(A));
            Assert.IsTrue(_observers.MoveToPending(id, A, new List<NetworkIdentity> { _first }));
            _observers.MarkSent(id);
            _observers.ReceiveReady(A, id, true);

            _recorder.onSend = () =>
            {
                Assert.IsFalse(_observers.HasActive);
                if (_recorder.packets.Count == 1)
                    throw new InvalidOperationException("Send failure");
            };
            Assert.Throws<InvalidOperationException>(() => _queue.FlushFinishes(true, _observers));
            Assert.IsTrue(_observers.HasActive);
            _queue.FlushFinishes(true, _observers);
            _queue.FlushFinishes(true, _observers);
            Assert.IsFalse(_observers.HasActive);
            Assert.AreEqual(2, _recorder.packets.Count);
            AssertPacket(0, "1", Id(7, default, B));
            AssertPacket(1, "1", Id(7, default, B));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RevokingNewReadyDuringSendPreservesOtherWorkAndFailedPrefix(bool fail)
        {
            var identities = new List<NetworkIdentity> { _first };
            var ready = Id(4, B);
            Assert.IsTrue(_first.TryAddObserver(B));
            Assert.IsTrue(_observers.MoveToPending(ready, B, identities));
            _observers.MarkSent(ready);
            _queue.EnqueueFinish(Id(1, A));
            _recorder.onSend = () =>
            {
                _recorder.onSend = null;
                _queue.EnqueueFinish(Id(2, B));
                _observers.ReceiveReady(B, ready, true);
                _queue.EnqueueFinish(Id(3, A));
                _observers.CancelIntersecting(B, identities);
                if (fail)
                    throw new InvalidOperationException("Interrupted after cancelling a new finish");
            };

            if (fail)
                Assert.Throws<InvalidOperationException>(() => _queue.FlushFinishes(true, _observers));
            else
                _queue.FlushFinishes(true, _observers);

            Assert.IsFalse(_observers.HasActive);
            Assert.IsFalse(_first.IsObserver(B));
            Assert.AreEqual(1, _recorder.packets.Count);
            _queue.FlushFinishes(true, _observers);
            _queue.FlushFinishes(true, _observers);
            int next = fail ? 2 : 1;
            Assert.AreEqual(next + 2, _recorder.packets.Count);
            AssertPacket(0, "1", Id(1));
            if (fail)
                AssertPacket(1, "1", Id(1));
            AssertPacket(next, "2", Id(2));
            AssertPacket(next + 1, "1", Id(3));
        }

        [Test]
        public void OnlyUnsentAsyncFinishesRemainCancellableAfterFailure()
        {
            var identities = new List<NetworkIdentity> { _first };
            foreach (var id in new[] { Id(1, A), Id(2, B) })
            {
                Assert.IsTrue(_first.TryAddObserver(id.target));
                Assert.IsTrue(_observers.MoveToPending(id, id.target, identities));
                _observers.MarkSent(id);
                _observers.ReceiveReady(id.target, id, true);
            }

            _recorder.onSend = () =>
            {
                Assert.IsFalse(_observers.HasActive);
                if (_recorder.packets.Count == 2)
                    throw new InvalidOperationException("Second send failed");
            };
            Assert.Throws<InvalidOperationException>(() => _queue.FlushFinishes(true, _observers));
            Assert.IsTrue(_observers.HasActive);
            _observers.CancelIntersecting(A, identities);
            _observers.CancelIntersecting(B, identities);
            Assert.IsTrue(_first.IsObserver(A));
            Assert.IsFalse(_first.IsObserver(B));
            Assert.IsFalse(_observers.HasActive);
            _queue.FlushFinishes(true, _observers);
            Assert.AreEqual(2, _recorder.packets.Count);
        }

        [Test]
        public void ClearingAsyncStateDuringSendDropsStaleRetriesAndKeepsNewWork()
        {
            var old = Id(1, A);
            Assert.IsTrue(_first.TryAddObserver(A));
            Assert.IsTrue(_observers.MoveToPending(old, A, new List<NetworkIdentity> { _first }));
            _observers.MarkSent(old);
            _observers.ReceiveReady(A, old, true);
            _queue.EnqueueFinish(Id(2, B));
            _queue.EnqueueFinish(old);

            _recorder.onSend = () =>
            {
                _observers.Clear();
                _queue.EnqueueFinish(Id(3, A));
                throw new InvalidOperationException("Send interrupted by shutdown");
            };
            Assert.Throws<InvalidOperationException>(() => _queue.FlushFinishes(true, _observers));
            Assert.IsFalse(_observers.HasActive);
            _recorder.onSend = null;
            _queue.FlushFinishes(true, _observers);

            Assert.AreEqual(3, _recorder.packets.Count);
            AssertPacket(0, "1,1", Id(1));
            AssertPacket(1, "2", Id(2));
            AssertPacket(2, "1", Id(3));
        }

        [Test]
        public void RetryingFinishOnlyNotifiesNewLocalSpawns()
        {
            var original = _go.AddComponent<SpawnProbe>();
            var added = _go.AddComponent<SpawnProbe>();
            original.SetIsSpawned(true, true);
            added.SetIsSpawned(true, true);
            _queue.EnqueueLocal(original);
            _queue.EnqueueFinish(Id(1, A));
            _queue.NotifySent();
            _recorder.onSend = () => throw new InvalidOperationException("Send failure");
            Assert.Throws<InvalidOperationException>(() => _queue.FlushFinishes(true, _observers));

            _recorder.onSend = null;
            _queue.EnqueueLocal(added);
            _queue.NotifySent();
            _queue.FlushFinishes(true, _observers);
            _queue.FlushLocal(false);
            Assert.AreEqual(1, original.notifications);
            Assert.AreEqual(1, added.notifications);
            Assert.AreEqual(2, _completed.Count);
            _queue.EnqueueLocal(original);
            _queue.NotifySent();
            Assert.AreEqual(2, original.notifications);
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
            _queue.FlushFinishes(true, _observers);
            Assert.IsFalse(_observers.HasActive);
            Assert.AreEqual(revoke ? 0 : 1, _recorder.packets.Count);
            if (!revoke)
                AssertPacket(0, "1", Id(1));
        }

        [Test]
        public void RevokingOneAsyncFinishKeepsTheMatchingRegularFinish()
        {
            var identities = new List<NetworkIdentity> { _first };
            var id = Id(1, A);
            _queue.EnqueueFinish(id);
            Assert.IsTrue(_first.TryAddObserver(A));
            Assert.IsTrue(_observers.MoveToPending(id, A, identities));
            _observers.MarkSent(id);
            _observers.ReceiveReady(A, id, true);

            _observers.CancelIntersecting(A, identities);
            _queue.FlushFinishes(true, _observers);

            Assert.IsFalse(_observers.HasActive);
            Assert.AreEqual(1, _recorder.packets.Count);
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
        public void CancellingAndReusingAnIdentityDuringCompletionDefersItToTheNextFlush()
        {
            _queue.EnqueueLocal(_first);
            _queue.EnqueueLocal(_second);
            _onComplete = () =>
            {
                _onComplete = null;
                var remaining = _completed[0].identity == _first ? _second : _first;
                Assert.IsTrue(_queue.IsPending(remaining));
                _queue.CancelLocal(remaining);
                _queue.EnqueueLocal(remaining);
                _queue.FlushLocal(true);
            };

            _queue.FlushLocal(true);
            Assert.AreEqual(1, _completed.Count);
            _queue.FlushLocal(false);
            Assert.AreEqual(2, _completed.Count);
            Assert.IsFalse(_completed[1].host);
            Assert.AreNotSame(_completed[0].identity, _completed[1].identity);
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void LocalFailureRetriesOnlyUntouchedIdentitiesWithoutRepeatingNotifications(int throwAt)
        {
            bool runInBackground = Application.runInBackground;
            var host = new GameObject("Host completion");
            host.SetActive(false);
            var rules = ScriptableObject.CreateInstance<NetworkRules>();
            try
            {
                var transport = host.AddComponent<LocalTransport>();
                var manager = host.AddComponent<NetworkManager>();
                manager.startServerFlags = manager.startClientFlags = StartFlags.None;
                manager.transport = transport;
                manager.SetNetworkRules(rules);
                host.SetActive(true);
                CheckHostCompletionAfterFailure(manager, throwAt);
            }
            finally
            {
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(rules);
                Application.runInBackground = runInBackground;
            }
        }

        private void CheckHostCompletionAfterFailure(NetworkManager manager, int throwAt)
        {
            var added = _go.AddComponent<SpawnProbe>();
            var probes = new[]
            {
                _go.AddComponent<SpawnProbe>(), _go.AddComponent<SpawnProbe>(), _go.AddComponent<SpawnProbe>(), added
            };
            foreach (var probe in probes)
            {
                probe.SetIdentity(manager, null, Scene, true, true);
                if (probe != added)
                    _queue.EnqueueLocal(probe);
            }
            _queue.NotifySent();
            _onComplete = () =>
            {
                // Match HierarchyV2.CompleteLocalSpawn. The external identity-added
                // listener fails only after both roles have finished spawning.
                var (identity, isHost) = _completed[_completed.Count - 1];
                identity.TriggerSpawnEvent(true);
                if (isHost)
                {
                    identity.SetIsSpawned(true, false);
                    identity.TriggerSpawnEvent(false);
                }
                if (_completed.Count != throwAt) return;
                _queue.EnqueueLocal(added);
                throw new InvalidOperationException("Identity-added listener failed");
            };
            Assert.Throws<InvalidOperationException>(() => _queue.FlushLocal(true));
            Assert.AreEqual(throwAt, _completed.Count);
            Assert.IsTrue(_queue.IsPending(added));
            Assert.AreEqual(0, added.notifications);
            foreach (var probe in probes)
                Assert.AreEqual(!_completed.Contains((probe, true)), _queue.IsPending(probe));

            _queue.NotifySent();
            _queue.FlushLocal(true);
            _queue.FlushLocal(true);

            CollectionAssert.AreEquivalent(probes, _completed.ConvertAll(entry => entry.identity));
            foreach (var probe in probes)
            {
                Assert.AreEqual(1, probe.notifications);
                CollectionAssert.AreEqual(new[] { true, false }, probe.spawnedRoles);
                probe.TriggerDespawnEvent(false);
                Assert.IsTrue(probe.isFullySpawned);
                Assert.AreEqual(0, probe.sharedDespawns);
                probe.TriggerDespawnEvent(true);
                CollectionAssert.AreEqual(new[] { false, true }, probe.despawnedRoles);
                Assert.AreEqual(1, probe.sharedDespawns, "Shared despawn runs only when the spawn count reaches zero.");
                Assert.IsFalse(probe.isFullySpawned);
                Assert.IsFalse(probe.isSpawned);
            }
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
