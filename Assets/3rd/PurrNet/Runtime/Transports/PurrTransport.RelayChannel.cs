using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiteNetLib;
using PurrNet.Logging;
using PurrNet.Packing;
using UnityEngine;

namespace PurrNet.Transports
{
    public partial class PurrTransport
    {
        // A listen host owns two independent sets of callbacks and sockets. Pipe mode uses the client set.
        internal sealed class RelayChannel
        {
            private readonly bool _asServer;
            private PurrTransport _owner;
            private bool _pipe;
            private bool _keepsHostView;

            public bool keepsHostView => _keepsHostView && state == ConnectionState.Connected;
            public ConnectionState state { get; private set; } = ConnectionState.Disconnected;
            public NetManager udp { get; private set; }
            public NetPeer relayPeer { get; private set; }
            public PurrWebClient web { get; private set; }

            public RelayChannel(bool asServer) => _asServer = asServer;

            public void SetState(PurrTransport owner, ConnectionState next)
            {
                if (state == next)
                    return;

                state = next;
                owner.onConnectionState?.Invoke(next, _asServer);
            }

            public void FinishDisconnect(PurrTransport owner)
            {
                try
                {
                    if (state is ConnectionState.Connecting or ConnectionState.Connected)
                        SetState(owner, ConnectionState.Disconnecting);
                }
                finally
                {
                    if (state == ConnectionState.Disconnecting)
                        SetState(owner, ConnectionState.Disconnected);
                }
            }

            public void CreateUdp(EventBasedNetListener listener, float timeout)
            {
                udp = new NetManager(listener)
                {
                    UnconnectedMessagesEnabled = true,
                    PingInterval = 900,
                    AutoRecycle = true,
                    EnableStatistics = false,
                    IPv6Enabled = false,
                    ReliableRepairs = true,
                    UseNativeSockets = true,
                    DisconnectTimeout = Mathf.RoundToInt(timeout * 1000)
                };
            }

            public void BindUdp(PurrTransport owner, EventBasedNetListener listener)
            {
                listener.NetworkReceiveEvent += ReceiveUdp;
                if (_asServer)
                {
                    listener.PeerConnectedEvent += owner.OnHostConnectedUDP;
                    listener.PeerDisconnectedEvent += owner.OnHostDisconnectedUDP;
                    listener.ConnectionRequestEvent += owner.OnServerConnectionRequestUDP;
                }
                else
                {
                    listener.PeerConnectedEvent += owner.OnClientOrPipeConnectedUDP;
                    listener.PeerDisconnectedEvent += owner.OnClientOrPipeDisconnectedUDP;
                }
            }

            public void BindNat(PurrTransport owner)
            {
                var listener = new EventBasedNatPunchListener();
                listener.NatIntroductionSuccess += _asServer ? owner.OnServerNatPunchSuccess : owner.OnClientNatPunchSuccess;
                udp.NatPunchModule.UnsyncedEvents = false;
                udp.NatPunchModule.Init(listener);
            }

            public void Open(PurrTransport owner, bool pipe = false)
            {
                _owner = owner;
                _pipe = pipe;
                web = PurrWebClient.Create(ushort.MaxValue, 5000, owner._tcpConfig);
                web.onConnect += Connected;
                web.onData += Receive;
                web.onDisconnect += Disconnected;
                web.onError += OnError;
            }

            public void Close()
            {
                if (web != null)
                {
                    web.onConnect -= Connected;
                    web.onData -= Receive;
                    web.onDisconnect -= Disconnected;
                    web.onError -= OnError;
                    web.Disconnect();
                }

                udp?.Stop();
                web = null;
                relayPeer = null;
                _owner = null;
                _keepsHostView = false;
            }

            private void Connected()
            {
                if (_pipe) _owner.OnPipeConnected();
                else web.Send(_owner.BuildSignIn(_asServer, udp: false));
            }

            private void Disconnected()
            {
                if (_pipe) _owner.OnPipeDisconnected();
                else if (_asServer) _owner.StopListening();
                else _owner.Disconnect();
            }

            private void ReceiveUdp(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod deliveryMethod)
            {
                if (_owner == null)
                    return;

                var data = _asServer
                    ? new ArraySegment<byte>(reader.RawData, reader.UserDataOffset, reader.UserDataSize)
                    : reader.GetRemainingBytesSegment();

                // Non-relay traffic is raw peer data. A stale peer must never inject a control frame.
                if (ReferenceEquals(peer, relayPeer) || !(_asServer ? _owner.serverNatEnabled : _owner.clientNatEnabled))
                    Receive(data);
                else if (_asServer)
                    ReceiveHostPeer(peer, data);
                else if (ReferenceEquals(peer, _owner._clientNat.hostPeer))
                    ReceivePayload(data, direct: true);
            }

            private void ReceiveHostPeer(NetPeer peer, ArraySegment<byte> data)
            {
                if (!_owner._hostNat.TryGetConnectionId(peer, out var id))
                    return;
                var source = web;
                if (_owner._hostNat.IsPending(id))
                    _owner.ResolveHostConn(id, direct: true);
                if (source == web)
                    _owner.RaiseDataReceived(new Connection(id), new ByteData(data), true);
            }

            public void Receive(ArraySegment<byte> data)
            {
                if (_owner == null || data.Count == 0 ||
                    state is ConnectionState.Disconnected or ConnectionState.Disconnecting)
                    return;

                if (_pipe)
                    _owner.OnPipeData(data);
                else if (!_asServer && (_owner._clientNat.pending || state == ConnectionState.Connected))
                    ReceivePayload(data, direct: false);
                else
                    ReceiveControl(data, (SERVER_PACKET_TYPE)data.Array[data.Offset]);
            }

            // The first relay payload also settles a pending NAT race. Its first byte is never an opcode.
            private void ReceivePayload(ArraySegment<byte> data, bool direct)
            {
                var source = web;
                if (_owner._clientNat.pending)
                    ResolveClient(direct);
                if (source == web && state == ConnectionState.Connected && (direct || !_owner.webRtc.clientDirect))
                    _owner.RaiseDataReceived(new Connection(0), new ByteData(data), false);
            }

            private void ReceiveControl(ArraySegment<byte> data, SERVER_PACKET_TYPE type)
            {
                switch (type)
                {
                    case SERVER_PACKET_TYPE.SERVER_AUTHENTICATED:
                        Authenticate();
                        break;
                    case SERVER_PACKET_TYPE.SERVER_AUTHENTICATION_FAILED:
                        Disconnected();
                        break;
                    case SERVER_PACKET_TYPE.SERVER_WEBRTC_SIGNAL:
                        _owner.webRtc.HandleSignal(data, _asServer);
                        break;
                    case SERVER_PACKET_TYPE.SERVER_NAT_INTRODUCE:
                        Introduce(data);
                        break;
                    case SERVER_PACKET_TYPE.SERVER_CLIENT_CONNECTED when _asServer:
                        _owner.OnRelayClientsConnected(data);
                        break;
                    case SERVER_PACKET_TYPE.SERVER_CLIENT_DISCONNECTED when _asServer:
                        _owner.OnRelayClientDisconnected(data);
                        break;
                    case SERVER_PACKET_TYPE.SERVER_CLIENT_DATA when _asServer:
                        _owner.OnRelayClientData(data);
                        break;
                    case SERVER_PACKET_TYPE.SERVER_HOST_VIEW when _asServer:
                        _keepsHostView = data.Count > 1 && data.Array[data.Offset + 1] != 0;
                        break;
                    default:
                        PurrLogger.LogError($"Unexpected packet type {type} from server");
                        break;
                }
            }

            private void Authenticate()
            {
                if (_asServer)
                {
                    _owner._relay.HostAuthenticated();
                    SetState(_owner, ConnectionState.Connected);
                }
                else if (_owner.clientNatEnabled && !_owner.webRtc.clientDirect &&
                         _owner._clientNat.punch != null && !_owner.isPinging)
                    _owner._clientNat.WaitForPeer(Time.realtimeSinceStartup + _owner.P2PResolveTimeout);
                else
                    PublishClientConnection();
            }

            public void ResolveClient(bool direct)
            {
                if (_owner != null && _owner._clientNat.TryResolve(direct))
                    PublishClientConnection();
            }

            private void PublishClientConnection()
            {
                var source = web;
                if (source == null || state != ConnectionState.Connecting)
                    return;

                SetState(_owner, ConnectionState.Connected);
                if (source != web || state != ConnectionState.Connected)
                    return;

                _owner.onConnected?.Invoke(new Connection(0), false);
                if (source == web && state == ConnectionState.Connected && _owner.webRtc.clientDirect)
                    _owner.webRtc.DeliverPendingClientData();
            }

            private void Introduce(ArraySegment<byte> data)
            {
                if (data.Count <= 1 || !(_asServer ? _owner.serverNatEnabled : _owner.clientNatEnabled))
                    return;

                var token = Encoding.UTF8.GetString(data.Array, data.Offset + 1, data.Count - 1);
                if (!_asServer)
                {
                    _owner._clientNat.punch ??= new PunchSession(token, 0, Time.realtimeSinceStartup);
                    return;
                }

                int underscore = token.LastIndexOf('_');
                if (underscore >= 0 && int.TryParse(token.Substring(underscore + 1), out int id))
                    _owner._hostNat.BeginPunch(token, id, Time.realtimeSinceStartup);
            }

            public static IPAddress SelectIPv4(IPAddress[] addresses) =>
                addresses.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork) ?? IPAddress.Any;

            public async Task Connect(CancellationToken token, string host, int udpPort,
                int wsPort, bool secure, string webRtcUrl)
            {
                var owner = _owner;
                var source = web;
                owner._isUsingUDP = Application.platform != RuntimePlatform.WebGLPlayer;
                if (owner._isUsingUDP)
                {
                    udp.NatPunchEnabled = !_pipe && owner.attemptDirectConnection;
                    udp.StartInManualMode(0);
#if UNITY_INCLUDE_TESTS
                    var addresses = await owner.resolveRelayHost(host);
#else
                    var addresses = await Dns.GetHostAddressesAsync(host);
#endif
                    // The same socket may already belong to a replacement attempt.
                    if (token.IsCancellationRequested || source != web)
                        return;

                    // NAT introductions on both roles use the last endpoint selected by the transport.
                    owner._relayUdpEndPoint = new IPEndPoint(SelectIPv4(addresses), udpPort);
                    relayPeer = udp.Connect(owner._relayUdpEndPoint, "PurrNet");
                    return;
                }

                var builder = new UriBuilder
                {
                    Scheme = secure ? "wss" : "ws",
                    Host = host,
                    Port = wsPort
                };
                if (_asServer)
                {
                    builder.Query = string.Empty;
                    builder.Path = string.Empty;
                }
                web.Connect(builder.Uri, webRtcUrl);
            }

            public void PollUdp()
            {
                if (udp.IsRunning)
                    udp.PollEvents();
            }

            public void UpdateUdp(float deltaMs)
            {
                if (udp.IsRunning)
                    udp.ManualUpdate(deltaMs);
            }
        }
    }
}
