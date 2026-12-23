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
            _probe.RecalculateDirectChildren();
        }

        [UnityTearDown]
        public IEnumerator StopHost()
        {
            try
            {
                if (_probe)
                {
                    _probe.ResetIdentity();
                    Object.DestroyImmediate(_probe.gameObject);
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
        public IEnumerator PoolingBeforeVisibilityFlushDoesNotDuplicateTicksOnReuse()
        {
            var absent = new PlayerID(999, false);
            for (int i = 0; i < 3; i++)
            {
                Spawn(i == 0);
                Assert.IsTrue(_probe.WhitelistPlayer(absent));
                Assert.IsTrue(_probe.BlacklistPlayer(absent));
                _probe.ResetIdentity();
            }

            // Reuse before the next tick. An old registration would now call the new modules too.
            Spawn(false);
            var server = _manager.GetModule<TickManager>(true);
            int ticks = 0;
            void CountTick() => ticks++;
            server.onTick += CountTick;
            try
            {
                yield return WaitFor(() => ticks > 0, "first tick after reuse");
                Assert.AreEqual(ticks * TickOrder.Length, _probe.ticks.Count);
                for (int i = 0; i < _probe.ticks.Count; i++)
                    Assert.AreEqual(TickOrder[i % TickOrder.Length], _probe.ticks[i]);
            }
            finally
            {
                server.onTick -= CountTick;
            }
        }

        [UnityTest]
        public IEnumerator ServerDespawnCancelsAnUnflushedVisibilityTick()
        {
            Spawn(false);
            Assert.IsTrue(_probe.BlacklistPlayer(new PlayerID(999, false)));
            bool changed = false;
            _probe.duringServerDespawn = () => changed = _probe.WhitelistPlayer(new PlayerID(998, false));
            _probe.TriggerDespawnEvent(true);
            _probe.duringServerDespawn = null;
            Assert.IsTrue(changed);
            var server = _manager.GetModule<TickManager>(true);
            uint tick = server.localTick;
            yield return WaitFor(() => server.localTick != tick, "tick after server despawn");
            Assert.IsEmpty(_probe.ticks);
        }

        [UnityTest]
        public IEnumerator DestroyWithClearedSpawnFlagDetachesPlayerCallbacks()
        {
            Spawn(false);
            _probe.gameObject.SetActive(true);
            _probe.SetIsSpawned(false, true);
            var joins = _probe.joins;
            Object.Destroy(_probe.gameObject);
            yield return null;
            Assert.IsTrue(_probe == null);

            var players = _manager.GetModule<PlayersManager>(true);
            var bot = players.CreateBot();
            players.KickPlayer(bot);
            Assert.IsEmpty(joins);
        }

        [UnityTest]
        public IEnumerator VisibilityCallbackCanReuseIdentityWithoutTickingTheNewSpawn()
        {
            Spawn(false);
            var player = _manager.localPlayer;
            Assert.IsTrue(_probe.TryAddObserver(player));
            Assert.IsTrue(_probe.BlacklistPlayer(player));

            int removals = 0;
            void ReuseOnFirstRemoval(PlayerID removed)
            {
                if (++removals != 1)
                    return;

                _probe.ResetIdentity();
                Spawn(false);
                _probe.TryAddObserver(removed);
                _probe.BlacklistPlayer(removed);
            }

            _probe.onObserverRemoved += ReuseOnFirstRemoval;
            try
            {
                _probe.ServerTick();
                Assert.AreEqual(1, removals);
                Assert.IsEmpty(_probe.ticks);
                Assert.IsTrue(_probe.IsObserver(player));
                _probe.ServerTick();
                Assert.AreEqual(2, removals);
                CollectionAssert.AreEqual(TickOrder, _probe.ticks);
            }
            finally
            {
                _probe.onObserverRemoved -= ReuseOnFirstRemoval;
            }
            yield break;
        }

        [UnityTest]
        public IEnumerator VisibilityCallbackQueuesAnotherPlayerForTheNextTick()
        {
            var players = _manager.GetModule<PlayersManager>(true);
            var scenes = _manager.GetModule<ScenePlayersModule>(true);
            var bot = players.CreateBot();
            if (!scenes.IsPlayerLoadedInScene(bot, _scene))
                scenes.AddPlayerToScene(bot, _scene);

            Spawn(true);
            Assert.IsTrue(_probe.TryAddObserver(bot));
            Assert.IsTrue(_probe.TryAddObserver(_manager.localPlayer));
            Assert.IsTrue(_probe.BlacklistPlayer(bot));
            void RemoveLocalPlayer(PlayerID removed)
            {
                if (removed == bot)
                    _probe.BlacklistPlayer(_manager.localPlayer);
            }

            _probe.onObserverRemoved += RemoveLocalPlayer;
            try
            {
                _probe.ClientTick();
                Assert.IsFalse(_probe.IsObserver(bot));
                Assert.IsTrue(_probe.IsObserver(_manager.localPlayer));
                CollectionAssert.AreEqual(TickOrder, _probe.ticks);
                _probe.ticks.Clear();
                _probe.ClientTick();
                Assert.IsFalse(_probe.IsObserver(_manager.localPlayer));
                CollectionAssert.AreEqual(TickOrder, _probe.ticks);
            }
            finally
            {
                _probe.onObserverRemoved -= RemoveLocalPlayer;
                players.KickPlayer(bot);
            }
            yield break;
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
