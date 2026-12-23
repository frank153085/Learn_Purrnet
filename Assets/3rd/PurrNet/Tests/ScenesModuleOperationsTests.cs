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

        private static void Complete(ScenesModule scenes, Scene scene, SceneID id)
        {
            var operations = new ScenesModule.SceneOperations(scenes);
            operations.Track(new PendingSceneOperation { idToAssign = id, scenePathHash = Hasher.Hash(scene.path) });
            operations.CompleteLoad(scene, LoadSceneMode.Single);
        }

        [Test]
        public void LoadAndVisibilityCallbacksSeeBothDirectionsThroughExistingViews()
        {
            var module = new ScenesModule(null, null);
            var scene = SceneManager.GetActiveScene();
            var key = new SceneID(12);
            var ids = module.scenes;
            var states = module.sceneStates;
            int callbacks = 0;
            void Check(SceneID id, bool expectedVisibility)
            {
                Assert.AreEqual(key, id);
                CollectionAssert.AreEqual(new[] { key }, ids);
                Assert.AreEqual(scene, states[id].scene);
                Assert.AreEqual(expectedVisibility, states[id].settings.isPublic);
                Assert.IsTrue(module.IsLoadedBySceneAction(key));
                Assert.IsTrue(module.TryGetSceneID(scene, out var found));
                Assert.AreEqual(id, found);
                Assert.IsTrue(module.TryGetScene(scene.buildIndex, out found));
                Assert.AreEqual(id, found);
                Assert.IsTrue(module.IsSceneLoaded(scene.buildIndex));
                callbacks++;
            }

            module.onPreSceneLoaded += (id, _) => Check(id, false);
            module.onSceneLoaded += (id, _) => Check(id, false);
            module.onPostSceneLoaded += (id, _) => Check(id, false);
            module.onSceneVisibilityChanged += (id, visible, _) => Check(id, visible);

            Complete(module, scene, key);
            module.UpdateSceneVisibility(key, true);
            Assert.AreEqual(4, callbacks);
            Assert.IsTrue(states[key].settings.isPublic);
        }

        [UnityTest]
        public IEnumerator TransferRemovesConflictingHandleBeforeConflictingIdAndDoesNotReplayLoads()
        {
            var module = new ScenesModule(null, null);
            var first = SceneManager.GetActiveScene();
            var second = SceneManager.CreateScene("PurrNet registry transfer");
            var original = new SceneID(10);
            var replacement = new SceneID(11);
            try
            {
                Complete(module, first, original);
                Complete(module, second, replacement);
                var events = new List<SceneID>();
                module.onPreSceneUnloaded += (id, asServer) =>
                {
                    events.Add(id);
                    Assert.IsFalse(module.TryGetSceneState(id, out _));
                    Assert.IsFalse(module.IsLoadedBySceneAction(id));
                    Assert.IsFalse(module.TryGetSceneID(first, out _));
                    Assert.AreEqual(id == original, module.TryGetSceneID(second, out _));
                };
                module.onPostSceneUnloaded += (id, _) => Assert.IsFalse(module.sceneStates.ContainsKey(id));
                module.onSceneLoaded += (_, _) => Assert.Fail("Transfer replays loads only after reconciliation");

                // Exercise binding independently of the project's scene build list.
                var bind = (System.Action<Scene, PurrSceneSettings, SceneID>)System.Delegate.CreateDelegate(
                    typeof(System.Action<Scene, PurrSceneSettings, SceneID>), module, "BindLoadedTransferScene");
                bind(first, default, replacement);
                bind(first, new PurrSceneSettings { isPublic = true }, replacement);
                module.FixedUpdate();

                CollectionAssert.AreEqual(new[] { original, replacement }, events);
                CollectionAssert.AreEqual(new[] { replacement }, module.scenes);
                Assert.IsTrue(module.TryGetSceneID(first, out var current));
                Assert.AreEqual(replacement, current);
                Assert.IsTrue(module.sceneStates[replacement].settings.isPublic);
                Assert.IsTrue(module.IsLoadedBySceneAction(replacement));
            }
            finally
            {
                if (second.isLoaded)
                    SceneManager.UnloadSceneAsync(second);
            }
            while (second.isLoaded)
                yield return null;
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
                var ids = new List<SceneID>(scenes.scenes);
                Assert.IsTrue(scenes.TryGetSceneID(host.scene, out var managerId));
                Assert.IsFalse(scenes.Cleanup());
                Assert.IsFalse(scenes.Cleanup());
                Assert.IsTrue(scenes.Cleanup());
                Assert.IsTrue(host.scene.isLoaded);
                Assert.IsEmpty(scenes.sceneStates);
                CollectionAssert.AreEqual(ids, scenes.scenes);
                Assert.IsTrue(scenes.TryGetSceneID(host.scene, out var retained));
                Assert.AreEqual(managerId, retained);
                Assert.IsFalse(scenes.TryGetSceneState(managerId, out _));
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
