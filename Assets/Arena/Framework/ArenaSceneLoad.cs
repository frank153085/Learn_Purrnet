using System.Collections.Generic;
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
        public IRoomGame Game { get; private set; }
        public RoundContext Round { get; private set; }
        public void Begin(RoundContext round) { Round = round; Game.Begin(round); }
        public string LoadState(PlayerID? player) => !player.HasValue ? "" : Game == null ? "loading map" : pending.ContainsKey(player.Value) ? "loading client" : "loaded";
        public bool Ready => Game != null && pending.Count == 0;

        public readonly int room, generation;
        public readonly ushort game;
        readonly double began;
        public double AgeSeconds => Time.realtimeSinceStartupAsDouble - began;

        public ArenaSceneLoad(SceneID scene, int room, int generation, ushort game, double began)
        {
            this.scene = scene;
            this.room = room;
            this.generation = generation;
            this.game = game;
            this.began = began;
            serverDeadline = Time.realtimeSinceStartupAsDouble + TimeoutSeconds;
        }

        public bool Expired(double now)
        {
            if (Game == null)
                return now >= serverDeadline;
            foreach (var deadline in pending.Values)
                if (now >= deadline)
                    return true;
            return false;
        }

        public bool TryBind(NetworkManager net, RoomGame definition)
        {
            if (!net.sceneModule.TryGetSceneState(scene, out var state) || !state.scene.isLoaded)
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
