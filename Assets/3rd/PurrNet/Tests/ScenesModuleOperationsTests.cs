using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed class ScenesModuleOperationsTests
    {
        [Test]
        public void FirstMatchingLoadStaysPendingThroughAllCallbacks()
        {
            var scenes = new ScenesModule(null, null);
            var operations = new ScenesModule.SceneOperations(scenes);
            var scene = SceneManager.GetActiveScene();
            var hash = Hasher.Hash(scene.path);
            var first = new SceneID(1);
            var second = new SceneID(2);
            operations.Track(new PendingSceneOperation { idToAssign = first, scenePathHash = hash });
            operations.Track(new PendingSceneOperation { idToAssign = second, scenePathHash = hash });
            var events = new List<string>();
            scenes.onPreSceneLoaded += (id, _) => events.Add($"pre {operations.pending.Count}");
            scenes.onSceneLoaded += (id, _) => events.Add($"load {operations.pending.Count}");
            scenes.onPostSceneLoaded += (id, _) => events.Add($"post {operations.pending.Count}");

            operations.CompleteLoad(scene, LoadSceneMode.Additive);
            Assert.IsEmpty(events);
            operations.CompleteLoad(scene, LoadSceneMode.Single);

            CollectionAssert.AreEqual(new[] { "pre 2", "load 2", "post 2" }, events);
            Assert.IsTrue(scenes.IsLoadedBySceneAction(first));
            Assert.IsFalse(operations.IsBuildPending(first));
            Assert.IsTrue(operations.IsBuildPending(second, hash));
        }

        [Test]
        public void TransferRetainsOnlyLoadsMatchingBothIdAndPath()
        {
            var operations = new ScenesModule.SceneOperations(new ScenesModule(null, null));
            var id = new SceneID(3);
            operations.Track(new PendingSceneOperation { idToAssign = id, scenePathHash = 100 });
            operations.Track(new PendingSceneOperation { idToAssign = id, scenePathHash = 200 });
            operations.Track(new PendingSceneOperation { idToAssign = new SceneID(4), scenePathHash = 200 });

            operations.DiscardStaleLoads(new Dictionary<SceneID, uint> { [id] = 200 });
            Assert.AreEqual(1, operations.pending.Count);
            Assert.IsTrue(operations.IsBuildPending(id, 200));
        }

        [Test]
        public void UnloadQueuedFromCallbackRunsInSameFlush()
        {
            var scenes = new ScenesModule(null, null);
            var operations = new ScenesModule.SceneOperations(scenes);
            var events = new List<SceneID>();
            var first = new SceneID(1);
            var second = new SceneID(2);
            scenes.onSceneUnloaded += (id, _) =>
            {
                events.Add(id);
                if (id == first)
                    operations.DeferUnload(second);
            };
            operations.DeferUnload(first);
            operations.FlushUnloadEvents();
            operations.FlushUnloadEvents();

            CollectionAssert.AreEqual(new[] { first, second }, events);
        }

        [UnityTest]
        public IEnumerator OfflineCleanupCompletesOneStepAfterUnloadingAndKeepsManagerScene()
        {
            bool originalRunInBackground = Application.runInBackground;
            var host = new GameObject("Scene cleanup test");
            host.SetActive(false);
            var rules = ScriptableObject.CreateInstance<NetworkRules>();
            ScenesModule scenes = null;
            try
            {
                rules.SetSceneCleanupModeOnDisconnect(SceneCleanupMode.OnlineOnly);
                var transport = host.AddComponent<LocalTransport>();
                var manager = host.AddComponent<NetworkManager>();
                manager.transport = transport;
                manager.startServerFlags = manager.startClientFlags = StartFlags.None;
                manager.SetNetworkRules(rules);
                host.SetActive(true);

                var players = new PlayersManager(manager, null, null);
                scenes = new ScenesModule(manager, players);
                scenes.SetScenePlayers(new ScenePlayersModule(manager, scenes, players));
                scenes.OnConnectionState(ConnectionState.Connected, true);
                Assert.IsFalse(scenes.Cleanup());
                Assert.IsFalse(scenes.Cleanup());
                Assert.IsTrue(scenes.Cleanup());
                Assert.IsTrue(host.scene.isLoaded);
            }
            finally
            {
                scenes?.Disable(true);
                Object.Destroy(host);
                Object.Destroy(rules);
                Application.runInBackground = originalRunInBackground;
            }
            yield return null;
        }
    }
}
