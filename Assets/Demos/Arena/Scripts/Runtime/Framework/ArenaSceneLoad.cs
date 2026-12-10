using System.Collections.Generic;
using PurrNet;
using PurrNet.Modules;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    // One private scene and its outstanding invitations, for either the live or staged round.
    sealed class ArenaSceneLoad
    {
        const double TimeoutSeconds = 30;
        double serverDeadline;
        readonly Dictionary<PlayerID, double> pending = new Dictionary<PlayerID, double>();
        public SceneID scene { get; private set; }
        public AsyncOperation Operation { get; private set; }
        public bool Failed { get; set; }
        public bool Retired { get; set; }
        public double RetryUnloadAfter { get; set; }
        public bool Queued => Operation == null && !Failed && !Retired;
        public readonly int buildIndex;
        public readonly LocalPhysicsMode physics;
        public IRoomGame Game { get; private set; }
        public RoundContext Round { get; private set; }
        public void Begin(RoundContext round) { Round = round; Game.Begin(round); }
        public string LoadState(PlayerID? player) => !player.HasValue ? "" : Queued ? "queued" : Game == null ? "loading map" : pending.ContainsKey(player.Value) ? "loading client" : "loaded";
        public bool Ready => Game != null && pending.Count == 0;

        public readonly int room, generation;
        public readonly ushort game;
        double began;
        public double AgeSeconds => Time.realtimeSinceStartupAsDouble - began;

        public ArenaSceneLoad(int buildIndex, int room, int generation, RoomGame definition)
        {
            this.buildIndex = buildIndex;
            physics = definition.physics;
            this.room = room;
            this.generation = generation;
            game = definition.id;
        }

        public void Submitted(SceneID id, AsyncOperation operation, double started)
        {
            scene = id;
            Operation = operation;
            began = started;
            serverDeadline = started + TimeoutSeconds;
        }

        public bool Expired(double now)
        {
            if (Failed) return true;
            if (Operation == null) return false;
            if (Game == null)
                return now >= serverDeadline;
            foreach (var deadline in pending.Values)
                if (now >= deadline)
                    return true;
            return false;
        }

        public bool TryBind(NetworkManager net, RoomGame definition)
        {
            if (Operation == null || !net.sceneModule.TryGetSceneState(scene, out var state) || !state.scene.isLoaded)
                return false;
            Game = definition.bind(state.scene);
            return Game != null;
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
            if (Game != null && !disconnected)
                net.scenePlayersModule.RemovePlayerFromScene(player, scene);
        }
    }
}
