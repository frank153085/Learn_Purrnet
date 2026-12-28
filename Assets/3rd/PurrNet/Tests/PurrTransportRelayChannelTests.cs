using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed class PurrTransportRelayChannelTests
    {
#if UNITY_INCLUDE_TESTS && (!UNITY_WEBGL || UNITY_EDITOR)
        [Test]
        public void ListenFromDisconnectCallbackOwnsTheReplacementSocket()
        {
            var go = new GameObject("Relay listen replacement");
            go.SetActive(false);
            var transport = go.AddComponent<PurrTransport>();
            typeof(PurrTransport).GetField("_hasHostingMode", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(transport, true);
            JsonUtility.FromJsonOverwrite("{\"_hostingMode\":0}", transport);
            transport.roomName = "game";
            go.SetActive(true);
            var pending = new TaskCompletionSource<IPAddress[]>();
            var requests = new List<string>();
            transport.resolveRelayHost = host =>
            {
                requests.Add(host);
                return pending.Task;
            };
            bool replace = true;
            transport.onConnectionState += (state, server) =>
            {
                if (!server || state != ConnectionState.Disconnected || !replace) return;
                replace = false;
                transport.PrepareHostMigration(new RelayServer { host = "nested" }, new HostJoinInfo());
                transport.Listen(0);
            };
            try
            {
                transport.PrepareHostMigration(new RelayServer { host = "first" }, new HostJoinInfo());
                transport.Listen(0);
                transport.Listen(0);
                CollectionAssert.AreEqual(new[] { "first", "nested" }, requests);
                Assert.AreEqual(ConnectionState.Connecting, transport.listenerState);
            }
            finally
            {
                replace = false;
                transport.StopListening();
                pending.TrySetCanceled();
                Object.DestroyImmediate(go);
            }
        }

        [UnityTest]
        public IEnumerator CancelledDnsCannotConnectOrDisconnectTheReplacementPipe() => CheckDns(pipe: true);

        [UnityTest]
        public IEnumerator CancelledDnsCannotConnectOrDisconnectTheReplacementHost() => CheckDns(server: true);

        [UnityTest]
        public IEnumerator CancelledDnsCannotConnectOrDisconnectTheReplacementClient() => CheckDns();

        [UnityTest]
        public IEnumerator AFailedRoomLookupCannotStopTheReplacementPipe() => CheckDns(pipe: true, switchMode: true);

        [UnityTest]
        public IEnumerator AFailedPipeLookupCannotStopTheReplacementRoom() => CheckDns(switchMode: true);

        private static IEnumerator CheckDns(bool server = false, bool pipe = false, bool switchMode = false)
        {
            var go = new GameObject("Relay DNS cancellation");
            go.SetActive(false);
            var transport = go.AddComponent<PurrTransport>();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(PurrTransport).GetField("_hasHostingMode", flags).SetValue(transport, true);
            JsonUtility.FromJsonOverwrite("{\"_hostingMode\":0}", transport);
            transport.roomName = "game";
            transport.attemptDirectConnection = true;
            go.SetActive(true);
            var field = typeof(PurrTransport).GetField(server ? "_hostChannel" : "_clientChannel", flags);
            var channel = (PurrTransport.RelayChannel)field.GetValue(transport);
            // The tests do not reference LiteNetLib directly.
            var socket = (IEnumerable)channel.GetType().GetProperty("udp").GetValue(channel);
            object Peer() => channel.GetType().GetProperty("relayPeer").GetValue(channel);
            var endpoint = typeof(PurrTransport).GetField("_relayUdpEndPoint", flags);
            var late = new TaskCompletionSource<IPAddress[]>();
            var failed = new TaskCompletionSource<IPAddress[]>();
            var current = new TaskCompletionSource<IPAddress[]>();
            transport.resolveRelayHost = host => host == "late" ? late.Task : host == "failed" ? failed.Task : current.Task;
            using var relay = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            int port = ((IPEndPoint)relay.Client.LocalEndPoint).Port;
            void Start(string host)
            {
                bool usePipe = switchMode && host == "failed" ? !pipe : pipe;
                if (usePipe)
                    transport.ConnectAsPipe(host, port, 0);
                else if (server)
                {
                    transport.PrepareHostMigration(new RelayServer { host = host }, new HostJoinInfo { udpPortV2 = port });
                    transport.Listen(0);
                }
                else
                {
                    transport.relayJoinForTests = new ClientJoinInfo { host = host, udpPortV2 = port };
                    transport.Connect(null, 0);
                }
            }
            void Stop()
            {
                if (pipe) transport.DisconnectPipe();
                else if (server) transport.StopListening();
                else transport.Disconnect();
            }

            try
            {
                Start("late");
                Stop();
                Start("failed");
                Start("current");
                Assert.AreEqual(!pipe, socket.GetType().GetField("NatPunchEnabled").GetValue(socket));

                late.SetResult(new[] { IPAddress.Loopback });
                yield return null;
                Assert.IsNull(Peer());
                CollectionAssert.IsEmpty(socket);
                Assert.IsNull(endpoint.GetValue(transport));

                current.SetResult(new[] { IPAddress.IPv6Loopback, IPAddress.Loopback });
                yield return null;
                Assert.AreEqual(relay.Client.LocalEndPoint, endpoint.GetValue(transport));
                var peer = Peer();
                Assert.IsNotNull(peer);

                failed.SetException(new SocketException());
                yield return null;
                Assert.AreEqual(pipe, transport.isPipeMode);
                Assert.AreEqual(ConnectionState.Connecting, channel.state);
                Assert.AreSame(peer, Peer());
                CollectionAssert.AreEqual(new[] { peer }, socket);
            }
            finally
            {
                Stop();
                late.TrySetCanceled();
                failed.TrySetCanceled();
                current.TrySetCanceled();
                Object.DestroyImmediate(go);
            }
        }
#endif

        [TestCase(false)]
        [TestCase(true)]
        public void ClientAuthCallbackCannotPublishAnOldSessionAndPayloadIsNeverDecodedAsControl(bool close)
        {
            var go = new GameObject("Relay client frames");
            go.SetActive(false);
            var transport = go.AddComponent<PurrTransport>();
            var channel = new PurrTransport.RelayChannel(false);
            channel.Open(transport);
            try
            {
                int joins = 0;
                var payloads = new List<ByteData>();
                transport.onConnected += (_, _) => ++joins;
                transport.onDataReceived += (_, data, _) => payloads.Add(data);
                transport.onConnectionState += (state, _) =>
                {
                    if (!close || state != ConnectionState.Connected) return;
                    channel.Close();
                    channel.FinishDisconnect(transport);
                };
                channel.SetState(transport, ConnectionState.Connecting);
                channel.Receive(default);
                channel.Receive(new System.ArraySegment<byte>(new byte[] { 99, 3, 99 }, 1, 1));
                var payload = new byte[] { 90, 4, 1, 90 };
                channel.Receive(new System.ArraySegment<byte>(payload, 1, 2));
                Assert.AreEqual(close ? 0 : 1, joins);
                Assert.AreEqual(joins, payloads.Count);
                if (!close)
                {
                    Assert.AreSame(payload, payloads[0].data);
                    Assert.AreEqual((1, 2), (payloads[0].offset, payloads[0].length));
                    Assert.AreEqual(ConnectionState.Connected, channel.state);
                }
            }
            finally
            {
                channel.Close();
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void RelayHostViewExpiresWithItsChannel()
        {
            var go = new GameObject("Relay host view");
            go.SetActive(false);
            var transport = go.AddComponent<PurrTransport>();
            var host = new PurrTransport.RelayChannel(true);
            try
            {
                host.Open(transport);
                host.SetState(transport, ConnectionState.Connecting);
                host.Receive(new byte[] { 8, 1 });
                Assert.IsFalse(host.keepsHostView);
                host.Receive(new byte[] { 3 });
                Assert.IsTrue(host.keepsHostView);
                host.Close();
                host.FinishDisconnect(transport);
                host.Open(transport);
                host.SetState(transport, ConnectionState.Connecting);
                host.Receive(new byte[] { 3 });
                Assert.IsFalse(host.keepsHostView);
            }
            finally
            {
                host.Close();
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ReentrantHostStopKeepsClientChannelAndSuppressesDuplicateNotifications()
        {
            var go = new GameObject("Offline relay channel test");
            go.SetActive(false);
            try
            {
                var transport = go.AddComponent<PurrTransport>();
                var host = new PurrTransport.RelayChannel(true);
                var client = new PurrTransport.RelayChannel(false);
                host.Open(transport);
                client.Open(transport);
                var clientSocket = client.web;
                Assert.AreNotSame(host.web, clientSocket);

                var changes = new List<(bool, ConnectionState)>();
                transport.onConnectionState += (state, asServer) =>
                {
                    var channel = asServer ? host : client;
                    changes.Add((asServer, channel.state));
                    if (asServer && state == ConnectionState.Connected)
                    {
                        host.Close();
                        host.FinishDisconnect(transport);
                    }
                };

                client.SetState(transport, ConnectionState.Connecting);
                client.SetState(transport, ConnectionState.Connecting);
                host.SetState(transport, ConnectionState.Connected);
                host.FinishDisconnect(transport);
                Assert.IsNull(host.web);
                Assert.AreSame(clientSocket, client.web);
                Assert.AreEqual(ConnectionState.Connecting, client.state);
                CollectionAssert.AreEqual(new[]
                {
                    (false, ConnectionState.Connecting),
                    (true, ConnectionState.Connected),
                    (true, ConnectionState.Disconnecting),
                    (true, ConnectionState.Disconnected)
                }, changes);
                client.Close();
                client.FinishDisconnect(transport);
            }
            finally
            {
                Object.Destroy(go);
            }
        }

        [Test]
        public void UdpRelaySelectsFirstIPv4AndFallsBackToAny()
        {
            var addresses = new[] { IPAddress.IPv6Loopback, IPAddress.Loopback, IPAddress.Broadcast };
            Assert.AreEqual(IPAddress.Loopback, PurrTransport.RelayChannel.SelectIPv4(addresses));
            Assert.AreEqual(IPAddress.Any, PurrTransport.RelayChannel.SelectIPv4(new[] { IPAddress.IPv6Loopback }));
        }
    }
}
