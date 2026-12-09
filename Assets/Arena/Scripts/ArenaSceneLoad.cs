using System.Collections.Generic;
using System.Linq;
using PurrNet;
using PurrNet.Modules;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    // One private scene and its outstanding invitations, for either the live or staged round.
    sealed class ArenaSceneLoad
    {
        const double TimeoutSeconds = 30;
        readonly double serverDeadline;
        readonly Dictionary<PlayerID, double> pending = new Dictionary<PlayerID, double>();
        public readonly SceneID scene;
        public ArenaMap map { get; private set; }
        public bool Ready => map && pending.Count == 0;

        public ArenaSceneLoad(SceneID scene)
        {
            this.scene = scene;
            serverDeadline = Time.realtimeSinceStartupAsDouble + TimeoutSeconds;
        }

        public bool Expired(double now)
        {
            if (!map)
                return now >= serverDeadline;
            foreach (var deadline in pending.Values)
                if (now >= deadline)
                    return true;
            return false;
        }

        public bool TryBind(NetworkManager net)
        {
            if (!net.sceneModule.TryGetSceneState(scene, out var state) || !state.scene.isLoaded)
                return false;
            var candidate = state.scene.GetRootGameObjects().Select(root => root.GetComponent<ArenaMap>())
                                 .FirstOrDefault(m => m);
            if (!candidate || !candidate.match || !candidate.match.predictionManager || candidate.motors == null ||
                candidate.motors.Length != 2 || candidate.motors.Any(m => !m || !m.predictionManager))
                return false;
            map = candidate;
            return true;
        }

        public void Invite(NetworkManager net, PlayerID player)
        {
            pending.Add(player, Time.realtimeSinceStartupAsDouble + TimeoutSeconds);
            net.scenePlayersModule.AddPlayerToScene(player, scene);
        }

        public void Confirm(SceneID loadedScene, PlayerID player)
        {
            if (scene.Equals(loadedScene))
                pending.Remove(player);
        }

        public void Leave(NetworkManager net, PlayerID player, bool disconnected)
        {
            pending.Remove(player);
            if (map && !disconnected)
                net.scenePlayersModule.RemovePlayerFromScene(player, scene);
        }
    }
}
