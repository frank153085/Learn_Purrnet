using System;
using System.Collections.Generic;
using PurrNet;

namespace LearnPurrnet.Arena
{
    // Coalesce membership and phase changes within a tick before sending one shared snapshot.
    sealed class ArenaLobbyDirectory
    {
        readonly List<PlayerID> browsers = new List<PlayerID>();
        readonly List<PlayerID> requested = new List<PlayerID>();
        readonly Func<RoomListing[]> build;
        RoomListing[] snapshot = Array.Empty<RoomListing>();
        bool dirty = true;

        public ArenaLobbyDirectory(Func<RoomListing[]> build) => this.build = build;
        public void Changed() => dirty = true;

        public void Browse(PlayerID player)
        {
            if (!browsers.Contains(player))
                browsers.Add(player);
            if (!requested.Contains(player))
                requested.Add(player);
        }

        public void Clear()
        {
            browsers.Clear();
            requested.Clear();
            snapshot = Array.Empty<RoomListing>();
            dirty = true;
        }

        public void Remove(PlayerID player)
        {
            browsers.Remove(player);
            requested.Remove(player);
        }

        public void Flush(NetworkManager net)
        {
            var recipients = dirty ? browsers : requested;
            if (recipients.Count == 0)
                return;
            if (dirty)
                snapshot = build();
            net.Send(recipients, new LobbyDirectorySnapshot { rooms = snapshot });
            dirty = false;
            requested.Clear();
        }
    }
}
