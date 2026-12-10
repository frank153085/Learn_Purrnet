using System.Collections.Generic;
using PurrNet;
using PurrNet.Modules;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    sealed class RoomSceneLoader
    {
        readonly NetworkManager net;
        readonly RoomCapacity capacity;
        readonly List<ArenaSceneLoad> waiting = new();
        readonly List<ArenaSceneLoad> loading = new();
        readonly List<ArenaSceneLoad> pendingUnloads = new List<ArenaSceneLoad>();

        public RoomSceneLoader(NetworkManager net, RoomCapacity capacity)
        {
            this.net = net;
            this.capacity = capacity;
        }
        public int Loading => loading.Count;
        public int Waiting => waiting.Count;

        public ArenaSceneLoad Load(RoomGame game, int room, int generation)
        {
            int index = SceneUtility.GetBuildIndexByScenePath(game.scenePath);
            if (index < 0) return null;
            var world = new ArenaSceneLoad(index, room, generation, game);
            waiting.Add(world);
            StartWaiting();
            return world.Failed ? null : world;
        }

        void StartWaiting()
        {
            while (waiting.Count > 0 && loading.Count < capacity.Loads)
            {
                var world = waiting[0];
                waiting.RemoveAt(0);
                try { Submit(world); }
                catch (System.Exception error)
                {
                    world.Failed = true;
                    Retire(world);
                    UnityEngine.Debug.LogError($"Arena load failed room={world.room} generation={world.generation}: {error}");
                }
            }
        }

        void Submit(ArenaSceneLoad world)
        {
            var settings = new PurrSceneSettings { isPublic = false, mode = LoadSceneMode.Additive, physicsMode = world.physics };
            double began = UnityEngine.Time.realtimeSinceStartupAsDouble;
            long stamp = RoomTiming.Start();
            var operation = net.sceneModule.LoadSceneAsync(world.buildIndex, settings);
            if (operation == null) { world.Failed = true; return; }
            world.Submitted(net.sceneModule.lastSceneId, operation, began);
            loading.Add(world);
            RoomTiming.End(world.room, world.generation, world.game, "LoadSubmit", stamp);
            if (RoomTiming.SceneEvent != null)
            {
                RoomTiming.SceneEvent(world.room, world.generation, world.game, "LoadBegin", 0);
                operation.completed += _ => RoomTiming.SceneEvent?.Invoke(world.room, world.generation, world.game, "Loaded", world.AgeSeconds);
            }
        }

        public void Retire(ArenaSceneLoad world)
        {
            if (world.Retired) return;
            world.Retired = true;
            waiting.Remove(world);
            if (world.Operation != null) pendingUnloads.Add(world);
            world.Round?.Dispose();
        }

        public void Flush()
        {
            for (int i = loading.Count - 1; i >= 0; i--)
            {
                var world = loading[i];
                if (world.Operation.isDone && (world.Ready || world.Retired))
                    loading.RemoveAt(i);
            }
            for (int i = pendingUnloads.Count - 1; i >= 0; i--)
            {
                var world = pendingUnloads[i];
                if (!world.Operation.isDone || UnityEngine.Time.realtimeSinceStartupAsDouble < world.RetryUnloadAfter) continue;
                try
                {
                    if (TryUnload(world)) pendingUnloads.RemoveAt(i);
                }
                catch (System.Exception error)
                {
                    world.RetryUnloadAfter = UnityEngine.Time.realtimeSinceStartupAsDouble + 1;
                    UnityEngine.Debug.LogError($"Arena unload failed room={world.room} generation={world.generation}: {error}");
                }
            }
            StartWaiting();
        }

        bool TryUnload(ArenaSceneLoad world)
        {
            // PurrNet registers the scene on sceneLoaded and removes it when an unload is submitted.
            if (!net.sceneModule.TryGetSceneState(world.scene, out var state)) return true;
            if (!state.scene.isLoaded) return false;
            double began = UnityEngine.Time.realtimeSinceStartupAsDouble;
            long stamp = RoomTiming.Start();
            var operation = net.sceneModule.UnloadSceneAsync(state.scene);
            RoomTiming.End(world.room, world.generation, world.game, "UnloadSubmit", stamp);
            if (operation == null) return false;
            if (RoomTiming.SceneEvent != null)
                operation.completed += _ => RoomTiming.SceneEvent?.Invoke(world.room, world.generation, world.game,
                    "Unloaded", UnityEngine.Time.realtimeSinceStartupAsDouble - began);
            return true;
        }

        // PurrNet unloads the scenes when the transport stops.
        public void OnServerStopped()
        {
            pendingUnloads.Clear();
            waiting.Clear();
            loading.Clear();
        }
    }
}
