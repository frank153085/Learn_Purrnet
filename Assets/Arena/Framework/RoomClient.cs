using System;
using PurrNet;

namespace LearnPurrnet.Arena
{
    public sealed class RoomClient : IDisposable
    {
        readonly NetworkManager net;
        public RoomMembership Membership { get; private set; }
        public RoomListing[] Listings { get; private set; } = Array.Empty<RoomListing>();
        public event Action<RoomMembership, RoomMembership> Changed;

        public RoomClient(NetworkManager net)
        {
            this.net = net;
            net.Subscribe<RoomMembership>(OnMembership, false);
            net.Subscribe<LobbyDirectorySnapshot>(OnDirectory, false);
        }
        public void Send(RoomAction action, int room = 0, ushort game = 0) =>
            net.SendToServer(new RoomRequest { action = action, room = room, game = game, generation = Membership.generation });
        public void Clear()
        {
            Membership = default;
            Listings = Array.Empty<RoomListing>();
        }
        void OnDirectory(PlayerID sender, LobbyDirectorySnapshot snapshot, bool server)
        {
            if (Membership.room == 0) Listings = snapshot.rooms ?? Array.Empty<RoomListing>();
        }
        void OnMembership(PlayerID sender, RoomMembership next, bool server)
        {
            var previous = Membership;
            Membership = next;
            if (next.room != 0) Listings = Array.Empty<RoomListing>();
            Changed?.Invoke(previous, next);
        }
        public void Dispose()
        {
            net.Unsubscribe<RoomMembership>(OnMembership, false);
            net.Unsubscribe<LobbyDirectorySnapshot>(OnDirectory, false);
        }
    }
}
