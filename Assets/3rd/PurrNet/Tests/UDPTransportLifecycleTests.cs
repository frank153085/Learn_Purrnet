using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class UDPTransportLifecycleTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private GameObject _root;
        private UDPTransport _server;
        private UDPTransport _client;
        private FieldInfo _logger;
        private object _previousLogger;
        private double _deadline;
        private bool _threaded;

        [UnityTest]
        public IEnumerator ManualSocketsReconnectAndRelisten() => ExerciseLoopback(false);

        [UnityTest]
        public IEnumerator ThreadedSocketsReconnectAndRelisten() => ExerciseLoopback(true);

        [Test]
        public void UnknownHostWithoutPeerFailsOnceAndAllowsAnotherAttempt()
        {
            // Inject LiteNetLib's null-peer event during startup without opening sockets or querying DNS.
            _root = new GameObject("Offline UDP resolution");
            _root.SetActive(false);
            _client = AddEndpoint("Client");
            var disconnect = typeof(UDPTransport).GetMethod("OnClientDisconnected", Private);
            var infoType = disconnect.GetParameters()[1].ParameterType;
            var reason = infoType.GetField("Reason");
            var info = Activator.CreateInstance(infoType);
            reason.SetValue(info, Enum.Parse(reason.FieldType, "UnknownHost"));
            void Fail() => disconnect.Invoke(_client, new object[] { null, info });

            var failures = new List<(bool valid, DisconnectReason reason, bool server, ConnectionState state)>();
            _client.onDisconnected += (conn, why, server) =>
                failures.Add((conn.isValid, why, server, _client.clientState));
            _client.onConnectionState += (state, server) =>
            {
                if (!server && state == ConnectionState.Connecting)
                    Fail();
            };

            for (int attempt = 1; attempt <= 2; ++attempt)
            {
                _client.Connect("127.0.0.1", 0);
                Fail();
                Assert.AreEqual(attempt, failures.Count);
                Assert.AreEqual((false, DisconnectReason.ConnectionFailed, false, ConnectionState.Disconnected),
                    failures[attempt - 1]);
            }
        }

        [TestCase(Channel.ReliableUnordered, 0)]
        [TestCase(Channel.UnreliableSequenced, 1)]
        [TestCase(Channel.ReliableOrdered, 2)]
        [TestCase(Channel.Unreliable, 4)]
        [TestCase((Channel)255, 4)]
        public void DeliveryMethodKeepsTheWireValueUsedByTheRelay(Channel channel, int expected)
        {
            var convert = typeof(UDPTransport).GetMethod(nameof(UDPTransport.ToDeliveryMethod));
            Assert.AreEqual(expected, Convert.ToInt32(convert.Invoke(null, new object[] { channel })));
        }

        private UDPTransport AddEndpoint(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_root.transform);
            var transport = go.AddComponent<UDPTransport>();
            typeof(UDPTransport).GetField("_threadedSockets", Private).SetValue(transport, _threaded);
            return transport;
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                // OnDisable stops both socket managers and joins the worker threads even on timeout.
                if (_root)
                    Object.DestroyImmediate(_root);
            }
            finally
            {
                _logger?.SetValue(null, _previousLogger);
            }
        }

        private void Listen()
        {
            // Bind once and use the assigned port, avoiding a race with another test binding it.
            _server.Listen(0);
            Assert.AreEqual(ConnectionState.Connected, _server.listenerState);
            var socket = typeof(UDPTransport).GetField("_server", Private).GetValue(_server);
            int port = (int)socket.GetType().GetProperty("LocalPort").GetValue(socket);
            Assert.That(port, Is.InRange(1, 65535));
            _server.serverPort = (ushort)port;
        }

        private IEnumerator PumpUntil(Func<bool> done, string phase)
        {
            while (!done())
            {
                if (Time.realtimeSinceStartupAsDouble >= _deadline)
                    Assert.Fail($"UDP {phase} timed out. Threaded={_threaded}, server={_server.listenerState}, " +
                                $"client={_client.clientState}, connections={_server.connections.Count}.");
                float delta = Time.unscaledDeltaTime;
                if (_threaded)
                {
                    _server.UnityUpdate(delta);
                    _client.UnityUpdate(delta);
                }
                else
                {
                    _server.ReceiveMessages(delta);
                    _client.ReceiveMessages(delta);
                }
                _server.SendMessages(delta);
                _client.SendMessages(delta);
                yield return null;
            }
        }

        private IEnumerator ExerciseLoopback(bool threaded)
        {
            if (Application.platform == RuntimePlatform.WebGLPlayer)
                Assert.Ignore("UDP sockets are unavailable on WebGL.");

            _threaded = threaded;
            // The test assembly has no direct LiteNetLib reference. Awake and Listen replace its global logger.
            var library = typeof(UDPTransport).GetField("_server", Private).FieldType.Assembly;
            _logger = library.GetType("LiteNetLib.NetDebug", true).GetField("Logger");
            _previousLogger = _logger.GetValue(null);
            _root = new GameObject("UDP loopback");
            _root.SetActive(false);
            _server = AddEndpoint("Server");
            _client = AddEndpoint("Client");
            _root.SetActive(true);
            _deadline = Time.realtimeSinceStartupAsDouble + 12;

            var joins = new List<(Connection connection, bool mapped)>();
            var leaves = new List<(Connection connection, bool removed)>();
            var clients = new List<Connection>();
            var disconnects = new List<(Connection connection, DisconnectReason reason)>();
            var stopCounts = new List<int>();
            var sent = new List<(Connection connection, bool server, ByteData data)>();
            var received = new List<(Connection connection, bool server, ByteData data)>();
            _server.onConnected += (conn, server) => joins.Add((conn, server &&
                _server.connections.Count == 1 && _server.connections[0] == conn &&
                _server.peers.ContainsKey(conn) && _server.TryGetPeerMigrationEndpoint(conn, out _)));
            _server.onDisconnected += (conn, reason, server) => leaves.Add((conn, server &&
                _server.connections.Count == 0 && !_server.peers.ContainsKey(conn) &&
                !_server.TryGetPeerMigrationEndpoint(conn, out _)));
            _server.onConnectionState += (state, server) =>
            {
                if (server && state == ConnectionState.Disconnected)
                    stopCounts.Add(_server.connections.Count);
            };
            _client.onConnected += (conn, server) => clients.Add(conn);
            _client.onDisconnected += (conn, reason, server) => disconnects.Add((conn, reason));
            foreach (var endpoint in new[] { _server, _client })
            {
                // Reader buffers are recycled after the callback. Preserve only the indicated slice.
                endpoint.onDataSent += (conn, data, server) => sent.Add((conn, server, data.Duplicate()));
                endpoint.onDataReceived += (conn, data, server) => received.Add((conn, server, data.Duplicate()));
            }

            Listen();
            var connections = _server.connections;
            var peers = _server.peers;
            object retiredPeer = null;
            for (int round = 0; round < 3; round++)
            {
                _client.Connect("127.0.0.1", _server.serverPort);
                yield return PumpUntil(() => joins.Count > round && clients.Count > round, $"connect {round}");
                var conn = new Connection(round == 1 ? 2 : 1);
                Assert.AreSame(connections, _server.connections);
                Assert.AreSame(peers, _server.peers);
                if (round == 0)
                {
                    var socket = typeof(UDPTransport).GetField("_server", Private).GetValue(_server);
                    retiredPeer = socket.GetType().GetProperty("FirstPeer",
                        BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).GetValue(socket);
                    Assert.NotNull(retiredPeer);
                }
                else if (round == 2)
                {
                    // A retired peer must not disconnect a new peer with the same public ID.
                    typeof(UDPTransport).GetMethod("OnServerDisconnected", Private)
                        .Invoke(_server, new[] { retiredPeer, null });
                    Assert.AreEqual(1, leaves.Count);
                    Assert.AreEqual(conn, connections[0]);
                }
                Assert.AreEqual((conn, true), joins[round]);
                Assert.AreEqual(ConnectionState.Connected, _client.clientState);
                Assert.IsTrue(IPAddress.IsLoopback(_server.peers[conn].Address));
                Assert.IsTrue(_server.TryGetPeerMigrationEndpoint(conn, out var endpoint));
                Assert.AreEqual(_server.serverPort, endpoint.port);

                sent.Clear();
                received.Clear();
                var request = new ByteData(new byte[] { 0, 7, (byte)round, 0 }, 1, 2);
                var reply = new ByteData(new byte[] { 9, (byte)round, 3 }, 0, 3);
                _client.SendToServer(request, Channel.ReliableOrdered);
                _server.SendToClient(conn, reply, Channel.ReliableOrdered);
                Assert.IsTrue(_client.FlushConnection(default, false));
                Assert.IsTrue(_server.FlushConnection(conn, true));
                yield return PumpUntil(() => received.Count >= 2, $"payloads {round}");
                CollectionAssert.AreEqual(new[] { (default(Connection), false, request), (conn, true, reply) }, sent);
                CollectionAssert.AreEquivalent(new[] { (conn, true, request), (clients[round], false, reply) }, received);

                if (round == 0)
                {
                    _client.Disconnect();
                    _client.Disconnect();
                    yield return PumpUntil(() => leaves.Count > 0, "client disconnect");
                    Assert.AreEqual((conn, true), leaves[0]);
                    Assert.AreEqual((clients[0], DisconnectReason.ClientRequest), disconnects[0]);
                    Assert.IsFalse(_client.FlushConnection(default, false));
                }
                else if (round == 1)
                {
                    // Stop before polling the disconnect. The state callback still sees the old mapping.
                    _client.Disconnect();
                    _server.StopListening();
                    _server.StopListening();
                    CollectionAssert.AreEqual(new[] { 1 }, stopCounts);
                    Assert.IsEmpty(_server.connections);
                    Assert.IsEmpty(_server.peers);
                    Assert.IsFalse(_server.TryGetPeerMigrationEndpoint(conn, out _));
                    Assert.IsFalse(_server.FlushConnection(conn, true));
                    Listen();
                }
                else
                {
                    _server.CloseConnection(conn);
                    _server.CloseConnection(conn);
                    yield return PumpUntil(() => leaves.Count >= 2 && disconnects.Count >= 3, "server disconnect");
                    Assert.AreEqual(2, leaves.Count);
                    Assert.AreEqual(3, disconnects.Count);
                    Assert.AreEqual((conn, true), leaves[1]);
                    Assert.AreEqual((clients[2], DisconnectReason.ServerRequest), disconnects[2]);
                    _server.StopListening();
                }
            }
            Assert.AreEqual(3, joins.Count);
            Assert.AreEqual(3, clients.Count);
            CollectionAssert.AreEqual(new[] { 1, 0 }, stopCounts);
        }
    }
}
