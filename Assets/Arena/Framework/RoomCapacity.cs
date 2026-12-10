using System;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    [Serializable]
    public sealed class RoomCapacity
    {
        [SerializeField, Min(1)] int maxRooms = 8;
        [SerializeField, Min(1)] int simultaneousLoads = 4;
        [SerializeField, Min(0)] int lobbyReserve = 4;
        public int Connections { get; private set; }
        public int Rooms => maxRooms;
        public int Loads => simultaneousLoads;
        public int PlaySeats => Connections - lobbyReserve;

        public void Configure(int transportLimit, string[] args)
        {
            Connections = Read(args, "-arena-max-connections", transportLimit, 1);
            maxRooms = Read(args, "-arena-max-rooms", maxRooms, 1);
            simultaneousLoads = Read(args, "-arena-max-loads", simultaneousLoads, 1);
            lobbyReserve = Read(args, "-arena-lobby-reserve", lobbyReserve, 0);
            if (lobbyReserve >= Connections)
                throw new ArgumentException("Arena lobby reserve must be smaller than its connection limit.");
        }

        static int Read(string[] args, string name, int fallback, int minimum)
        {
            int index = Array.IndexOf(args, name);
            if (index < 0) return Math.Max(minimum, fallback);
            if (index + 1 < args.Length && int.TryParse(args[index + 1], out int value) && value >= minimum)
                return value;
            throw new ArgumentException($"Invalid {name}, expected an integer >= {minimum}.");
        }
    }
}
