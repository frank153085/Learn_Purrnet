using System;
using System.Collections.Generic;
using PurrNet;

namespace LearnPurrnet.Arena
{
    public interface IRoomCommand
    {
        int Room { get; }
        int Generation { get; }
    }

    internal sealed class RoomCommandRouter
    {
        readonly NetworkManager network;
        readonly Func<PlayerID, RoundContext> membership;
        readonly Dictionary<Type, object> routes = new();

        internal RoomCommandRouter(NetworkManager network, Func<PlayerID, RoundContext> membership)
        {
            this.network = network;
            this.membership = membership;
        }

        internal void Bind<T>(RoundContext round, Action<int, PlayerID, T> handler) where T : IRoomCommand, new()
        {
            if (!routes.TryGetValue(typeof(T), out var entry))
            {
                var route = new Route<T>(this);
                routes.Add(typeof(T), route);
                network.Subscribe<T>(route.Receive, true);
                entry = route;
            }
            var typed = (Route<T>)entry;
            typed.handlers.Add(round, handler);
            round.Closing += () =>
            {
                typed.handlers.Remove(round);
                if (typed.handlers.Count != 0) return;
                network.Unsubscribe<T>(typed.Receive, true);
                routes.Remove(typeof(T));
            };
        }

        sealed class Route<T> where T : IRoomCommand, new()
        {
            readonly RoomCommandRouter router;
            internal readonly Dictionary<RoundContext, Action<int, PlayerID, T>> handlers = new();
            internal Route(RoomCommandRouter router) => this.router = router;

            internal void Receive(PlayerID sender, T command, bool server)
            {
                var round = router.membership(sender);
                if (round == null || !round.Active || round.Failure != null ||
                    round.room != command.Room || round.generation != command.Generation ||
                    !handlers.TryGetValue(round, out var handler)) return;
                int slot = round.seats.Find(sender);
                if (slot < 0) return;
                try { handler(slot, sender, command); }
                catch (Exception error) { round.ReportFailure(error); }
            }
        }
    }
}
