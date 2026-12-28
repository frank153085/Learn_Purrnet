using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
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

        private bool webRtcP2PAvailable => attemptDirectConnection && !isPipeMode && !isPinging &&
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
            private bool _polling;
            private readonly WebRtcHostInbox _peerInbox = new();
            private readonly WebRtcHostInbox _clientInbox = new();
            private readonly WebRtcHostInbox _relayInbox = new();
            private Session _host;

            public WebRtcSessions(PurrTransport owner) => _owner = owner;

            private enum Decision : byte { Pending, Relay, Direct }

            public bool hasHost => _host != null;
            public bool clientPending => _host is { decision: Decision.Pending };
            public bool IsRejected(int clientId) => _rejected.Contains(clientId);
            public bool clientDirect => _host is { decision: Decision.Direct };

            public bool IsDirect(int clientId) =>
                _clients.TryGetValue(clientId, out var session) && session.decision == Decision.Direct;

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
                if (session is not { decision: Decision.Direct })
                    return false;

                if (!session.peer.isConnected)
                    session.Fail();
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

                FindSession(message.clientId, asServer)?.HandleSignal(message);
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

                var session = new Session(this, message, asServer);
                if (asServer)
                    _clients.Add(session.clientId, session);
                else
                {
                    _host = session;
                    _clientInbox.Clear();
                }

                session.Open();
            }

            private bool IsCurrent(Session session) => session.asServer
                ? _clients.TryGetValue(session.clientId, out var current) && ReferenceEquals(current, session)
                : ReferenceEquals(_host, session);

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

            private void DisconnectDirect(Session session)
            {
                if (session.asServer)
                {
                    var conn = new Connection(session.clientId);
                    if (_owner._connections.Remove(conn))
                        _owner.onDisconnected?.Invoke(conn, DisconnectReason.Timeout, true);
                    _owner.CloseConnection(conn);
                }
                else
                    _owner.Disconnect();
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
                session.Close();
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
                    _relayInbox.Clear();
                    ExceptionDispatchInfo failure = null;
                    foreach (var session in peers)
                    {
                        try { session.Close(); }
                        catch (Exception error) { failure ??= ExceptionDispatchInfo.Capture(error); }
                    }
                    failure?.Throw();
                }
                else
                {
                    var session = _host;
                    _host = null;
                    _clientInbox.Clear();
                    session?.Close();
                }
            }

            private void Receive(Session session, ArraySegment<byte> data)
            {
                if (!IsCurrent(session) || session.failed)
                    return;
                var conn = new Connection(session.asServer ? session.clientId : 0);
                bool connected = session.asServer ? _owner._connections.Contains(conn) : _owner.clientState == ConnectionState.Connected;
                if (session.decision == Decision.Pending || !connected)
                {
                    var inbox = session.asServer ? _peerInbox : _clientInbox;
                    if (inbox.TryQueue(conn.connectionId, data, session.peer.receivedDeliveryMethod) == WebRtcHostInbox.QueueResult.Overflow)
                        session.Fail();
                    return;
                }
                if (session.decision == Decision.Direct)
                    _owner.RaiseDataReceived(conn, new ByteData(data), session.asServer);
            }

            public void DeliverPendingClientData()
            {
                var host = _host;
                var pending = _clientInbox.MarkConnected(0);
                if (pending == null)
                    return;
                foreach (var data in pending)
                {
                    if (!ReferenceEquals(host, _host) || _owner.clientState != ConnectionState.Connected || !clientDirect)
                        break;
                    _owner.RaiseDataReceived(new Connection(0), new ByteData(data), false);
                }
            }

            public List<ArraySegment<byte>> TakePendingHostData(int clientId)
            {
                if (!IsDirect(clientId))
                    return _owner.hostUsesWebRtc ? _relayInbox.MarkConnected(clientId) : null;

                _relayInbox.MarkDisconnected(clientId);
                return _peerInbox.MarkConnected(clientId);
            }

            public void Poll()
            {
                if (_polling)
                    return;

                _polling = true;
                try { PollSessions(); }
                finally
                {
                    _pollList.Clear();
                    _polling = false;
                }
            }

            private void PollSessions()
            {
                _pollList.AddRange(_clients.Values);
                if (_host != null)
                    _pollList.Add(_host);
                foreach (var session in _pollList)
                {
                    if (!IsCurrent(session))
                        continue;
                    if (!session.failed)
                        session.peer?.ProcessMessageQueue();
                    if (!IsCurrent(session) || session.decision != Decision.Pending || Time.realtimeSinceStartup < session.deadline)
                        continue;
                    // A missing relay decision cannot safely become a unilateral route change.
                    if (session.asServer)
                        _owner.CloseConnection(new Connection(session.clientId));
                    else
                        _owner.Disconnect();
                }
            }

            // A peer can call back synchronously while opening or closing. Bind callbacks
            // to this session so late events can be checked against the current registration.
            private sealed class Session
            {
                private readonly WebRtcSessions _sessions;
                private readonly string _token;
                public readonly int clientId;
                public readonly bool asServer;
                public readonly float deadline;
                public IPurrWebRtcPeer peer { get; private set; }
                public Decision decision { get; private set; }
                public bool failed { get; private set; }

                public Session(WebRtcSessions sessions, WebRtcSignal introduction, bool asServer)
                {
                    _sessions = sessions;
                    clientId = introduction.clientId;
                    _token = introduction.token;
                    this.asServer = asServer;
                    deadline = Time.realtimeSinceStartup + 15f;
                }

                public void Open()
                {
                    var owner = _sessions._owner;
                    try
                    {
                        peer = PurrWebClient.supportsPeerConnections
                            ? PurrWebClient.Create(ushort.MaxValue, 5000, owner._tcpConfig)
                            : PurrWebRtcPeerProvider.nativeFactory?.Invoke();
                        if (peer == null)
                        {
                            Fail();
                            return;
                        }

                        peer.onSignal += OnSignal;
                        peer.onConnect += OnConnect;
                        peer.onDisconnect += Fail;
                        peer.onError += OnError;
                        peer.onData += OnData;
                        var iceServers = string.IsNullOrWhiteSpace(owner._webRtcStunServer) ? "[]"
                            : "[" + JsonUtility.ToJson(new WebRtcIceServer { urls = owner._webRtcStunServer }) + "]";
                        peer.ConnectPeer(!asServer, iceServers);
                    }
                    catch (Exception)
                    {
                        Fail();
                    }
                }

                private bool canSignal => _sessions.IsCurrent(this) && decision == Decision.Pending && !failed;

                public void Close()
                {
                    if (peer == null)
                        return;

                    peer.onSignal -= OnSignal;
                    peer.onConnect -= OnConnect;
                    peer.onDisconnect -= Fail;
                    peer.onError -= OnError;
                    peer.onData -= OnData;
                    peer.Disconnect();
                }

                private void OnSignal(string signal)
                {
                    if (canSignal)
                        SendControl("signal", signal);
                }

                private void OnConnect()
                {
                    if (canSignal)
                        SendControl("ready");
                }

                private void OnError(Exception error) => Fail();
                private void OnData(ArraySegment<byte> data) => _sessions.Receive(this, data);

                private void SendControl(string type, string signal = null) =>
                    _sessions.SendControl(new WebRtcSignal
                    {
                        token = _token, clientId = clientId, signal = signal
                    }, asServer, type);

                public void HandleSignal(WebRtcSignal message)
                {
                    if (_token != message.token || clientId != message.clientId || decision != Decision.Pending)
                        return;

                    if (message.type == "signal" && !failed && message.signal != null &&
                        Encoding.UTF8.GetByteCount(message.signal) <= 32 * 1024)
                    {
                        try { peer.ReceiveSignal(message.signal); }
                        catch (Exception) { Fail(); }
                    }
                    else if (message.type == "commit")
                    {
                        decision = message.direct ? Decision.Direct : Decision.Relay;
                        if (!message.direct)
                            _sessions.Remove(this);
                        else if (failed || peer?.isConnected != true)
                            Fail();
                    }
                }

                public void Fail()
                {
                    if (!_sessions.IsCurrent(this))
                        return;
                    if (decision == Decision.Direct)
                    {
                        _sessions.DisconnectDirect(this);
                        return;
                    }
                    if (decision == Decision.Relay || failed)
                        return;

                    // A local failure still waits for the relay's decision. Set the
                    // flag before Disconnect because it can synchronously call Fail.
                    failed = true;
                    try { Close(); }
                    finally
                    {
                        if (_sessions.IsCurrent(this))
                            SendControl("failed");
                    }
                }
            }
        }
    }
}
