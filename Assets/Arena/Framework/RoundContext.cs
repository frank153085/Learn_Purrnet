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

        internal RoundContext(NetworkManager network, RoomRoster seats, int room, int generation)
        {
            this.network = network;
            this.seats = seats;
            this.room = room;
            this.generation = generation;
        }

        public static int ActiveNetworkSubscriptions { get; private set; }
        public void Subscribe<T>(PlayerBroadcastDelegate<T> handler) where T : new()
        {
            if (!Active) throw new ObjectDisposedException(nameof(RoundContext));
            network.Subscribe(handler, true);
            ActiveNetworkSubscriptions++;
            Closing += () => { network.Unsubscribe(handler, true); ActiveNetworkSubscriptions--; };
        }

        public void Schedule(double seconds, Action action)
        {
            if (Active) pending.Add((Time.realtimeSinceStartupAsDouble + seconds, action));
        }

        internal void Tick(double now)
        {
            int count = pending.Count;
            for (int i = 0; Active && i < count;)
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
            Closing?.Invoke();
            Closing = null;
        }
    }
}
