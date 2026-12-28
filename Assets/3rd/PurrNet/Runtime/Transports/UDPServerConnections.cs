using System.Collections.Generic;
using System.Runtime.CompilerServices;
using LiteNetLib;

namespace PurrNet.Transports
{
    [DontPack]
    internal struct UDPServerConnections
    {
        // NetPeer inherits endpoint equality. A reconnect to the same address is a new session.
        private sealed class PeerComparer : IEqualityComparer<NetPeer>
        {
            public bool Equals(NetPeer x, NetPeer y) => ReferenceEquals(x, y);
            public int GetHashCode(NetPeer peer) => RuntimeHelpers.GetHashCode(peer);
        }

        private List<Connection> _connections;
        private Dictionary<Connection, PeerInfo> _peers;
        private Dictionary<NetPeer, Connection> _peerToConnection;
        private Dictionary<Connection, NetPeer> _connectionToPeer;
        private int _nextConnectionId;

        public static UDPServerConnections Create() => new UDPServerConnections
        {
            _connections = new(),
            _peers = new(),
            _peerToConnection = new(new PeerComparer()),
            _connectionToPeer = new(),
            _nextConnectionId = 1
        };

        public readonly IReadOnlyList<Connection> connections => _connections;
        public readonly IReadOnlyDictionary<Connection, PeerInfo> peers => _peers;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool TryGetPeer(Connection connection, out NetPeer peer) =>
            _connectionToPeer.TryGetValue(connection, out peer);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public readonly bool TryGetConnection(NetPeer peer, out Connection connection) =>
            _peerToConnection.TryGetValue(peer, out connection);

        public Connection Add(NetPeer peer)
        {
            var connection = new Connection(_nextConnectionId++);
            _peerToConnection[peer] = connection;
            _connectionToPeer[connection] = peer;
            _peers[connection] = PeerInfo.Generate(peer);
            _connections.Add(connection);
            return connection;
        }

        public bool TryRemove(NetPeer peer, out Connection connection)
        {
            if (!_peerToConnection.TryGetValue(peer, out connection))
                return false;

            for (int i = 0; i < _connections.Count; i++)
            {
                if (_connections[i] != connection)
                    continue;

                _peers.Remove(connection);
                _connectionToPeer.Remove(connection);
                _peerToConnection.Remove(peer);
                _connections.RemoveAt(i);
                break;
            }
            return true;
        }

        public void Clear()
        {
            // Callers can retain the public views across a stop and subsequent listen.
            _peerToConnection.Clear();
            _connectionToPeer.Clear();
            _peers.Clear();
            _connections.Clear();
            _nextConnectionId = 1;
        }
    }
}
