using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Transports;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class PurrTransportPipeTests
    {
        private GameObject _host;
        private PurrTransport _transport;
        private Action<ArraySegment<byte>> _receive;
        private Action _disconnected;

        [SetUp]
        public void StartHandshake()
        {
            _host = new GameObject("Offline pipe handshake");
            _host.SetActive(false);
            _transport = _host.AddComponent<PurrTransport>();
            // Consensus builds also support loading a player-hosted transport.
            typeof(PurrTransport).GetField("_hasHostingMode", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(_transport, true);
            JsonUtility.FromJsonOverwrite("{\"_hostingMode\":0}", _transport);
            // Enter at the point where the relay transport hands a frame to the pipe.
            typeof(PurrTransport).GetProperty(nameof(PurrTransport.clientState))
                .SetValue(_transport, ConnectionState.Connecting);
            _receive = (Action<ArraySegment<byte>>)Delegate.CreateDelegate(
                typeof(Action<ArraySegment<byte>>), _transport, "OnPipeData");
            _disconnected = (Action)Delegate.CreateDelegate(typeof(Action), _transport, "OnPipeDisconnected");
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(_host);

#if !UNITY_WEBGL || UNITY_EDITOR
        [TestCase(false)]
        [TestCase(true)]
        public void PipeModePersistsUntilExplicitCloseOrRejection(bool rejected)
        {
            typeof(PurrTransport).GetProperty(nameof(PurrTransport.clientState))
                .SetValue(_transport, ConnectionState.Disconnected);
            _host.SetActive(true);
            using var relay = new System.Net.Sockets.UdpClient(
                new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
            try
            {
                _transport.ConnectAsPipe("127.0.0.1", ((System.Net.IPEndPoint)relay.Client.LocalEndPoint).Port, 0);
                Assert.IsTrue(_transport.isPipeMode);
                Assert.AreEqual(ConnectionState.Connecting, _transport.clientState);
                if (rejected)
                {
                    _receive(new ArraySegment<byte>(new byte[] { 4 }));
                }
                else
                {
                    _receive(new ArraySegment<byte>(new byte[] { 5, 7, 0, 0, 0 }));
                    Assert.IsTrue(_transport.isPipeMode);
                    _disconnected();
                    Assert.IsTrue(_transport.isPipeMode);
                    Assert.AreEqual(7, _transport.pipeConnId);
                    _transport.DisconnectPipe();
                }
                Assert.IsFalse(_transport.isPipeMode);
                Assert.AreEqual(0, _transport.pipeConnId);
            }
            finally
            {
                _transport.DisconnectPipe();
            }
        }
#endif

        [Test]
        public void AuthenticationPublishesTheIdBeforeBothCallbacksAndRejectsShortFrames()
        {
            var events = new List<(string, int, bool)>();
            _transport.onConnectionState += (state, server) =>
                events.Add((state.ToString(), _transport.pipeConnId, server));
            _transport.onConnected += (connection, server) =>
                events.Add(("login", connection.connectionId, server));
            _receive(default);
            _receive(new ArraySegment<byte>(new byte[] { 5, 1, 2, 3 }));
            _receive(new ArraySegment<byte>(new byte[] { 3, 1, 2, 3, 4 }));
            Assert.AreEqual(ConnectionState.Connecting, _transport.clientState);
            Assert.IsEmpty(events);

            _receive(new ArraySegment<byte>(new byte[] { 0xff, 5, 4, 3, 2, 1, 0xff }, 1, 5));
            CollectionAssert.AreEqual(new[] { ("Connected", 0x01020304, false), ("login", 0x01020304, false) }, events);
        }

        [Test]
        public void DataPreservesTheOriginalArrayAndDisconnectNotifiesOnlyOnce()
        {
            _receive(new ArraySegment<byte>(new byte[] { 5, 7, 0, 0, 0 }));
            var bytes = new byte[] { 0xee, 0xee, 9, 1, 0, 0, 42, 0xee };
            int messages = 0;
            _transport.onPipeDataReceived += (sender, data) =>
            {
                Assert.AreEqual(265, sender);
                Assert.AreSame(bytes, data.data);
                Assert.AreEqual((6, 1), (data.offset, data.length));
                messages++;
            };
            _receive(new ArraySegment<byte>(bytes, 2, 4));
            Assert.AreEqual(0, messages);
            _receive(new ArraySegment<byte>(bytes, 2, 5));
            Assert.AreEqual(1, messages);

            int disconnects = 0;
            _transport.onDisconnected += (connection, reason, server) =>
            {
                Assert.AreEqual(ConnectionState.Disconnecting, _transport.clientState);
                Assert.AreEqual((7, DisconnectReason.ServerRequest, false), (connection.connectionId, reason, server));
                disconnects++;
            };
            _disconnected();
            _disconnected();
            Assert.AreEqual(1, disconnects);
            Assert.AreEqual(ConnectionState.Disconnected, _transport.clientState);
            Assert.AreEqual(7, _transport.pipeConnId);
            _transport.DisconnectPipe();
            Assert.AreEqual(0, _transport.pipeConnId);
        }

        [Test]
        public void ClosingDuringAuthenticationPublishesTheCurrentConnectionId()
        {
            int notified = -1;
            _transport.onConnectionState += (state, _) =>
            {
                if (state != ConnectionState.Connected) return;
                Assert.AreEqual(-2, _transport.pipeConnId);
                _transport.DisconnectPipe();
            };
            _transport.onConnected += (connection, _) => notified = connection.connectionId;
            _receive(new ArraySegment<byte>(new byte[] { 5, 254, 255, 255, 255 }));
            Assert.AreEqual(ConnectionState.Disconnected, _transport.clientState);
            Assert.AreEqual(0, notified);
        }

        [Test]
        public void RejectedHandshakeClearsTheConnectionAndDoesNotDeliverData()
        {
            _transport.onConnected += (_, _) => Assert.Fail("Rejected handshake connected.");
            _transport.onPipeDataReceived += (_, _) => Assert.Fail("Rejected handshake delivered data.");
            _receive(new ArraySegment<byte>(new byte[] { 4 }));
            Assert.AreEqual(ConnectionState.Disconnected, _transport.clientState);
            Assert.AreEqual(0, _transport.pipeConnId);
        }
    }
}
