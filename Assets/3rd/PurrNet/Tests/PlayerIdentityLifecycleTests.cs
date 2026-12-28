using System;
using System.Collections;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class PlayerIdentityLifecycleTests
    {
        [DontPack]
        private sealed class Probe : PlayerIdentity<Probe> { }

        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private HierarchyV2 _server;
        private SceneID _scene;
        private Probe _first, _second;
        private bool _background;

        [UnitySetUp]
        public IEnumerator StartHost()
        {
            _background = Application.runInBackground;
            var host = new GameObject("Player identity tests");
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
            _manager.StartHost();
            yield return WaitFor(() => _manager.isHost && _manager.isLocalPlayerReady &&
                _manager.TryGetSceneID(host.scene, out _scene) &&
                _manager.scenePlayersModule.IsPlayerLoadedInScene(_manager.localPlayer, _scene));
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(_scene, out _server));
            _first = CreateProbe();
        }

        private static IEnumerator WaitFor(Func<bool> ready)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 10;
            while (!ready())
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                    Assert.Fail("Host did not reach the expected state.");
                yield return null;
            }
        }

        private static Probe CreateProbe()
        {
            var go = new GameObject("Player identity");
            go.SetActive(false);
            var probe = go.AddComponent<Probe>();
            probe.RecalculateDirectChildren();
            return probe;
        }

        [UnityTearDown]
        public IEnumerator StopHost()
        {
            try
            {
                Release(_first);
                Release(_second);
                if (_manager.isClient) _manager.StopClient();
                if (_manager.isServer) _manager.StopServer();
                yield return WaitFor(() => _manager.clientState == ConnectionState.Disconnected &&
                    _manager.serverState == ConnectionState.Disconnected);
            }
            finally
            {
                if (_prefabs) NetworkPoolManager.RemovePool(_prefabs);
                Object.Destroy(_manager.gameObject);
                Object.Destroy(_rules);
                Object.Destroy(_prefabs);
                Application.runInBackground = _background;
            }
            yield return null;
        }

        private void Release(Probe probe)
        {
            if (!probe) return;
            if (probe.isSpawned) _server.ManualDespawn(probe);
            probe.ResetIdentity();
            Object.DestroyImmediate(probe.gameObject);
        }

        private void Spawn(Probe probe, NetworkID id)
        {
            // Match the prediction bridge's order, with ownership visible at finalization.
            _server.ManualEarlySpawn(probe, id);
            _manager.GetModule<GlobalOwnershipModule>(true)
                .GiveOwnership(probe, _manager.localPlayer, false, isSpawner: true);
            _server.ManualFinalizeSpawn(probe);
            Assert.AreEqual(_manager.localPlayer, probe.owner);
            Assert.IsTrue(probe.isFullySpawned);
        }

        private void ExpectFirst(Probe expected)
        {
            Assert.IsTrue(Probe.TryGetPlayer(_manager.localPlayer, out var actual));
            Assert.AreSame(expected, actual);
            Assert.AreSame(expected, Probe.allPlayers[_manager.localPlayer]);
        }

        [Test]
        public void ManualDespawnAndReuseWithSameIdAndOwnerRestoresLookup()
        {
            var id = _server.ReserveNetworkID();
            for (int i = 0; i < 2; i++)
            {
                Spawn(_first, id);
                ExpectFirst(_first);
                _server.ManualDespawn(_first);
                Assert.IsFalse(_first.isSpawned || _first.isFullySpawned || _first.isInPool);
                Assert.IsFalse(_server.TryGetIdentity(id, out _));
                Assert.IsFalse(Probe.TryGetPlayer(_manager.localPlayer, out _));
            }
        }

        [Test]
        public void ReusedPlayerJoinsBehindTheRemainingPlayerWithTheSameOwner()
        {
            var id = _server.ReserveNetworkID();
            Spawn(_first, id);
            _second = CreateProbe();
            Spawn(_second, _server.ReserveNetworkID());
            ExpectFirst(_first);
            _server.ManualDespawn(_first);
            ExpectFirst(_second);
            Spawn(_first, id);
            ExpectFirst(_second);
            _server.ManualDespawn(_second);
            ExpectFirst(_first);
            _server.ManualDespawn(_first);
            Assert.IsFalse(Probe.TryGetPlayer(_manager.localPlayer, out _));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LookupSurvivesUntilTheLastHostRoleLeaves(bool serverFirst)
        {
            Spawn(_first, _server.ReserveNetworkID());
            Assert.IsTrue(_first.IsSpawned(false));
            _first.TriggerDespawnEvent(serverFirst);
            Assert.IsTrue(_first.IsSpawned(!serverFirst));
            ExpectFirst(_first);
            _server.ManualDespawn(_first);
            Assert.IsFalse(Probe.TryGetPlayer(_manager.localPlayer, out _));
        }
    }
}
