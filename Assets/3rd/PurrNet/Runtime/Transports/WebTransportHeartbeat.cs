using System;
using UnityEngine;

namespace PurrNet.Transports
{
    [DontPack]
    internal struct WebTransportHeartbeat
    {
        // SimpleWeb has no ping/pong frames. Both endpoints use the same send clock.
        private const byte Marker = 0xFF;
        public static readonly ArraySegment<byte> packet = new(new byte[] { Marker });

        private float _lastSent;
        private float _lastClientReceive;
        private DisconnectReason? _clientClose;

        public static bool IsHeartbeat(ArraySegment<byte> data) =>
            data.Count == 1 && data.Array[data.Offset] == Marker;

        public bool TryBeginHeartbeat(float timeout)
        {
            if (timeout <= 0f) return false;
            float now = Time.realtimeSinceStartup;
            if (now - _lastSent < timeout / 3f) return false;
            _lastSent = now;
            return true;
        }

        // Replacing the client must not restart the server's heartbeat interval.
        public void BeginClient() => _clientClose = null;

        public void ClientConnected()
        {
            _lastClientReceive = Time.realtimeSinceStartup;
            if (_clientClose == DisconnectReason.Timeout)
                _clientClose = null;
        }

        public bool AcceptClientPayload(ArraySegment<byte> data)
        {
            _lastClientReceive = Time.realtimeSinceStartup;
            return !IsHeartbeat(data);
        }

        public bool CanSendFromClient(ConnectionState state) =>
            state == ConnectionState.Connected && _clientClose != DisconnectReason.ClientRequest;

        public bool TryTimeOutClient(ConnectionState state, float timeout)
        {
            if (timeout <= 0f || !CanSendFromClient(state)) return false;
            if (Time.realtimeSinceStartup - _lastClientReceive <= timeout) return false;
            _clientClose = DisconnectReason.Timeout;
            return true;
        }

        public void RecordSocketTimeout()
        {
            if (_clientClose != DisconnectReason.ClientRequest)
                _clientClose = DisconnectReason.Timeout;
        }

        public void RequestClientDisconnect() => _clientClose = DisconnectReason.ClientRequest;

        public DisconnectReason ConsumeDisconnectReason()
        {
            // Only timeouts are consumed. An explicit close blocks sends and late
            // socket errors until a new client is constructed.
            if (_clientClose != DisconnectReason.Timeout)
                return DisconnectReason.ClientRequest;

            _clientClose = null;
            return DisconnectReason.Timeout;
        }
    }
}
