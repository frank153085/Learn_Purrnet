using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class HierarchySpawnReentrancyTests
    {
        private const int Prefab = 79;
        private static readonly string[] ServerCycle =
            { "spawn server", "spawn", "added", "despawn server", "despawn", "removed", "reset" };

        // Local instrumentation must not register another network type.
        [DontPack]
        private sealed class Probe : NetworkIdentity
        {
            public readonly List<string> calls = new();
            public Action duringServerSpawn;
            public Action initialize;

            protected override void OnInitializeModules() => initialize?.Invoke();
            public Action duringSharedSpawn;

            protected override void OnSpawned(bool asServer)
            {
                calls.Add(asServer ? "spawn server" : "spawn client");
                if (asServer)
                    duringServerSpawn?.Invoke();
            }

            protected override void OnSpawned()
            {
                calls.Add("spawn");
                duringSharedSpawn?.Invoke();
            }

            protected override void OnDespawned(bool asServer) =>
                calls.Add(asServer ? "despawn server" : "despawn client");

            protected override void OnDespawned() => calls.Add("despawn");
            protected override void OnPoolReset() => calls.Add("reset");
        }

        private readonly List<Probe> _probes = new();
        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private HierarchyV2 _server;
        private bool _background;

        private IEnumerator StartNetwork(bool host = false)
        {
            _background = Application.runInBackground;
            var go = new GameObject("Spawn reentrancy");
            go.SetActive(false);
            var transport = go.AddComponent<LocalTransport>();
            _manager = go.AddComponent<NetworkManager>();
            _manager.startServerFlags = _manager.startClientFlags = StartFlags.None;
            _manager.transport = transport;
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;
            _manager.SetNetworkRules(_rules);
            _manager.SetPrefabProvider(_prefabs);
            go.SetActive(true);
            if (host)
            {
                _manager.StartHost();
                yield return WaitFor(() => _manager.isHost && _manager.isLocalPlayerReady &&
                    _manager.TryGetSceneID(go.scene, out var scene) &&
                    _manager.scenePlayersModule.IsPlayerLoadedInScene(_manager.localPlayer, scene), "host login");
            }
            else
            {
                _manager.StartServer();
                yield return null;
            }

            Assert.IsTrue(_manager.isServer);
            Assert.IsTrue(_manager.TryGetSceneID(go.scene, out var sceneId));
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(sceneId, out _server));
            _server.onIdentityAdded += identity =>
            {
                if (identity is Probe probe) probe.calls.Add("added");
            };
            _server.onIdentityRemoved += identity =>
            {
                if (identity is Probe probe) probe.calls.Add("removed");
            };
        }

        private static IEnumerator WaitFor(Func<bool> ready, string phase)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 10;
            while (!ready())
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                    Assert.Fail($"Timed out during {phase}");
                yield return null;
            }
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            try
            {
                foreach (var probe in _probes)
                {
                    if (!probe) continue;
                    probe.duringServerSpawn = probe.duringSharedSpawn = null;
                }
                foreach (var probe in _probes)
                {
                    if (probe && probe.isSpawned) probe.Despawn();
                    if (probe) Object.DestroyImmediate(probe.gameObject);
                }
                _probes.Clear();
                if (_manager && _manager.isClient) _manager.StopClient();
                if (_manager && _manager.isServer) _manager.StopServer();
                if (_manager)
                    yield return WaitFor(() => _manager.clientState == ConnectionState.Disconnected &&
                        _manager.serverState == ConnectionState.Disconnected, "shutdown");
            }
            finally
            {
                if (_prefabs) NetworkPoolManager.RemovePool(_prefabs);
                if (_manager) Object.Destroy(_manager.gameObject);
                if (_prefabs) Object.Destroy(_prefabs);
                if (_rules) Object.Destroy(_rules);
                Application.runInBackground = _background;
            }
            yield return null;
        }

        private Probe CreateProbe(string name, Probe parent = null)
        {
            var go = new GameObject(name);
            go.SetActive(false);
            if (parent) go.transform.SetParent(parent.transform, false);
            var probe = go.AddComponent<Probe>();
            _probes.Add(probe);
            return probe;
        }

        private NetworkID Spawn(Probe root)
        {
            NetworkManager.SetupPrefabInfo(root.gameObject, Prefab, true);
            _server.InternalSpawn(root.gameObject);
            Assert.IsTrue(root.isSpawned);
            Assert.IsFalse(root.isFullySpawned);
            return root.id.Value;
        }

        private void AssertRetired(Probe probe, NetworkID previousId, string[] expected)
        {
            CollectionAssert.AreEqual(expected, probe.calls, probe.name);
            Assert.IsFalse(_server.TryGetIdentity(previousId, out _), probe.name);
            Assert.IsTrue(probe.isInPool, probe.name);
            Assert.IsFalse(probe.IsSpawned(true) || probe.IsSpawned(false) || probe.isFullySpawned, probe.name);
            Assert.IsNull(probe.networkManager, probe.name);
        }

        [UnityTest]
        public IEnumerator SpawnValidationUsesTheOriginalOrderAcrossNestedSubscriptionChanges()
        {
            yield return StartNetwork();
            var scene = (IRemoteSpawnScene)_server;
            var calls = new List<string>();
            ValidateSpawnAction first = null;
            ValidateSpawnAction added = (_, _) => { calls.Add("added"); return true; };
            ValidateSpawnAction reject = (_, _) => { calls.Add("reject"); return false; };
            ValidateSpawnAction repeated = (_, _) => { calls.Add("repeated"); return true; };
            first = (player, packet) =>
            {
                calls.Add("first");
                _server.onClientSpawnValidate -= first;
                _server.onClientSpawnValidate -= reject;
                _server.onClientSpawnValidate += added;
                _server.onClientSpawnValidate -= repeated;
                Assert.IsNull(scene.FindRejectingValidator(player, packet));
                calls.Add("return");
                return true;
            };

            _server.onClientSpawnValidate += first;
            _server.onClientSpawnValidate += repeated;
            _server.onClientSpawnValidate += repeated;
            _server.onClientSpawnValidate += reject;
            _server.onClientSpawnValidate += (_, _) => { calls.Add("after"); return true; };

            Assert.AreSame(reject, scene.FindRejectingValidator(default, default));
            CollectionAssert.AreEqual(new[]
            {
                "first", "repeated", "after", "added", "return", "repeated", "repeated", "reject"
            }, calls);
        }

        [UnityTest]
        public IEnumerator FailedRemovalListenerDoesNotInterruptOtherListenersOrDeferredDespawns()
        {
            yield return StartNetwork();
            var first = CreateProbe("First");
            var second = CreateProbe("Second");
            var firstId = new NetworkID(71001);
            var secondId = new NetworkID(71002);
            _server.ManualEarlySpawn(second, secondId);
            _server.ManualFinalizeSpawn(second);
            _server.ManualEarlySpawn(first, firstId);
            var removed = new List<NetworkIdentity>();
            _server.onIdentityRemoved += identity =>
            {
                if (identity == first) throw new InvalidOperationException("removal listener failed");
            };
            _server.onIdentityRemoved += removed.Add;
            first.duringServerSpawn = () =>
            {
                _server.ManualDespawn(first);
                _server.ManualDespawn(second);
            };

            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("removal listener failed"));
            _server.ManualFinalizeSpawn(first);
            CollectionAssert.AreEqual(new NetworkIdentity[] { first, second }, removed);
            Assert.IsFalse(_server.TryGetIdentity(firstId, out _));
            Assert.IsFalse(_server.TryGetIdentity(secondId, out _));
        }

        [UnityTest]
        public IEnumerator FailedChildInitializationRollsBackOnlyItsOwnTree()
        {
            yield return StartNetwork();
            var root = CreateProbe("Root");
            var child = CreateProbe("Failing child", root);
            var other = CreateProbe("Nested spawn");
            NetworkID rootId = default, nestedId = default;
            child.initialize = () =>
            {
                rootId = root.id.Value;
                nestedId = Spawn(other);
                throw new InvalidOperationException("child failed");
            };

            Assert.Throws<InvalidOperationException>(() => Spawn(root));
            _server.PostNetworkMessages();
            Assert.IsFalse(_server.TryGetIdentity(rootId, out _));
            Assert.IsFalse(root.isSpawned);
            Assert.IsFalse(child.isSpawned);
            Assert.IsTrue(_server.TryGetIdentity(nestedId, out var survivor));
            Assert.AreSame(other, survivor);
            Assert.IsTrue(other.isFullySpawned);
        }

        [UnityTest]
        public IEnumerator DirectDestructionInAQueuedActionStopsTheOldRegistration()
        {
            yield return StartNetwork();
            var probe = CreateProbe("Destroyed in queued action");
            probe.gameObject.SetActive(true);
            probe.QueueOnSpawned(() => Object.DestroyImmediate(probe.gameObject));
            probe.QueueOnSpawned(() => probe.calls.Add("stale"));
            var id = Spawn(probe);
            _server.PostNetworkMessages();
            Assert.IsFalse(probe);
            Assert.IsFalse(_server.TryGetIdentity(id, out _));
            CollectionAssert.DoesNotContain(probe.calls, "stale");
            CollectionAssert.DoesNotContain(probe.calls, "spawn");
            CollectionAssert.DoesNotContain(probe.calls, "added");
            Assert.IsFalse(probe.isFullySpawned);
        }

        [UnityTest]
        public IEnumerator HostFinishesBothRolesBeforeHonoringRepeatedDespawnRequests()
        {
            yield return StartNetwork(host: true);
            var probe = CreateProbe("Host");
            probe.duringServerSpawn = probe.Despawn;
            probe.QueueOnSpawned(() =>
            {
                probe.calls.Add("queued");
                probe.Despawn();
            });
            probe.duringSharedSpawn = probe.Despawn;
            var id = Spawn(probe);
            _server.PostNetworkMessages();

            AssertRetired(probe, id, new[]
            {
                "spawn server", "queued", "spawn", "spawn client", "added",
                "despawn client", "despawn server", "despawn", "removed", "reset"
            });
            Assert.AreEqual(1, NetworkPoolManager.GetPool(_manager).GetPooledCount(Prefab));
        }

        [UnityTest]
        public IEnumerator SharedSpawnCanRetireAndReuseTheSameInstanceInOneFrame()
        {
            yield return StartNetwork();
            var probe = CreateProbe("Reuse");
            var original = probe.gameObject;
            var scene = original.scene;
            probe.duringSharedSpawn = probe.Despawn;
            var first = Spawn(probe);
            using var prototype = HierarchyPool.GetFullPrototype(original.transform);
            _server.PostNetworkMessages();
            AssertRetired(probe, first, ServerCycle);

            var pool = NetworkPoolManager.GetPool(_manager);
            Assert.AreEqual(1, pool.GetPooledCount(Prefab));
            Assert.IsTrue(HierarchyPool.TryBuildPrototype(new PoolPair(null, pool), prototype, null,
                out var reused, out _));
            Assert.AreSame(original, reused);
            Assert.AreSame(probe, reused.GetComponent<Probe>());
            Assert.AreEqual(0, pool.GetPooledCount(Prefab));
            reused.transform.SetParent(null, false);
            if (reused.scene != scene) SceneManager.MoveGameObjectToScene(reused, scene);

            probe.calls.Clear();
            probe.duringSharedSpawn = null;
            _server.InternalSpawn(reused);
            var second = probe.id.Value;
            Assert.AreNotEqual(first, second);
            _server.PostNetworkMessages();
            Assert.IsTrue(probe.isFullySpawned);
            Assert.IsFalse(probe.isInPool);
            probe.Despawn();
            AssertRetired(probe, second, ServerCycle);
            Assert.AreEqual(1, pool.GetPooledCount(Prefab));
        }

        [UnityTest]
        public IEnumerator DespawnCompletingAPendingSpawnDoesNotRetireItTwice()
        {
            yield return StartNetwork();
            var probe = CreateProbe("Pending");
            probe.duringSharedSpawn = probe.Despawn;
            var id = Spawn(probe);
            probe.Despawn();
            AssertRetired(probe, id, ServerCycle);
            _server.PostNetworkMessages();
            AssertRetired(probe, id, ServerCycle);
            Assert.AreEqual(1, NetworkPoolManager.GetPool(_manager).GetPooledCount(Prefab));
        }

        [UnityTest]
        public IEnumerator ChildRequestSurvivesReparentBeforeTheSpawnBatchFinishes()
        {
            yield return StartNetwork();
            var target = CreateProbe("New parent");
            var targetId = Spawn(target);
            _server.PostNetworkMessages();

            var root = CreateProbe("Original parent");
            var child = CreateProbe("Moving child", root);
            root.duringSharedSpawn = () =>
            {
                child.Despawn();
                root.Despawn();
                child.transform.SetParent(target.transform, false);
                _server.OnParentChanged(child, target.transform, false);
                if (child.isSpawned && child.parent == target && target.directChildren.Count == 1 &&
                    target.directChildren[0] == child)
                    root.calls.Add("moved");
            };
            var rootId = Spawn(root);
            var childId = child.id.Value;
            _server.PostNetworkMessages();

            AssertRetired(root, rootId, new[]
            {
                "spawn server", "spawn", "moved", "added", "despawn server", "despawn", "removed", "reset"
            });
            AssertRetired(child, childId, ServerCycle);
            Assert.IsTrue(_server.TryGetIdentity(targetId, out var registered));
            Assert.AreSame(target, registered);
            Assert.IsTrue(target.isFullySpawned);
            Assert.IsEmpty(target.directChildren);
            Assert.AreEqual(2, NetworkPoolManager.GetPool(_manager).GetPooledCount(Prefab));
        }

        [UnityTest]
        public IEnumerator OverlappingParentAndChildRequestsRetireEachIdentityOnce()
        {
            yield return StartNetwork();
            var root = CreateProbe("Parent");
            var child = CreateProbe("Child", root);
            var sibling = child.gameObject.AddComponent<Probe>();
            _probes.Add(sibling);
            root.duringSharedSpawn = () =>
            {
                child.Despawn();
                root.Despawn();
            };
            child.duringSharedSpawn = root.Despawn;
            sibling.duringSharedSpawn = child.Despawn;
            var rootId = Spawn(root);
            var childId = child.id.Value;
            var siblingId = sibling.id.Value;
            _server.PostNetworkMessages();

            AssertRetired(root, rootId, ServerCycle);
            AssertRetired(child, childId, ServerCycle);
            AssertRetired(sibling, siblingId, ServerCycle);
            Assert.AreEqual(2, NetworkPoolManager.GetPool(_manager).GetPooledCount(Prefab));
        }
    }
}
