using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Utils;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed class SceneLifecycleTests
    {
        private static ScenesModule.SceneOperations Track(ScenesModule scenes, Scene scene, SceneID id)
        {
            var ops = new ScenesModule.SceneOperations(scenes);
            ops.Track(new PendingSceneOperation { idToAssign = id, scenePathHash = Hasher.Hash(scene.path) });
            return ops;
        }

        [Test]
        public void CallbackFailureCannotStrandThePendingLoad()
        {
            var module = new ScenesModule(null, null);
            var scene = SceneManager.GetActiveScene();
            var id = new SceneID(4);
            var ops = Track(module, scene, id);
            module.onSceneLoaded += (_, _) => throw new InvalidOperationException("load callback");
            Assert.Throws<InvalidOperationException>(() => ops.CompleteLoad(scene, LoadSceneMode.Single));
            Assert.IsEmpty(ops.pending);
            Assert.IsTrue(module.TryGetSceneID(scene, out var actual));
            Assert.AreEqual(id, actual);
            Assert.AreEqual(scene, module.sceneStates[id].scene);
        }

        [Test]
        public void RecursiveUnloadFlushPreservesLaterWorkWithoutReplayingTheCurrentScene()
        {
            var module = new ScenesModule(null, null);
            var ops = new ScenesModule.SceneOperations(module);
            var seen = new List<SceneID>();
            var first = new SceneID(1);
            var second = new SceneID(2);
            module.onSceneUnloaded += (id, _) =>
            {
                seen.Add(id);
                if (seen.Count != 1) return;
                ops.DeferUnload(second);
                ops.FlushUnloadEvents();
            };
            ops.DeferUnload(first);
            ops.FlushUnloadEvents();
            CollectionAssert.AreEqual(new[] { first, second }, seen);
        }

        [Test]
        public void LateJoinHistoryContainsOnlyTheCurrentPathForAReusedId()
        {
            var history = new SceneHistory();
            var first = new SceneID(3);
            var other = new SceneID(4);
            var additive = new PurrSceneSettings { mode = LoadSceneMode.Additive };
            history.AddLoadAction(new LoadSceneAction { sceneID = first, scenePathHash = 10, parameters = additive });
            history.AddLoadAction(new LoadSceneAction { sceneID = other, scenePathHash = 20, parameters = additive });
            history.Flush();
            history.AddUnloadAction(new UnloadSceneAction { sceneID = first });
            history.AddLoadAction(new LoadSceneAction { sceneID = first, scenePathHash = 30, parameters = additive });
            history.Flush();
            var live = history.GetFullHistory().actions;
            Assert.AreEqual(2, live.Count);
            Assert.AreEqual(other, live[0].loadSceneAction.sceneID);
            Assert.AreEqual(first, live[1].loadSceneAction.sceneID);
            Assert.AreEqual(30u, live[1].loadSceneAction.scenePathHash);
        }

        private sealed class Probe : INetworkModule
        {
            public int starts;
            public int stops;
            public bool failStart;
            public bool failStop;

            public void Enable(bool asServer)
            {
                starts++;
                if (failStart) throw new InvalidOperationException("start");
            }

            public void Disable(bool asServer)
            {
                stops++;
                if (failStop) throw new InvalidOperationException("stop");
            }
        }

        private sealed class Factory : SceneScopedFactory<Probe>
        {
            private readonly Queue<Probe> _initial;
            public Factory(ScenesModule scenes, params Probe[] initial) : base(scenes) =>
                _initial = new Queue<Probe>(initial);
            protected override Probe CreateModule(SceneID scene, bool asServer) =>
                _initial.Count == 0 ? new Probe() : _initial.Dequeue();
        }

        [Test]
        public void FactoryCanRetryAfterItsFirstSceneFailsToStart()
        {
            var module = new ScenesModule(null, null);
            var id = new SceneID(5);
            var scene = SceneManager.GetActiveScene();
            Track(module, scene, id).CompleteLoad(scene, LoadSceneMode.Single);
            var failed = new Probe { failStart = true };
            var factory = new Factory(module, failed);
            Assert.Throws<InvalidOperationException>(() => factory.Enable(true));
            Assert.AreEqual(1, failed.stops);
            Assert.IsFalse(factory.TryGetModule(id, out _));
            factory.Enable(true);
            Assert.IsTrue(factory.TryGetModule(id, out var current));
            Assert.AreEqual(1, current.starts);
            factory.Disable(true);
            Assert.AreEqual(1, current.stops);
        }

        [UnityTest]
        public IEnumerator FactoryStopsAllScenesOnStartupAndShutdownFailures()
        {
            var original = SceneManager.GetActiveScene();
            var other = SceneManager.CreateScene("Factory cleanup regression");
            try
            {
                var module = new ScenesModule(null, null);
                var a = new SceneID(7);
                var b = new SceneID(8);
                Track(module, original, a).CompleteLoad(original, LoadSceneMode.Single);
                Track(module, other, b).CompleteLoad(other, LoadSceneMode.Single);
                var started = new Probe();
                var failed = new Probe { failStart = true };
                var first = new Probe { failStop = true };
                var last = new Probe();
                var factory = new Factory(module, started, failed, first, last);
                Assert.Throws<InvalidOperationException>(() => factory.Enable(true));
                Assert.AreEqual(1, started.stops);
                Assert.AreEqual(1, failed.stops);
                Assert.IsFalse(factory.TryGetModule(a, out _));
                Assert.IsFalse(factory.TryGetModule(b, out _));
                factory.Enable(true);
                Assert.Throws<InvalidOperationException>(() => factory.Disable(true));
                factory.Disable(true);
                Assert.AreEqual(1, first.stops);
                Assert.AreEqual(1, last.stops);
                Assert.IsFalse(factory.TryGetModule(a, out _));
                Assert.IsFalse(factory.TryGetModule(b, out _));
            }
            finally { SceneManager.UnloadSceneAsync(other); }
            while (other.isLoaded) yield return null;
        }

        [Test]
        public void FactoryDropsAllIndexesBeforeRestartingInTheSameScene()
        {
            var module = new ScenesModule(null, null);
            var id = new SceneID(5);
            var scene = SceneManager.GetActiveScene();
            Track(module, scene, id).CompleteLoad(scene, LoadSceneMode.Single);
            var factory = new Factory(module);
            factory.Enable(true);
            factory.Enable(true);
            Assert.IsTrue(factory.TryGetModule(id, out var first));
            factory.Disable(true);
            factory.Disable(true);
            Assert.AreEqual(1, first.starts);
            Assert.AreEqual(1, first.stops);
            Assert.IsFalse(factory.TryGetModule(id, out _));
            factory.Enable(true);
            Assert.IsTrue(factory.TryGetModule(id, out var next));
            Assert.AreNotSame(first, next);
            Assert.AreEqual(1, next.starts);
            factory.Disable(true);
        }

        [UnityTest]
        public IEnumerator MissingUnloadDoesNotBlockNextSetActive()
        {
            var original = SceneManager.GetActiveScene();
            var scene = SceneManager.CreateScene("Scene queue regression");
            try
            {
                var module = new ScenesModule(null, null);
                var id = new SceneID(6);
                var ops = Track(module, scene, id);
                ops.CompleteLoad(scene, LoadSceneMode.Single);
                ops.Enqueue(new List<SceneAction>
                {
                    new() { type = SceneActionType.Unload, unloadSceneAction = new UnloadSceneAction { sceneID = new SceneID(5) } },
                    new() { type = SceneActionType.SetActive, setActiveSceneAction = new SetActiveSceneAction { sceneID = id } }
                });
                Assert.AreEqual(original, SceneManager.GetActiveScene());
                ops.ProcessNext();
                Assert.AreEqual(scene, SceneManager.GetActiveScene());
            }
            finally
            {
                SceneManager.SetActiveScene(original);
                SceneManager.UnloadSceneAsync(scene);
            }
            while (scene.isLoaded) yield return null;
        }
    }

    public sealed partial class NetworkManagerHostSmokeTests
    {
        [UnityTest]
        public IEnumerator SceneLifecycleOnlyReconnectIncludesPublicScenesBeforeMembership()
        {
            manager.StartHost();
            yield return WaitForHost("scene history visibility");
            var scenes = manager.GetModule<ScenesModule>(true);
            Assert.IsTrue(manager.TryGetSceneID(_host.scene, out var id));
            var unknown = new SceneID(ushort.MaxValue);
            var visitor = new PlayerID(409, false);
            var load = new SceneAction
            {
                type = SceneActionType.Load, loadSceneAction = new LoadSceneAction { sceneID = id }
            };
            var active = new SceneAction
            {
                type = SceneActionType.SetActive, setActiveSceneAction = new SetActiveSceneAction { sceneID = id }
            };
            var actions = new List<SceneAction>
            {
                load,
                new() { type = SceneActionType.Unload, unloadSceneAction = new UnloadSceneAction { sceneID = unknown } },
                active
            };
            var filtered = new List<SceneAction>();
            scenes.FilterActionsForPlayer(visitor, actions, filtered, isReconnect: true);
            CollectionAssert.AreEqual(new[] { load, active }, filtered);
            scenes.FilterActionsForPlayer(visitor, actions, filtered);
            Assert.IsEmpty(filtered);
            scenes.FilterActionsForPlayer(manager.localPlayer, actions, filtered, onlyScene: id);
            CollectionAssert.AreEqual(new[] { load, active }, filtered);
            scenes.FilterActionsForPlayer(manager.localPlayer, actions, filtered, onlyScene: unknown);
            Assert.IsEmpty(filtered);
        }

        [UnityTest]
        public IEnumerator SceneLifecycleJoinCallbackCanRemoveBotWithoutLeavingLoadedMembership()
        {
            manager.StartHost();
            yield return WaitForHost("scene membership");
            var players = manager.GetModule<ScenePlayersModule>(true);
            Assert.IsTrue(manager.TryGetSceneID(_host.scene, out var id));
            var bot = new PlayerID(407, true);
            int loads = 0;
            void Leave(PlayerID player, SceneID scene, bool server)
            {
                if (player == bot) players.RemovePlayerFromScene(player, scene);
            }
            void Count(PlayerID player, SceneID scene, bool server)
            {
                if (player == bot) ++loads;
            }
            players.onPlayerJoinedScene += Leave;
            players.onPlayerLoadedScene += Count;
            try
            {
                players.AddPlayerToScene(bot, id);
                Assert.IsFalse(players.IsPlayerInScene(bot, id));
                Assert.IsFalse(players.IsPlayerLoadedInScene(bot, id));
                Assert.AreEqual(0, loads);
            }
            finally
            {
                players.onPlayerJoinedScene -= Leave;
                players.onPlayerLoadedScene -= Count;
            }
        }
    }
}
