using System.Collections.Generic;
using PurrNet.Transports;

namespace PurrNet.Modules
{
    // One roster per PlayersManager. Bots and a promoted local player can have a
    // seat without a connection. Reconnect history outlives each individual seat.
    [DontPack]
    internal readonly struct PlayerConnectionIndex
    {
        private readonly List<PlayerID> _players;
        private readonly HashSet<PlayerID> _seen;
        private readonly Dictionary<Connection, PlayerID> _byConnection;
        private readonly Dictionary<PlayerID, Connection> _byPlayer;

        public PlayerConnectionIndex(int initialCapacity)
        {
            _players = new(initialCapacity);
            _seen = new(initialCapacity);
            _byConnection = new(initialCapacity);
            _byPlayer = new(initialCapacity);
        }

        public IReadOnlyList<PlayerID> players => _players;

        // Login notifications walk connections. Snapshots walk player mappings.
        // Keep the original dictionary orders and concrete, allocation-free enumerators.
        public Dictionary<Connection, PlayerID>.KeyCollection connections => _byConnection.Keys;
        public Dictionary<PlayerID, Connection>.Enumerator GetEnumerator() => _byPlayer.GetEnumerator();

        public bool Contains(PlayerID player) => _players.Contains(player);
        public bool HasConnection(PlayerID player) => _byPlayer.ContainsKey(player);

        public bool TryGetConnection(PlayerID player, out Connection connection) =>
            _byPlayer.TryGetValue(player, out connection);

        public bool TryGetPlayer(Connection connection, out PlayerID player) =>
            _byConnection.TryGetValue(connection, out player);

        public bool Matches(Connection connection, PlayerID player) =>
            _byConnection.TryGetValue(connection, out var current) && current == player;

        public bool Register(Connection connection, PlayerID player, out bool isReconnect)
        {
            if (_byConnection.ContainsKey(connection))
            {
                isReconnect = false;
                return false;
            }

            if (!_players.Contains(player))
                _players.Add(player);

            if (connection.isValid)
            {
                if (_byPlayer.TryGetValue(player, out var previous) && previous != connection)
                    _byConnection.Remove(previous);

                _byConnection[connection] = player;
                _byPlayer[player] = connection;
            }

            isReconnect = !_seen.Add(player);
            return true;
        }

        public void Remove(PlayerID player, Connection? disconnected)
        {
            // A transport disconnect identifies the exact connection. A removal by
            // player resolves its connection after the pre-leave callbacks have run.
            if (disconnected.HasValue)
                _byConnection.Remove(disconnected.Value);
            else if (_byPlayer.TryGetValue(player, out var current))
                _byConnection.Remove(current);

            _players.Remove(player);
            _byPlayer.Remove(player);
        }

        public bool DetachPromotedLocalPlayer(Connection connection, PlayerID player)
        {
            if (!Matches(connection, player))
                return false;

            _byConnection.Remove(connection);
            _byPlayer.Remove(player);
            return true;
        }

        // The old host's connection IDs cannot authenticate anyone on the new host.
        public void ClearPromotedConnectionIds() => _byConnection.Clear();
    }
}
