using System;
using System.Collections.Generic;
using PurrNet;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    // Created only after the server commits a round. Retiring it invalidates queued callbacks.
    public sealed class RoundContext : IDisposable
    {
        public readonly NetworkManager network;
        public readonly RoomRoster seats;
        public readonly int room, generation;
        readonly List<(double due, Action work)> pending = new List<(double, Action)>();
        public event Action Closing;
        public bool Active { get; private set; } = true;
        public Exception Failure { get; private set; }
        public void ReportFailure(Exception error)
        {
            if (Active) Failure ??= error;
        }

        readonly RoomCommandRouter commands;

        internal RoundContext(NetworkManager network, RoomCommandRouter commands, RoomRoster seats, int room, int generation)
        {
            this.network = network;
            this.commands = commands;
            this.seats = seats;
            this.room = room;
            this.generation = generation;
        }

        public static int ActiveCommandHandlers { get; private set; }
        public void Listen<T>(Action<int, PlayerID, T> handler) where T : IRoomCommand, new()
        {
            if (!Active) throw new ObjectDisposedException(nameof(RoundContext));
            commands.Bind(this, handler);
            ActiveCommandHandlers++;
            Closing += () => ActiveCommandHandlers--;
        }

        public void Schedule(double seconds, Action action)
        {
            if (Active && Failure == null) pending.Add((Time.realtimeSinceStartupAsDouble + seconds, action));
        }

        internal void Tick(double now)
        {
            int count = pending.Count;
            for (int i = 0; Active && Failure == null && i < count;)
            {
                var entry = pending[i];
                if (entry.due > now) { i++; continue; }
                pending.RemoveAt(i);
                count--;
                if (Active) entry.work();
            }
        }

        public void Dispose()
        {
            if (!Active) return;
            Active = false;
            pending.Clear();
            var callbacks = Closing;
            Closing = null;
            if (callbacks == null) return;
            foreach (Action cleanup in callbacks.GetInvocationList())
            {
                try { cleanup(); }
                catch (Exception error)
                {
                    Debug.LogError($"Arena cleanup failed room={room} generation={generation}: {error}");
                }
            }
        }
    }
}
