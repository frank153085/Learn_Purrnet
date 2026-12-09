using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    public interface IRoomGame
    {
        string Status { get; }
        void Begin(RoundContext round);
        bool ReturnToWaitingOnLeave(int vacantSlot);
    }

    public sealed class RoomGame
    {
        public readonly ushort id;
        public readonly string name, scenePath;
        public readonly int capacity, minimum;
        public readonly LocalPhysicsMode physics;
        public readonly Func<Scene, IRoomGame> bind;
        public string SceneName => Path.GetFileNameWithoutExtension(scenePath);

        public RoomGame(ushort id, string name, string scenePath, int capacity, int minimum,
                        LocalPhysicsMode physics, Func<Scene, IRoomGame> bind)
        {
            if (id == 0 || minimum < 1 || minimum > capacity) throw new ArgumentOutOfRangeException();
            this.id = id;
            this.name = name;
            this.scenePath = scenePath;
            this.capacity = capacity;
            this.minimum = minimum;
            this.physics = physics;
            this.bind = bind ?? throw new ArgumentNullException(nameof(bind));
        }
    }

    public interface IRoomView { void Hide(); }

    public sealed class GameRegistry
    {
        readonly Dictionary<ushort, RoomGame> games = new Dictionary<ushort, RoomGame>();
        public IEnumerable<RoomGame> Games => games.Values;
        public void Add(RoomGame game) => games.Add(game.id, game);
        public bool TryGet(ushort id, out RoomGame game) => games.TryGetValue(id, out game);
    }
}
