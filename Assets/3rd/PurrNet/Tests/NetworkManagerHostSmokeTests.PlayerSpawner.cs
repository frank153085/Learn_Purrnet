using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed partial class NetworkManagerHostSmokeTests
    {
        private sealed class PlayerSpawnProbe : IProvidePrefabInstantiated, IProvideSpawnPoints, IDisposable
        {
            private readonly GameObject _root = new("Player spawner test");
            private readonly List<GameObject> _instances = new();
            public readonly GameObject prefab = new("Player template");
            public readonly PlayerSpawner spawner;
            public Action<PlayerID, SceneID> onPoint;
            public int count => _instances.Count;
            public GameObject first => _instances[0];

            public PlayerSpawnProbe()
            {
                _root.SetActive(false);
                spawner = _root.AddComponent<PlayerSpawner>();
                typeof(PlayerSpawner).GetField("_playerPrefab", BindingFlags.NonPublic | BindingFlags.Instance)
                    .SetValue(spawner, prefab);
                spawner.SetPrefabInstantiatedProvider(this);
                spawner.SetRespawnPointProvider(this);
            }

            public SpawnPoint NextSpawnPoint(PlayerID player, SceneID scene)
            {
                onPoint?.Invoke(player, scene);
                return new SpawnPoint { rotation = Quaternion.identity };
            }

            public void OnPrefabInstantiated(GameObject instance, PlayerID player, SceneID scene)
                => _instances.Add(instance);

            public void Dispose()
            {
                foreach (var go in _instances)
                    if (go) Object.Destroy(go);
                Object.Destroy(_root);
                Object.Destroy(prefab);
            }
        }

        [UnityTest]
        public IEnumerator PlayerSpawnerSubscribesOnceAndDetachesFromLoadedScenes()
        {
            manager.StartHost();
            yield return WaitForHost("player spawner subscription");
            using var probe = new PlayerSpawnProbe();
            var spawner = probe.spawner;
            var scenes = manager.GetModule<ScenePlayersModule>(true);
            Assert.IsTrue(manager.TryGetSceneID(_host.scene, out var scene));
            spawner.Subscribe(manager, false);
            Assert.AreEqual(0, probe.count);
            spawner.Subscribe(manager, true);
            spawner.Subscribe(manager, true);
            Assert.AreEqual(1, probe.count);
            spawner.Unsubscribe(manager, false);
            scenes.RemovePlayerFromScene(manager.localPlayer, scene);
            scenes.AddPlayerToScene(manager.localPlayer, scene);
            Assert.AreEqual(2, probe.count);
            spawner.Unsubscribe(manager, true);
            scenes.RemovePlayerFromScene(manager.localPlayer, scene);
            scenes.AddPlayerToScene(manager.localPlayer, scene);
            Assert.AreEqual(2, probe.count);
        }

        [UnityTest]
        public IEnumerator PlayerSpawnerSkipsPlayerUnloadedByThePointProvider()
        {
            manager.StartHost();
            yield return WaitForHost("player spawner scene changes");
            using var probe = new PlayerSpawnProbe();
            var scenes = manager.GetModule<ScenePlayersModule>(true);
            Assert.IsTrue(manager.TryGetSceneID(_host.scene, out var scene));
            probe.onPoint = scenes.RemovePlayerFromScene;
            probe.spawner.Subscribe(manager, true);
            Assert.AreEqual(0, probe.count);
            probe.onPoint = null;
            scenes.AddPlayerToScene(manager.localPlayer, scene);
            Assert.AreEqual(1, probe.count);
            probe.spawner.Unsubscribe(manager, true);
        }

        [UnityTest]
        public IEnumerator PlayerSpawnerHandlesReentrantSceneEntryOnce()
        {
            manager.StartHost();
            yield return WaitForHost("player spawner reentrant load");
            using var probe = new PlayerSpawnProbe();
            var scenes = manager.GetModule<ScenePlayersModule>(true);
            probe.onPoint = (player, scene) =>
            {
                probe.onPoint = null;
                scenes.RemovePlayerFromScene(player, scene);
                scenes.AddPlayerToScene(player, scene);
            };
            probe.spawner.Subscribe(manager, true);
            Assert.AreEqual(1, probe.count);
            probe.spawner.Unsubscribe(manager, true);
        }

        [UnityTest]
        public IEnumerator PlayerSpawnerKeepsAValidCursorWhenTheNextPointDisappears()
        {
            manager.StartHost();
            yield return WaitForHost("player spawner missing point");
            using var probe = new PlayerSpawnProbe();
            var spawner = probe.spawner;
            spawner.ResetSpawnPointProvider();
            var points = (List<Transform>)spawner.SpawnPoints;
            points.Add(spawner.transform);
            points.Add(probe.prefab.transform);
            spawner.Subscribe(manager, true);
            Assert.AreEqual(1, probe.count);
            points[1] = null;
            var scenes = manager.GetModule<ScenePlayersModule>(true);
            Assert.IsTrue(manager.TryGetSceneID(_host.scene, out var scene));
            scenes.RemovePlayerFromScene(manager.localPlayer, scene);
            scenes.AddPlayerToScene(manager.localPlayer, scene);
            Assert.AreEqual(1, points.Count);
            Assert.AreEqual(2, probe.count);
            spawner.Unsubscribe(manager, true);
        }

        [UnityTest]
        public IEnumerator PlayerSpawnerReusesALiveAvatarOnResubscription()
        {
            manager.StartHost();
            yield return WaitForHost("player spawner ownership");
            using var probe = new PlayerSpawnProbe();
            probe.prefab.AddComponent<PrefabLink>();
            _prefabs.AddRuntimePrefab("PlayerSpawnerTest", probe.prefab);
            var spawner = probe.spawner;
            spawner.Subscribe(manager, true);
            Assert.AreEqual(1, probe.count);
            Assert.AreEqual(manager.localPlayer, probe.first.GetComponent<PrefabLink>().owner);
            spawner.Unsubscribe(manager, true);
            spawner.Subscribe(manager, true);
            Assert.AreEqual(1, probe.count);
            spawner.Unsubscribe(manager, true);
        }
    }
}
