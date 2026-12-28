using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Pooling;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class HierarchyObserverRemovalTests
    {
        private static readonly PlayerID A = new(1, false);
        private static readonly PlayerID B = new(2, false);
        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private HierarchyV2 _hierarchy;
        private NetworkIdentity _identity;
        private Scene _scene;
        private SceneID _id;
        private bool _runInBackground;
        private Action<PlayerID, NetworkIdentity, bool> _changed;
        private readonly List<string> _events = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _events.Clear();
            _runInBackground = Application.runInBackground;
            ushort id = 60000;
            while (NetworkPoolManager.TryGetScenePool(new SceneID(id), out _))
                id--;
            _id = new SceneID(id);
            var host = new GameObject("Observer removal server");
            host.SetActive(false);
            var transport = host.AddComponent<LocalTransport>();
            _manager = host.AddComponent<NetworkManager>();
            _manager.startServerFlags = _manager.startClientFlags = StartFlags.None;
            _manager.transport = transport;
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;
            _manager.SetNetworkRules(_rules);
            _manager.SetPrefabProvider(_prefabs);
            host.SetActive(true);
            _manager.StartServer();
            yield return null;
            Assert.IsTrue(_manager.isServer);

            _scene = SceneManager.CreateScene("Observer removal " + id);
            _hierarchy = new HierarchyV2(_manager, _id, _scene, _manager.scenePlayersModule,
                _manager.playerModule, true);
            var callback = typeof(HierarchyV2).GetMethod("OnObserverChanged",
                BindingFlags.Instance | BindingFlags.NonPublic);
            _changed = (Action<PlayerID, NetworkIdentity, bool>)callback.CreateDelegate(
                typeof(Action<PlayerID, NetworkIdentity, bool>), _hierarchy);

            var go = new GameObject("Observed identity");
            go.SetActive(false);
            SceneManager.MoveGameObjectToScene(go, _scene);
            _identity = go.AddComponent<NetworkIdentity>();
            _identity.SetIsSpawned(true, true);
            _identity.onObserverAdded += player => _events.Add($"added {player.id.value}");
            _hierarchy.onLateObserverAdded += (player, _) => _events.Add($"late {player.id.value}");
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            try
            {
                if (_identity)
                {
                    _identity.ClearObservers();
                    _identity.SetIsSpawned(false, true);
                    Object.DestroyImmediate(_identity.gameObject);
                }
                _hierarchy?.Cleanup();
                _hierarchy = null;
                if (_manager && _manager.isServer)
                    _manager.StopServer();
                yield return null;
            }
            finally
            {
                NetworkPoolManager.RemovePool(_id);
                if (_prefabs) NetworkPoolManager.RemovePool(_prefabs);
                if (_manager) Object.Destroy(_manager.gameObject);
                Object.Destroy(_rules);
                Object.Destroy(_prefabs);
                Application.runInBackground = _runInBackground;
            }
            if (_scene.IsValid() && _scene.isLoaded)
                yield return SceneManager.UnloadSceneAsync(_scene);
            yield return null;
        }

        private void QueueObserver(PlayerID player)
        {
            // Visibility updates membership before notifying the hierarchy.
            _identity.TryAddObserver(player);
            _changed(player, _identity, true);
        }

        private void RegisterRoot()
        {
            _identity.SetIsSpawned(false, true);
            _identity.RecalculateDirectChildren();
            _hierarchy.ManualEarlySpawn(_identity, new NetworkID(7101));
            _hierarchy.ManualFinalizeSpawn(_identity);
        }

        private AsyncObserverTracker StageObservers(NetworkIdentity sibling, PlayerID player, bool ready)
        {
            var tracker = (AsyncObserverTracker)typeof(HierarchyV2)
                .GetField("_asyncObservers", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(_hierarchy);
            var id = new SpawnID(12, player, default);
            _identity.TryAddObserver(player);
            sibling.TryAddObserver(player);
            Assert.IsTrue(tracker.MoveToPending(id, player, new List<NetworkIdentity> { _identity, sibling }));
            tracker.MarkSent(id);
            if (ready)
                tracker.ReceiveReady(player, id, true);
            return tracker;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ManualObserverRemovalCancelsOnlyTheOriginalAdmission(bool readmit)
        {
            RegisterRoot();
            bool original = true;
            _hierarchy.onObserverAdded += (player, identity) =>
            {
                _events.Add("admit");
                if (!original) return;
                original = false;
                _hierarchy.ManualRemoveObserver(identity, player);
                if (readmit) _hierarchy.ManualAddObserver(identity, player);
            };
            _hierarchy.onObserverRemoved += (_, _) => _events.Add("removed");
            _hierarchy.onSentSpawnPacket += (_, _, _) => _events.Add("sent");

            _hierarchy.ManualAddObserver(_identity, A);
            var expected = readmit
                ? new[] { "admit", "removed", "admit", "added 1", "late 1", "sent" }
                : new[] { "admit", "removed" };
            Assert.AreEqual(readmit, _identity.IsObserver(A));
            CollectionAssert.AreEqual(expected, _events);
            _hierarchy.PostNetworkMessages();
            CollectionAssert.AreEqual(expected, _events);
        }

        [Test]
        public void ManualObserverReaddedDuringLateNotificationSendsOnlyTheNewRelationship()
        {
            RegisterRoot();
            bool original = true;
            _hierarchy.onLateObserverAdded += (player, identity) =>
            {
                if (!original) return;
                original = false;
                _hierarchy.ManualRemoveObserver(identity, player);
                _hierarchy.ManualAddObserver(identity, player);
            };
            _hierarchy.onSentSpawnPacket += (_, _, _) => _events.Add("sent");

            _hierarchy.ManualAddObserver(_identity, A);
            CollectionAssert.AreEqual(new[] { "added 1", "late 1", "added 1", "late 1", "sent" }, _events);
            CollectionAssert.AreEqual(new[] { A }, _identity.observers);
        }

        [Test]
        public void ManualDespawnIgnoresAnUnregisteredInstanceWithTheSameId()
        {
            RegisterRoot();
            var id = _identity.id.Value;
            var other = _identity.gameObject.AddComponent<NetworkIdentity>();
            other.SetID(id);
            other.TryAddObserver(A);
            _hierarchy.onIdentityRemoved += _ => _events.Add("removed");

            _hierarchy.ManualDespawn(other);

            Assert.IsTrue(_hierarchy.TryGetIdentity(id, out var current));
            Assert.AreSame(_identity, current);
            Assert.IsTrue(other.IsObserver(A));
            Assert.IsEmpty(_events);
        }

        [Test]
        public void ManualDespawnDoesNotRemoveAReplacementOnRetry()
        {
            RegisterRoot();
            var id = _identity.id.Value;
            var replacement = _identity.gameObject.AddComponent<NetworkIdentity>();
            _hierarchy.onIdentityRemoved += removed =>
            {
                if (!ReferenceEquals(removed, _identity)) return;
                _events.Add("removed");
                if (_events.Count != 1) return;
                Assert.IsFalse(removed.isSpawned);
                Assert.IsFalse(_hierarchy.TryGetIdentity(id, out _));
                _hierarchy.ManualEarlySpawn(replacement, id);
                _hierarchy.ManualFinalizeSpawn(replacement);
            };

            _hierarchy.ManualDespawn(_identity);
            _hierarchy.ManualDespawn(_identity);
            Assert.IsTrue(_hierarchy.TryGetIdentity(id, out var current));
            Assert.AreSame(replacement, current);
            CollectionAssert.AreEqual(new[] { "removed" }, _events);
            _hierarchy.ManualDespawn(replacement);
        }

        [Test]
        public void CancellingBeforeFinalizeDropsOldWorkAndAllowsTheSameManualRegistrationAgain()
        {
            var id = new NetworkID(7105);
            _hierarchy.onIdentityAdded += _ => _events.Add("added");
            _hierarchy.ManualEarlySpawn(_identity, id);
            _identity.QueueOnSpawned(() => _events.Add("stale"));
            _hierarchy.ManualDespawn(_identity);
            _hierarchy.ManualFinalizeSpawn(_identity);
            Assert.IsEmpty(_events);

            _hierarchy.ManualEarlySpawn(_identity, id);
            _identity.QueueOnSpawned(() => _events.Add("new"));
            _hierarchy.ManualFinalizeSpawn(_identity);
            _hierarchy.ManualFinalizeSpawn(_identity);
            Assert.IsTrue(_identity.isFullySpawned);
            CollectionAssert.AreEqual(new[] { "new", "added" }, _events);
            _hierarchy.ManualDespawn(_identity);
            Assert.IsFalse(_identity.isFullySpawned);
        }

        [Test]
        public void DeferredManualDespawnCannotRemoveTheSameInstanceRegisteredByARemovalListener()
        {
            var id = new NetworkID(7106);
            _hierarchy.onIdentityAdded += _ => _events.Add("added");
            _hierarchy.onIdentityRemoved += removed =>
            {
                _events.Add("removed");
                if (_events.Count != 2) return;
                _hierarchy.ManualEarlySpawn(removed, id);
                _hierarchy.ManualFinalizeSpawn(removed);
            };
            _hierarchy.ManualEarlySpawn(_identity, id);
            _identity.QueueOnSpawned(() =>
            {
                _hierarchy.ManualDespawn(_identity);
                _hierarchy.ManualDespawn(_identity);
            });
            _hierarchy.ManualFinalizeSpawn(_identity);
            CollectionAssert.AreEqual(new[] { "added", "removed", "added" }, _events);
            Assert.IsTrue(_hierarchy.TryGetIdentity(id, out var live));
            Assert.AreSame(_identity, live);
            Assert.IsTrue(live.isFullySpawned);
            Assert.IsFalse(live.isInPool);
            _hierarchy.ManualDespawn(live);
        }

        [Test]
        public void ManualDespawnReentryPreservesCallbackOrderAndNextSpawnCount()
        {
            var probe = _identity.gameObject.AddComponent<NetworkIdentityOwnershipProbe>();
            var id = new NetworkID(7102);
            _hierarchy.ManualEarlySpawn(probe, id);
            _hierarchy.ManualFinalizeSpawn(probe);
            probe.TryAddObserver(A);
            bool nested = false;
            _hierarchy.onObserverRemoved += (_, _) => _events.Add("observer");
            probe.onPhase = (phase, _) =>
            {
                if (phase != "despawn") return;
                _events.Add("despawn");
                if (nested) return;
                nested = true;
                _hierarchy.ManualDespawn(probe);
            };
            _hierarchy.onIdentityRemoved += removed =>
                _events.Add($"removed spawned={removed.isSpawned} registered={_hierarchy.TryGetIdentity(id, out _)}");

            _hierarchy.ManualDespawn(probe);
            CollectionAssert.AreEqual(new[] { "observer", "despawn", "removed spawned=False registered=False" }, _events);
            _hierarchy.ManualEarlySpawn(probe, id);
            _hierarchy.ManualFinalizeSpawn(probe);
            Assert.IsTrue(probe.isFullySpawned);
            _hierarchy.ManualDespawn(probe);
            Assert.IsFalse(probe.isFullySpawned);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ManualDespawnCancelsUnconfirmedObserversBeforeReuse(bool failed)
        {
            RegisterRoot();
            var sibling = _identity.gameObject.AddComponent<NetworkIdentity>();
            var tracker = StageObservers(sibling, A, false);
            if (failed)
                tracker.ReceiveReady(A, new SpawnID(12, A, default), false);
            _hierarchy.onObserverRemoved += (_, _) => _events.Add("unexpected");
            _hierarchy.onIdentityRemoved += _ => _events.Add("removed");

            _hierarchy.ManualDespawn(_identity);

            Assert.IsFalse(tracker.HasActive);
            Assert.IsFalse(_identity.IsObserverOrPending(A));
            Assert.IsFalse(sibling.IsObserverOrPending(A));
            CollectionAssert.AreEqual(new[] { "removed" }, _events);
        }

        [Test]
        public void ManualDespawnReturnsObserverListsWhenRemovalThrowsAndCanBeRetried()
        {
            RegisterRoot();
            var sibling = _identity.gameObject.AddComponent<NetworkIdentity>();
            sibling.SetIdentity(_manager, _hierarchy, _id, true, false);
            StageObservers(sibling, A, true);
            _events.Clear();
            _hierarchy.onIdentityRemoved += _ => _events.Add("removed");
            ObserverAction fail = (_, _) => throw new InvalidOperationException("observer");
            _hierarchy.onObserverRemoved += fail;
            var warm = new List<NetworkIdentity>[5];
            for (int i = 0; i < warm.Length; i++)
                warm[i] = ListPool<NetworkIdentity>.Instantiate();
            foreach (var list in warm)
                ListPool<NetworkIdentity>.Destroy(list);
            ListPool<PlayerID>.Destroy(ListPool<PlayerID>.Instantiate());
            var players = ListPool<PlayerID>.GetCount();
            var identities = ListPool<NetworkIdentity>.GetCount();

            Assert.Throws<InvalidOperationException>(() => _hierarchy.ManualDespawn(_identity));
            Assert.AreEqual(players, ListPool<PlayerID>.GetCount());
            Assert.AreEqual(identities, ListPool<NetworkIdentity>.GetCount());
            Assert.IsTrue(_hierarchy.TryGetIdentity(_identity.id.Value, out _));
            _hierarchy.onObserverRemoved -= fail;
            _hierarchy.ManualDespawn(_identity);
            CollectionAssert.AreEqual(new[] { "removed" }, _events);
        }

        [Test]
        public void DestroyCallbackCanReplaceTheRegistrationWithoutAStaleCleanupRemovingIt()
        {
            RegisterRoot();
            var id = _identity.id.Value;
            var replacement = _identity.gameObject.AddComponent<NetworkIdentity>();
            _hierarchy.onIdentityRemoved += removed =>
            {
                if (!ReferenceEquals(removed, _identity)) return;
                Assert.IsFalse(_hierarchy.TryGetIdentity(id, out _));
                _events.Add("removed");
                _hierarchy.CleanupDestroyedIdentity(removed);
                _hierarchy.ManualEarlySpawn(replacement, id);
                _hierarchy.ManualFinalizeSpawn(replacement);
            };

            _hierarchy.CleanupDestroyedIdentity(_identity);
            _hierarchy.CleanupDestroyedIdentity(_identity);
            Assert.IsTrue(_hierarchy.TryGetIdentity(id, out var current));
            Assert.AreSame(replacement, current);
            CollectionAssert.AreEqual(new[] { "removed" }, _events);
            _hierarchy.CleanupDestroyedIdentity(replacement);
        }

        [Test]
        public void DestroyDuringObserverRemovalDoesNotRestartTheCancellationOrNotifyTwice()
        {
            RegisterRoot();
            var sibling = _identity.gameObject.AddComponent<NetworkIdentity>();
            sibling.SetIdentity(_manager, _hierarchy, _id, true, false);
            var tracker = StageObservers(sibling, A, true);
            StageObservers(sibling, B, true);
            _events.Clear();
            sibling.onObserverRemoved += player => _events.Add($"sibling {player.id.value}");
            _hierarchy.onObserverRemoved += (player, removed) =>
            {
                Assert.AreSame(sibling, removed);
                Assert.IsFalse(sibling.IsObserver(player));
                _events.Add($"hierarchy {player.id.value}");
                if (player == B)
                    _hierarchy.CleanupDestroyedIdentity(_identity);
            };
            _hierarchy.onIdentityRemoved += _ => _events.Add("unregistered");

            _hierarchy.CleanupDestroyedIdentity(_identity);
            _hierarchy.CleanupDestroyedIdentity(_identity);
            Assert.IsFalse(tracker.HasActive);
            Assert.IsFalse(_hierarchy.TryGetIdentity(_identity.id.Value, out _));
            CollectionAssert.AreEqual(new[]
            {
                "sibling 2", "hierarchy 2", "sibling 1", "hierarchy 1", "unregistered"
            }, _events);
        }

        [Test]
        public void FailedDestroyCallbackReturnsScratchListsAndAllowsRetry()
        {
            RegisterRoot();
            var sibling = _identity.gameObject.AddComponent<NetworkIdentity>();
            sibling.SetIdentity(_manager, _hierarchy, _id, true, false);
            var tracker = StageObservers(sibling, A, true);
            _events.Clear();
            _hierarchy.onObserverRemoved += (_, _) => throw new InvalidOperationException("observer");
            _hierarchy.onIdentityRemoved += _ => _events.Add("unregistered");

            // Warm enough lists for traversal, cancellation and the temporary GetComponents buffer.
            var warm = new List<NetworkIdentity>[8];
            for (int i = 0; i < warm.Length; i++)
                warm[i] = ListPool<NetworkIdentity>.Instantiate();
            foreach (var list in warm)
                ListPool<NetworkIdentity>.Destroy(list);
            int before = ListPool<NetworkIdentity>.GetCount();
            Assert.Throws<InvalidOperationException>(() => _hierarchy.CleanupDestroyedIdentity(_identity));
            Assert.AreEqual(before, ListPool<NetworkIdentity>.GetCount());
            Assert.IsFalse(tracker.HasActive);
            Assert.IsTrue(_hierarchy.TryGetIdentity(_identity.id.Value, out _));
            _hierarchy.CleanupDestroyedIdentity(_identity);
            CollectionAssert.AreEqual(new[] { "unregistered" }, _events);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DestroyCancelsPendingObserversAndOnlySendsForUncoveredRoots(bool alreadyFailed)
        {
            RegisterRoot();
            var sibling = _identity.gameObject.AddComponent<NetworkIdentity>();
            var tracker = StageObservers(sibling, A, false);
            _hierarchy.onObserverRemoved += (_, _) => _events.Add("unexpected");
            _hierarchy.onIdentityRemoved += _ => _events.Add("unregistered");
            int sends = 0;
            void BeforeSend() => sends++;
            _hierarchy.Enable();
            _manager.playerModule.onBeforeReliableOrderedSend += BeforeSend;
            try
            {
                if (alreadyFailed)
                    tracker.ReceiveReady(A, new SpawnID(12, A, default), false);
                Assert.AreEqual(alreadyFailed ? 1 : 0, sends);
                _hierarchy.CleanupDestroyedIdentity(_identity);
                Assert.AreEqual(1, sends, "a failed Ready already caused the root's despawn");
                Assert.IsFalse(tracker.HasActive);
            }
            finally
            {
                _manager.playerModule.onBeforeReliableOrderedSend -= BeforeSend;
                _hierarchy.Disable();
            }
            Assert.IsFalse(_identity.IsObserverOrPending(A));
            Assert.IsFalse(sibling.IsObserverOrPending(A));
            CollectionAssert.AreEqual(new[] { "unregistered" }, _events);
        }

        private IEnumerator StartHostClient()
        {
            _identity.skipSceneAutoSpawning = true;
            _manager.StartClient();
            var deadline = Time.realtimeSinceStartupAsDouble + 10;
            while (!_manager.isLocalPlayerReady)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "host login");
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator ManualDespawnKeepsAnIndependentlyRegisteredHostRoleAlive()
        {
            yield return StartHostClient();
            // These isolated hierarchies register each role separately. The server
            // has no implicit mirror in the client's scene factory.
            var client = new HierarchyV2(_manager, _id, _scene, _manager.GetModule<ScenePlayersModule>(false),
                _manager.GetModule<PlayersManager>(false), false);
            try
            {
                RegisterRoot();
                var id = _identity.id.Value;
                client.ManualEarlySpawn(_identity, id);
                client.ManualFinalizeSpawn(_identity);
                _hierarchy.onIdentityRemoved += _ => _events.Add("server");
                client.onIdentityRemoved += _ => _events.Add("client");

                _hierarchy.ManualDespawn(_identity);
                Assert.IsFalse(_identity.IsSpawned(true));
                Assert.IsTrue(_identity.IsSpawned(false));
                Assert.IsTrue(_identity.isFullySpawned);
                Assert.IsTrue(client.TryGetIdentity(id, out _));
                client.ManualDespawn(_identity);
                Assert.IsFalse(_identity.isSpawned);
                Assert.IsFalse(_identity.isFullySpawned);
                Assert.IsFalse(client.TryGetIdentity(id, out _));
                CollectionAssert.AreEqual(new[] { "server", "client" }, _events);
            }
            finally
            {
                client.Cleanup();
                _manager.StopClient();
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator DestroyOnHostUnregistersEachRoleAfterBothDespawn()
        {
            yield return StartHostClient();
            var client = new HierarchyV2(_manager, _id, _scene, _manager.GetModule<ScenePlayersModule>(false),
                _manager.GetModule<PlayersManager>(false), false);
            try
            {
                _identity.gameObject.SetActive(true);
                RegisterRoot();
                var id = _identity.id.Value;
                client.ManualEarlySpawn(_identity, id);
                client.ManualFinalizeSpawn(_identity);
                _hierarchy.onIdentityRemoved += removed => _events.Add($"server spawned={removed.isSpawned}");
                client.onIdentityRemoved += removed => _events.Add($"client spawned={removed.isSpawned}");

                Object.DestroyImmediate(_identity.gameObject);
                Assert.IsFalse(_hierarchy.TryGetIdentity(id, out _));
                Assert.IsFalse(client.TryGetIdentity(id, out _));
                CollectionAssert.AreEqual(new[] { "server spawned=False", "client spawned=False" }, _events);
            }
            finally
            {
                client.Cleanup();
                _manager.StopClient();
            }
            yield return null;
        }

        [Test]
        public void ManualRemovalCancelsBeforeCallbacksAndUsesTheCurrentHierarchySubscription()
        {
            QueueObserver(A);
            QueueObserver(B);
            ObserverAction original = (_, _) => _events.Add("old subscription");
            _hierarchy.onObserverRemoved += original;
            _identity.onObserverRemoved += player =>
            {
                _events.Add($"identity {player.id.value} observing={_identity.IsObserver(player)}");
                _hierarchy.onObserverRemoved -= original;
                _hierarchy.onObserverRemoved += (removed, identity) =>
                    _events.Add($"hierarchy {removed.id.value} same={identity == _identity}");
                // A nested flush must already see the cancellation, but still dispatch B.
                _hierarchy.PostNetworkMessages();
            };

            _hierarchy.ManualRemoveObserver(_identity, A);
            _hierarchy.ManualRemoveObserver(_identity, A);
            _hierarchy.PostNetworkMessages();
            CollectionAssert.AreEqual(new[]
            {
                "identity 1 observing=False", "added 2", "late 2", "hierarchy 1 same=True"
            }, _events);
            CollectionAssert.AreEqual(new[] { B }, _identity.observers);
        }

        [Test]
        public void VisibilityRemovalKeepsTheNewAdditionQueuedDuringTheIdentityCallback()
        {
            QueueObserver(A);
            QueueObserver(B);
            _identity.onObserverRemoved += player =>
            {
                _events.Add($"identity {player.id.value}");
                QueueObserver(player);
            };
            _hierarchy.onObserverRemoved += (player, _) => _events.Add($"hierarchy {player.id.value}");
            Assert.IsTrue(_identity.TryRemoveObserver(A));
            _changed(A, _identity, false);
            _hierarchy.PostNetworkMessages();
            _hierarchy.PostNetworkMessages();

            CollectionAssert.AreEqual(new[]
            {
                "identity 1", "hierarchy 1", "added 2", "added 1", "late 2", "late 1"
            }, _events);
            CollectionAssert.AreEqual(new[] { B, A }, _identity.observers);
        }
    }
}
