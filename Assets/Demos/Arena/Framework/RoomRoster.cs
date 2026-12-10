using System;
using PurrNet;

namespace LearnPurrnet.Arena
{
    public sealed class RoomRoster
    {
        readonly PlayerID?[] players;
        readonly bool[] ready;
        public int Capacity => players.Length;
        public int Count { get; private set; }
        public PlayerID? this[int slot] => players[slot];

        internal RoomRoster(int capacity)
        {
            players = new PlayerID?[capacity];
            ready = new bool[capacity];
        }
        internal int Add(PlayerID player)
        {
            int slot = Array.IndexOf(players, null);
            players[slot] = player;
            Count++;
            return slot;
        }
        public int Find(PlayerID player) => Array.IndexOf(players, (PlayerID?)player);
        internal void Remove(int slot)
        {
            players[slot] = null;
            ready[slot] = false;
            Count--;
        }
        internal bool IsReady(int slot) => ready[slot];
        internal void Ready(int slot) => ready[slot] = true;
        internal void ResetReady() => Array.Clear(ready, 0, ready.Length);
        internal bool CanStart(int minimum)
        {
            if (Count < minimum) return false;
            for (int i = 0; i < Capacity; i++)
                if (players[i].HasValue && !ready[i]) return false;
            return true;
        }
        internal PlayerID FirstPlayer()
        {
            foreach (var p in players)
                if (p.HasValue) return p.Value;
            throw new InvalidOperationException("Room has no members");
        }
    }
}
