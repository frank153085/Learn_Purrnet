using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Transports;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class CompositeTransportRestartTests
    {
        private GameObject _go;
        private LocalTransport _first;
        private LocalTransport _second;
        private CompositeTransport _composite;

        [SetUp]
        public void Create()
        {
            _go = new GameObject("Composite restart");
            _go.SetActive(false);
            _first = _go.AddComponent<LocalTransport>();
            _second = _go.AddComponent<LocalTransport>();
            _composite = _go.AddComponent<CompositeTransport>();
            typeof(CompositeTransport).GetField("_transports", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(_composite, new GenericTransport[] { _first, _second });
        }

        [TearDown]
        public void Destroy() => Object.DestroyImmediate(_go);

        // Relay clients notify subscribers before their closing channel changes state.
        private sealed class EarlyDisconnectTransport : LocalTransport, ITransport
        {
            private bool _closing;
            public int attempts;

            ConnectionState IConnectable.clientState => _closing ? ConnectionState.Connected : clientState;

            void IConnectable.Connect(string ip, ushort port)
            {
                ++attempts;
                Connect(ip, port);
            }

            void IConnectable.Disconnect()
            {
                _closing = true;
                try { Disconnect(); }
                finally { _closing = false; }
            }
        }

        [Test]
        public void EarlyDisconnectAllowsReconnectButDuplicateConnectIsIgnored()
        {
            var child = _go.AddComponent<EarlyDisconnectTransport>();
            _composite.SetClientTransport(child);
            child.Listen(0);
            _composite.Connect("", 0);
            _composite.Connect("", 0);
            Assert.AreEqual(1, child.attempts);
            _composite.onDisconnected += (_, _, server) =>
            {
                if (server) return;
                Assert.AreEqual(ConnectionState.Connected, _composite.clientState);
                _composite.Connect("", 0);
            };
            _composite.Disconnect();
            Assert.AreEqual(2, child.attempts);
            Assert.AreEqual(ConnectionState.Connected, _composite.clientState);
            int received = 0;
            _composite.onDataReceived += (_, _, _) => ++received;
            child.RaiseDataReceived(default, ByteData.empty, false);
            Assert.AreEqual(1, received);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FailedStopStillClosesBothChildrenAndAllowsRestart(bool childThrows)
        {
            _composite.StartServerInternalOnly();
            _composite.Connect("", 0);
            _second.Connect("", 0);
            Assert.AreEqual(2, _composite.connections.Count);
            var stale = _composite.connections[0];
            var failure = new InvalidOperationException("Disconnecting callback");
            ITransport source = childThrows ? _first.transport : _composite.transport;
            source.onConnectionState += (state, server) =>
            {
                if (server && state == ConnectionState.Disconnecting)
                    throw failure;
            };

            Assert.AreSame(failure, Assert.Throws<InvalidOperationException>(() => _composite.StopListening()));
            Assert.AreEqual(ConnectionState.Disconnected, _first.listenerState);
            Assert.AreEqual(ConnectionState.Disconnected, _second.listenerState);
            Assert.AreEqual(ConnectionState.Disconnected, _composite.listenerState);
            Assert.IsEmpty(_composite.connections);
            _composite.StartServerInternalOnly();
            _composite.Connect("", 0);
            _second.Connect("", 0);
            Assert.AreEqual(ConnectionState.Connected, _composite.listenerState);
            Assert.AreEqual(2, _composite.connections.Count);
            Assert.IsFalse(_composite.FlushConnection(stale, true));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReconnectInsideDisconnectRetiresOldRouteBeforeNewTraffic(bool fromState)
        {
            _composite.StartServerInternalOnly();
            _composite.Connect("", 0);
            var old = _composite.connections[0];
            var events = new List<string>();
            var received = new List<bool>();
            _composite.onDataReceived += (_, _, server) => received.Add(server);
            _composite.onConnected += (_, server) => events.Add(server ? "open server" : "open client");
            _composite.onDisconnected += (_, _, server) =>
            {
                events.Add(server ? "close server" : "close client");
                if (server && !fromState)
                    _composite.Connect("", 0);
            };
            _first.onConnectionState += (state, server) =>
            {
                if (!server && fromState && state == ConnectionState.Disconnected)
                    _composite.StartClientInternalOnly();
            };

            _composite.Disconnect();
            CollectionAssert.AreEqual(new[] { "close server", "close client", "open server", "open client" }, events);
            Assert.AreEqual(1, _composite.connections.Count);
            var current = _composite.connections[0];
            Assert.AreNotEqual(old, current);
            var packet = new ByteData(new byte[] { 7 });
            _composite.SendToClient(old, packet);
            _composite.SendToClient(current, packet);
            _composite.SendToServer(packet);
            _composite.ReceiveMessages(0);
            CollectionAssert.AreEqual(new[] { true, false }, received);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReplacingSessionInsideConnectedStateDoesNotRepeatOpen(bool compositeState)
        {
            _composite.StartServerInternalOnly();
            var opened = new List<bool>();
            _composite.onConnected += (_, server) => opened.Add(server);
            bool replace = true;
            ITransport source = compositeState ? _composite.transport : _first.transport;
            source.onConnectionState += (state, server) =>
            {
                if (server || !replace || state != ConnectionState.Connected)
                    return;
                replace = false;
                _composite.Disconnect();
                _composite.Connect("", 0);
            };

            _composite.Connect("", 0);
            // The composite publishes the original server open before its client state.
            var expected = compositeState ? new[] { true, true, false } : new[] { true, false };
            CollectionAssert.AreEqual(expected, opened);
            Assert.AreEqual(1, _composite.connections.Count);
        }
    }
}
