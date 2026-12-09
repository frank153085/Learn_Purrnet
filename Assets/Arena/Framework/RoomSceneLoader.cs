using System.Collections.Generic;
using PurrNet;
using PurrNet.Modules;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    sealed class RoomSceneLoader
    {
        readonly NetworkManager net;
        readonly List<ArenaSceneLoad> pendingUnloads = new List<ArenaSceneLoad>();

        public RoomSceneLoader(NetworkManager net) => this.net = net;

        public ArenaSceneLoad Load(RoomGame game, int room, int generation)
        {
            int index = SceneUtility.GetBuildIndexByScenePath(game.scenePath);
            if (index < 0) return null;
            var settings = new PurrSceneSettings { isPublic = false, mode = LoadSceneMode.Additive, physicsMode = game.physics };
            double began = UnityEngine.Time.realtimeSinceStartupAsDouble;
            long stamp = RoomTiming.Start();
            var operation = net.sceneModule.LoadSceneAsync(index, settings);
            RoomTiming.End(room, generation, game.id, "LoadSubmit", stamp);
            if (operation == null) return null;
            var world = new ArenaSceneLoad(net.sceneModule.lastSceneId, room, generation, game.id, began);
            if (RoomTiming.SceneEvent != null)
            {
                RoomTiming.SceneEvent(room, generation, game.id, "LoadBegin", 0);
                operation.completed += _ => RoomTiming.SceneEvent?.Invoke(room, generation, game.id, "Loaded", world.AgeSeconds);
            }
            return world;
        }

        public void Retire(ArenaSceneLoad world)
        {
            world.Round?.Dispose();
            pendingUnloads.Add(world);
        }

        public void Flush()
        {
            for (int i = pendingUnloads.Count - 1; i >= 0; i--)
            {
                var scene = pendingUnloads[i].scene;
                if (!net.sceneModule.TryGetSceneState(scene, out var state) || !state.scene.isLoaded) continue;
                var world = pendingUnloads[i];
                double began = UnityEngine.Time.realtimeSinceStartupAsDouble;
                long stamp = RoomTiming.Start();
                var operation = net.sceneModule.UnloadSceneAsync(state.scene);
                RoomTiming.End(world.room, world.generation, world.game, "UnloadSubmit", stamp);
                if (operation != null && RoomTiming.SceneEvent != null)
                    operation.completed += _ => RoomTiming.SceneEvent?.Invoke(world.room, world.generation, world.game,
                        "Unloaded", UnityEngine.Time.realtimeSinceStartupAsDouble - began);
                pendingUnloads.RemoveAt(i);
            }
        }

        // PurrNet unloads the scenes when the transport stops.
        public void OnServerStopped() => pendingUnloads.Clear();
    }
}
