using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using LiteNetLib;
using UnityEngine;

namespace PurrNet.Transports
{
    public partial class PurrTransport
    {
        // A listen host owns two independent sets of callbacks and sockets. Pipe mode uses the client set.
        internal sealed class RelayChannel
        {
            private readonly bool _asServer;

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
                if (_asServer)
                {
                    listener.PeerConnectedEvent += owner.OnHostConnectedUDP;
                    listener.PeerDisconnectedEvent += owner.OnHostDisconnectedUDP;
                    listener.NetworkReceiveEvent += owner.OnHostDataUDP;
                    listener.ConnectionRequestEvent += owner.OnServerConnectionRequestUDP;
                }
                else
                {
                    listener.PeerConnectedEvent += owner.OnClientOrPipeConnectedUDP;
                    listener.PeerDisconnectedEvent += owner.OnClientOrPipeDisconnectedUDP;
                    listener.NetworkReceiveEvent += owner.OnClientOrPipeDataUDP;
                }
            }

            public void BindNat(PurrTransport owner)
            {
                var listener = new EventBasedNatPunchListener();
                listener.NatIntroductionSuccess += _asServer ? owner.OnServerNatPunchSuccess : owner.OnClientNatPunchSuccess;
                udp.NatPunchModule.UnsyncedEvents = false;
                udp.NatPunchModule.Init(listener);
            }

            // Open and Close select handlers from the calling operation. The shared pipe flag can
            // already have changed by the time a disconnect reaches this channel.
            private (Action connected, Action<ArraySegment<byte>> data, Action disconnected) Handlers(
                PurrTransport owner, bool pipe)
            {
                if (_asServer)
                    return (owner.OnHostConnected, owner.OnHostData, owner.OnHostDisconnected);
                if (pipe)
                    return (owner.OnPipeConnected, owner.OnPipeData, owner.OnPipeDisconnected);
                return (owner.OnClientConnected, owner.OnClientData, owner.OnClientDisconnected);
            }

            public void Open(PurrTransport owner, bool pipe = false)
            {
                web = PurrWebClient.Create(ushort.MaxValue, 5000, owner._tcpConfig);
                var handlers = Handlers(owner, pipe);
                web.onConnect += handlers.connected;
                web.onData += handlers.data;
                web.onDisconnect += handlers.disconnected;
                web.onError += OnError;
            }

            public void Close(PurrTransport owner, bool pipe = false)
            {
                if (web != null)
                {
                    var handlers = Handlers(owner, pipe);
                    web.onConnect -= handlers.connected;
                    web.onData -= handlers.data;
                    web.onDisconnect -= handlers.disconnected;
                    web.onError -= OnError;
                    web.Disconnect();
                }

                udp?.Stop();
                web = null;
                if (!pipe)
                    relayPeer = null;
            }

            public void StartUdp(PurrTransport owner, bool pipe = false)
            {
                owner._isUsingUDP = true;
                udp.NatPunchEnabled = !pipe && owner.attemptDirectConnection;
                udp.StartInManualMode(0);
            }

            public static IPAddress SelectIPv4(IPAddress[] addresses) =>
                addresses.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork) ?? IPAddress.Any;

            public void ConnectUdp(PurrTransport owner, IPAddress address, int port)
            {
                // NAT introductions on both roles use the last endpoint selected by the transport.
                owner._relayUdpEndPoint = new IPEndPoint(address, port);
                relayPeer = udp.Connect(owner._relayUdpEndPoint, "PurrNet");
            }

            public void ConnectWeb(string host, int port, bool secure, string webRtcUrl)
            {
                var builder = new UriBuilder
                {
                    Scheme = secure ? "wss" : "ws",
                    Host = host,
                    Port = port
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
