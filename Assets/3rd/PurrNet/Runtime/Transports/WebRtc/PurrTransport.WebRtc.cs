using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using UnityEngine;

namespace PurrNet.Transports
{
    public partial class PurrTransport : ISerializationCallbackReceiver
    {
        [SerializeField, HideInInspector] private bool _useWebRtcP2P;
        [SerializeField, HideInInspector] private string _webRtcStunServer = "stun:stun.cloudflare.com:3478";

        /// <summary>Compatibility alias for <see cref="attemptDirectConnection"/>.</summary>
        public bool useWebRtcP2P
        {
            get => attemptDirectConnection;
            set => attemptDirectConnection = value;
        }

        void ISerializationCallbackReceiver.OnBeforeSerialize() => InitializeHostingMode();

        void ISerializationCallbackReceiver.OnAfterDeserialize()
        {
            // Both a stored choice and an absent pre-Consensus field are authoritative.
            _hasHostingMode = true;

            // Merge the former WebRTC opt-in into the existing serialized direct-connection setting.
            if (_useWebRtcP2P)
            {
                attemptDirectConnection = true;
                _useWebRtcP2P = false;
            }
        }

        public string webRtcStunServer
        {
            get => _webRtcStunServer;
            set => _webRtcStunServer = value;
        }

        private bool webRtcP2PAvailable => attemptDirectConnection && !_isPipeMode && !isPinging &&
            (PurrWebClient.supportsPeerConnections || PurrWebRtcPeerProvider.nativeFactory != null);

        private WebRtcSessions _webRtc;
        private WebRtcSessions webRtc => _webRtc ??= new WebRtcSessions(this);

        public SessionLink GetSessionLink(Connection connection)
        {
            if (!_connections.Contains(connection))
                return SessionLink.None;
            return webRtc.IsDirect(connection.connectionId) || _hostNat.IsDirect(connection.connectionId)
                ? SessionLink.P2P : SessionLink.Relay;
        }

        public ConnectionProtocol GetConnectionProtocol(Connection connection) =>
            webRtc.IsDirect(connection.connectionId) ? ConnectionProtocol.WebRTC : hostConnectionProtocol;

        [Serializable]
        private sealed class WebRtcSignal
        {
            public string type;
            public string token;
            public int clientId;
            public string signal;
            public bool direct;
        }

        [Serializable]
        private sealed class WebRtcIceServer
        {
            public string urls;
        }

        // Owns both sides of direct negotiation and the data that arrives before a join is announced.
        internal sealed class WebRtcSessions
        {
            private readonly PurrTransport _owner;
            private const int MaxWebRtcSignalBytes = 48 * 1024;
            private readonly Dictionary<int, Session> _clients = new();
            private readonly HashSet<int> _rejected = new();
            private readonly List<Session> _pollList = new();
            private readonly WebRtcHostInbox _peerInbox = new();
            private readonly WebRtcHostInbox _clientInbox = new();
            private readonly WebRtcHostInbox _relayInbox = new();
            private Session _host;

            public WebRtcSessions(PurrTransport owner) => _owner = owner;

            private sealed class Session
            {
                public int clientId;
                public string token;
                public IPurrWebRtcPeer peer;
                public bool asServer;
                public bool decided;
                public bool direct;
                public bool failed;
                public float deadline;
            }

            public bool hasHost => _host != null;
            public bool clientPending => _host is { decided: false };
            public bool IsRejected(int clientId) => _rejected.Contains(clientId);
            public bool clientDirect => _host is { decided: true, direct: true };

            public bool IsDirect(int clientId) =>
                _clients.TryGetValue(clientId, out var session) && session.decided && session.direct;

            private Session FindSession(int clientId, bool asServer)
            {
                if (!asServer) return _host;
                return _clients.TryGetValue(clientId, out var peer) ? peer : null;
            }

            public int directCount
            {
                get
                {
                    int count = 0;
                    foreach (var connection in _owner._connections)
                        if (IsDirect(connection.connectionId))
                            ++count;
                    return count;
                }
            }

            // Once the relay commits to a direct link, failure must not resend through the relay.
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool TrySend(Connection target, ByteData data, Channel method, bool asServer)
            {
                var session = FindSession(target.connectionId, asServer);
                if (session is not { decided: true, direct: true })
                    return false;

                if (!session.peer.isConnected)
                    Fail(session);
                else
                {
                    session.peer.Send(data.segment, (byte)UDPTransport.ToDeliveryMethod(method));
                    _owner.RaiseDataSent(target, data, asServer);
                }
                return true;
            }

            public void HandleSignal(ArraySegment<byte> data, bool asServer)
            {
                if (data.Count <= 1 || data.Count - 1 > MaxWebRtcSignalBytes)
                    return;
                WebRtcSignal message;
                try
                {
                    message = JsonUtility.FromJson<WebRtcSignal>(Encoding.UTF8.GetString(data.Array, data.Offset + 1, data.Count - 1));
                }
                catch (ArgumentException)
                {
                    return;
                }
                if (message == null || string.IsNullOrEmpty(message.token) || message.token.Length > 64 || message.clientId < 0)
                    return;

                if (message.type == "introduce")
                {
                    Begin(message, asServer);
                    return;
                }

                var session = FindSession(message.clientId, asServer);
                if (session == null || session.token != message.token || session.clientId != message.clientId || session.decided)
                    return;

                if (message.type == "signal" && !session.failed && message.signal != null &&
                    Encoding.UTF8.GetByteCount(message.signal) <= 32 * 1024)
                {
                    try { session.peer.ReceiveSignal(message.signal); }
                    catch (Exception) { Fail(session); }
                }
                else if (message.type == "commit")
                {
                    session.decided = true;
                    session.direct = message.direct;
                    if (!message.direct)
                        Remove(session);
                    else if (session.failed || session.peer?.isConnected != true)
                        Fail(session);
                }
            }

            private void Begin(WebRtcSignal message, bool asServer)
            {
                if (asServer ? _clients.ContainsKey(message.clientId) : _host != null)
                    return;
                if (!_owner.webRtcP2PAvailable || (asServer && (_clients.Count >= 1024 ||
                    _owner._connections.Contains(new Connection(message.clientId)))))
                {
                    SendControl(message, asServer, "failed");
                    return;
                }

                var session = new Session
                {
                    clientId = message.clientId, token = message.token, asServer = asServer,
                    deadline = Time.realtimeSinceStartup + 15f
                };
                if (asServer)
                    _clients.Add(session.clientId, session);
                else
                {
                    _host = session;
                    _clientInbox.Clear();
                }

                try
                {
                    session.peer = PurrWebClient.supportsPeerConnections
                        ? PurrWebClient.Create(ushort.MaxValue, 5000, _owner._tcpConfig)
                        : PurrWebRtcPeerProvider.nativeFactory?.Invoke();
                    if (session.peer == null)
                    {
                        Fail(session);
                        return;
                    }
                    session.peer.onSignal += signal =>
                    {
                        if (IsCurrent(session) && !session.decided && !session.failed)
                            SendControl(session, "signal", signal);
                    };
                    session.peer.onConnect += () =>
                    {
                        if (IsCurrent(session) && !session.decided && !session.failed)
                            SendControl(session, "ready");
                    };
                    session.peer.onDisconnect += () => Fail(session);
                    session.peer.onError += _ => Fail(session);
                    session.peer.onData += data => Receive(session, data);
                    var iceServers = string.IsNullOrWhiteSpace(_owner._webRtcStunServer) ? "[]"
                        : "[" + JsonUtility.ToJson(new WebRtcIceServer { urls = _owner._webRtcStunServer }) + "]";
                    session.peer.ConnectPeer(!asServer, iceServers);
                }
                catch (Exception)
                {
                    Fail(session);
                }
            }

            private bool IsCurrent(Session session) => session.asServer
                ? _clients.TryGetValue(session.clientId, out var current) && ReferenceEquals(current, session)
                : ReferenceEquals(_host, session);

            private void SendControl(Session session, string type, string signal = null) =>
                SendControl(new WebRtcSignal
                {
                    token = session.token, clientId = session.clientId, signal = signal
                }, session.asServer, type);

            private void SendControl(WebRtcSignal message, bool asServer, string type)
            {
                message.type = type;
                var json = Encoding.UTF8.GetBytes(JsonUtility.ToJson(message));
                if (json.Length > MaxWebRtcSignalBytes)
                    return;
                var frame = new byte[json.Length + 1];
                frame[0] = asServer ? (byte)HOST_PACKET_TYPE.WEBRTC_SIGNAL : byte.MaxValue;
                Buffer.BlockCopy(json, 0, frame, 1, json.Length);
                if (_owner._isUsingUDP)
                    (asServer ? _owner._hostChannel.relayPeer : _owner._clientChannel.relayPeer)?.Send(frame, LiteNetLib.DeliveryMethod.ReliableOrdered);
                else
                    (asServer ? _owner._hostChannel.web : _owner._clientChannel.web)?.Send(new ArraySegment<byte>(frame), 2);
            }

            private void Fail(Session session)
            {
                if (!IsCurrent(session))
                    return;
                if (session.decided)
                {
                    if (session.direct)
                    {
                        if (session.asServer)
                        {
                            var conn = new Connection(session.clientId);
                            if (_owner._connections.Remove(conn))
                                _owner.onDisconnected?.Invoke(conn, DisconnectReason.Timeout, true);
                            _owner.CloseConnection(new Connection(session.clientId));
                        }
                        else
                            _owner.Disconnect();
                    }
                    return;
                }
                if (session.failed)
                    return;
                session.failed = true;
                session.peer?.Disconnect();
                SendControl(session, "failed");
            }

            private void Remove(Session session)
            {
                if (!IsCurrent(session))
                    return;
                if (session.asServer)
                {
                    _clients.Remove(session.clientId);
                    _peerInbox.MarkDisconnected(session.clientId);
                }
                else
                {
                    _host = null;
                    _clientInbox.Clear();
                }
                session.peer?.Disconnect();
            }

            public void Reject(int clientId)
            {
                if (_clients.ContainsKey(clientId))
                    _rejected.Add(clientId);
                RemoveClient(clientId);
            }

            public void ClientLeft(int clientId)
            {
                if (_owner.hostUsesWebRtc || IsDirect(clientId))
                    _relayInbox.MarkDisconnected(clientId);
                RemoveClient(clientId);
                _rejected.Remove(clientId);
            }

            public bool TryQueueRelayData(int clientId, ArraySegment<byte> payload, byte delivery)
                => _relayInbox.TryQueue(clientId, payload, delivery) != WebRtcHostInbox.QueueResult.Overflow;

            public void ClearRelayInbox() => _relayInbox.Clear();

            private void RemoveClient(int clientId)
            {
                if (_clients.TryGetValue(clientId, out var session))
                    Remove(session);
            }

            public void Clear(bool asServer)
            {
                if (asServer)
                {
                    var peers = new List<Session>(_clients.Values);
                    _clients.Clear();
                    _rejected.Clear();
                    _peerInbox.Clear();
                    foreach (var session in peers)
                        session.peer?.Disconnect();
                }
                else
                {
                    var session = _host;
                    _host = null;
                    _clientInbox.Clear();
                    session?.peer?.Disconnect();
                }
            }

            private void Receive(Session session, ArraySegment<byte> data)
            {
                if (!IsCurrent(session) || session.failed)
                    return;
                var conn = new Connection(session.asServer ? session.clientId : 0);
                bool connected = session.asServer ? _owner._connections.Contains(conn) : _owner.clientState == ConnectionState.Connected;
                if (!session.decided || !connected)
                {
                    var inbox = session.asServer ? _peerInbox : _clientInbox;
                    if (inbox.TryQueue(conn.connectionId, data, session.peer.receivedDeliveryMethod) == WebRtcHostInbox.QueueResult.Overflow)
                        Fail(session);
                    return;
                }
                if (session.direct)
                    _owner.RaiseDataReceived(conn, new ByteData(data), session.asServer);
            }

            public void DeliverPendingClientData()
            {
                var pending = _clientInbox.MarkConnected(0);
                if (pending == null)
                    return;
                foreach (var data in pending)
                {
                    if (_owner.clientState != ConnectionState.Connected || !clientDirect)
                        break;
                    _owner.RaiseDataReceived(new Connection(0), new ByteData(data), false);
                }
            }

            public List<ArraySegment<byte>> TakePendingHostData(int clientId) =>
                IsDirect(clientId) ? _peerInbox.MarkConnected(clientId)
                    : _owner.hostUsesWebRtc ? _relayInbox.MarkConnected(clientId) : null;

            public void Poll()
            {
                _pollList.Clear();
                _pollList.AddRange(_clients.Values);
                if (_host != null)
                    _pollList.Add(_host);
                foreach (var session in _pollList)
                {
                    if (!IsCurrent(session))
                        continue;
                    session.peer?.ProcessMessageQueue();
                    if (!IsCurrent(session) || session.decided || Time.realtimeSinceStartup < session.deadline)
                        continue;
                    // A missing relay decision cannot safely become a unilateral route change.
                    if (session.asServer)
                        _owner.CloseConnection(new Connection(session.clientId));
                    else
                        _owner.Disconnect();
                }
            }
        }
    }
}
