using System;
using System.Collections;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class NetworkIdentitySubscriptionTests
    {
        private static readonly string[] TickOrder = { "identity", "first", "second" };

        private bool _runInBackground;
        private GameObject _host;
        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private NetworkIdentitySubscriptionProbe _probe;
        private SceneID _scene;
        private HierarchyV2 _hierarchy;

        [UnitySetUp]
        public IEnumerator StartHost()
        {
            _runInBackground = Application.runInBackground;
            _host = new GameObject("Identity subscription tests");
            _host.SetActive(false);
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;
            var transport = _host.AddComponent<LocalTransport>();
            _manager = _host.AddComponent<NetworkManager>();
            _manager.startServerFlags = StartFlags.None;
            _manager.startClientFlags = StartFlags.None;
            _manager.transport = transport;
            _manager.SetNetworkRules(_rules);
            _manager.SetPrefabProvider(_prefabs);
            _host.SetActive(true);
            _manager.StartHost();

            yield return WaitFor(() => _manager.isHost && _manager.isLocalPlayerReady &&
                    _manager.TryGetSceneID(_host.scene, out _scene) &&
                    _manager.scenePlayersModule.IsPlayerLoadedInScene(_manager.localPlayer, _scene),
                "host login and scene load");
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(_scene, out _hierarchy));
            var go = new GameObject("Subscription probe");
            go.SetActive(false);
            _probe = go.AddComponent<NetworkIdentitySubscriptionProbe>();
        }

        [UnityTearDown]
        public IEnumerator StopHost()
        {
            try
            {
                if (_probe)
                {
                    _probe.ResetIdentity();
                    Object.Destroy(_probe.gameObject);
                }
                if (_manager.isClient)
                    _manager.StopClient();
                if (_manager.isServer)
                    _manager.StopServer();
                yield return WaitFor(() => _manager.clientState == ConnectionState.Disconnected &&
                    _manager.serverState == ConnectionState.Disconnected, "host shutdown");
            }
            finally
            {
                Object.Destroy(_host);
                Object.Destroy(_prefabs);
                Object.Destroy(_rules);
                Application.runInBackground = _runInBackground;
            }
            yield return null;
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

        private void Spawn(bool host)
        {
            _probe.SetIdentity(_manager, _hierarchy, _scene, true, host);
            _probe.TriggerSpawnEvent(true);
            if (host)
                _probe.TriggerSpawnEvent(false);
        }

        [UnityTest]
        public IEnumerator HostTicksOnlyOnClientUntilThatSideDespawns()
        {
            Spawn(true);
            _probe.ServerTick();
            Assert.IsEmpty(_probe.ticks);
            _probe.ClientTick();
            CollectionAssert.AreEqual(TickOrder, _probe.ticks);

            _probe.ticks.Clear();
            _probe.TriggerDespawnEvent(false);
            _probe.ServerTick();
            CollectionAssert.AreEqual(TickOrder, _probe.ticks);

            _probe.ticks.Clear();
            yield return WaitFor(() => _probe.ticks.Count > 0, "server tick");
            _probe.ResetIdentity();
            _probe.ticks.Clear();
            uint tick = _manager.tickModule.localTick;
            yield return WaitFor(() => _manager.tickModule.localTick != tick, "tick after reset");
            Assert.IsEmpty(_probe.ticks);
        }

        [UnityTest]
        public IEnumerator VisibilityUpdatesShareOneTemporaryServerRegistration()
        {
            Spawn(true);
            var absent = new PlayerID(999, false);
            Assert.IsTrue(_probe.WhitelistPlayer(absent));
            Assert.IsTrue(_probe.RemoveWhitelistPlayer(absent));
            _probe.ServerTick();
            Assert.IsEmpty(_probe.ticks);
            _probe.ClientTick();
            CollectionAssert.AreEqual(TickOrder, _probe.ticks);

            _probe.TriggerDespawnEvent(false);
            _probe.ticks.Clear();
            yield return WaitFor(() => _probe.ticks.Count > 0, "persistent server registration");
            _probe.TriggerDespawnEvent(true);
            _probe.ticks.Clear();
            uint tick = _manager.tickModule.localTick;
            yield return WaitFor(() => _manager.tickModule.localTick != tick, "tick after despawn");
            Assert.IsEmpty(_probe.ticks);
        }

        [UnityTest]
        public IEnumerator ResetDuringTickSkipsOldModulesAndReuseBuildsOneNewSet()
        {
            Spawn(false);
            _probe.duringTick = _probe.ResetIdentity;
            _probe.ServerTick();
            CollectionAssert.AreEqual(new[] { "identity" }, _probe.ticks);
            Assert.IsTrue(_probe.isInPool);
            _probe.duringTick = null;
            _probe.ticks.Clear();

            Spawn(true);
            _probe.ClientTick();
            CollectionAssert.AreEqual(TickOrder, _probe.ticks);
            yield break;
        }

        [UnityTest]
        public IEnumerator ExceptionsInOneTickDoNotSuppressLaterModules()
        {
            Spawn(false);
            _probe.duringTick = () => throw new InvalidOperationException("Identity tick failed");
            _probe.failFirstModule = true;
            LogAssert.Expect(LogType.Exception, new Regex("Identity tick failed"));
            LogAssert.Expect(LogType.Exception, new Regex("First module failed"));
            _probe.ServerTick();
            _probe.duringTick = null;
            _probe.failFirstModule = false;
            CollectionAssert.AreEqual(TickOrder, _probe.ticks);
            yield break;
        }

        [UnityTest]
        public IEnumerator PoolReuseDetachesPlayerAndSceneCallbacksAndBindsThemOnce()
        {
            var players = _manager.GetModule<PlayersManager>(true);
            var scenes = _manager.GetModule<ScenePlayersModule>(true);
            for (int i = 1; i <= 2; i++)
            {
                Spawn(false);
                var bot = players.CreateBot();
                if (!scenes.IsPlayerLoadedInScene(bot, _scene))
                    scenes.AddPlayerToScene(bot, _scene);
                Assert.AreEqual(i, _probe.joins.Count);
                Assert.AreEqual((bot, true), _probe.joins[i - 1]);
                Assert.AreEqual(i, _probe.loaded.Count);
                Assert.AreEqual(bot, _probe.loaded[i - 1]);

                scenes.RemovePlayerFromScene(bot, _scene);
                players.KickPlayer(bot);
                Assert.AreEqual(i, _probe.unloaded.Count);
                Assert.AreEqual(bot, _probe.unloaded[i - 1]);
                Assert.AreEqual(i, _probe.departures.Count);
                Assert.AreEqual((bot, true), _probe.departures[i - 1]);

                _probe.ResetIdentity();
                var ignored = players.CreateBot();
                players.KickPlayer(ignored);
                Assert.AreEqual(i, _probe.joins.Count);
                Assert.AreEqual(i, _probe.loaded.Count);
                Assert.AreEqual(i, _probe.departures.Count);
                Assert.AreEqual(i, _probe.unloaded.Count);
            }
            yield break;
        }
    }
}
