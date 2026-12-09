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

        public ArenaSceneLoad Load(RoomGame game)
        {
            int index = SceneUtility.GetBuildIndexByScenePath(game.scenePath);
            if (index < 0) return null;
            var settings = new PurrSceneSettings { isPublic = false, mode = LoadSceneMode.Additive, physicsMode = game.physics };
            return net.sceneModule.LoadSceneAsync(index, settings) == null ? null : new ArenaSceneLoad(net.sceneModule.lastSceneId);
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
                net.sceneModule.UnloadSceneAsync(scene);
                pendingUnloads.RemoveAt(i);
            }
        }

        // PurrNet unloads the scenes when the transport stops.
        public void OnServerStopped() => pendingUnloads.Clear();
    }
}
