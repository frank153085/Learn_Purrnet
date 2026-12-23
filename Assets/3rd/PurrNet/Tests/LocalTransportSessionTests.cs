using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Packing;
using PurrNet.Transports;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class LocalTransportSessionTests
    {
        private LocalTransport _transport;
        private readonly List<int> _received = new();

        [SetUp]
        public void Start()
        {
            _received.Clear();
            _transport = new GameObject("Local session").AddComponent<LocalTransport>();
            _transport.onDataReceived += (_, data, server) =>
                _received.Add((server ? 1 : -1) * data.data[data.offset]);
            _transport.Listen(0);
            _transport.Connect("", 0);
        }

        [TearDown]
        public void Finish()
        {
            if (_transport)
                Object.DestroyImmediate(_transport.gameObject);
        }

        private void SendBoth(byte value)
        {
            var packet = new ByteData(new[] { value }, 0, 1);
            _transport.SendToServer(packet);
            _transport.SendToClient(new Connection(1), packet);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ClosingEitherEndDiscardsBothQueuesBeforeNotification(bool stopListener)
        {
            SendBoth(1);
            _transport.onConnectionState += (state, _) =>
            {
                if (state == ConnectionState.Disconnecting)
                    _transport.ReceiveMessages(0);
            };
            if (stopListener)
            {
                _transport.StopListening();
                _transport.Listen(0);
            }
            else _transport.Disconnect();

            _transport.Connect("", 0);
            SendBoth(2);
            _transport.ReceiveMessages(0);
            _transport.ReceiveMessages(0);
            CollectionAssert.AreEqual(new[] { 2, -2 }, _received);
        }

        [Test]
        public void RestartInsideListenerNotificationKeepsBothNewQueues()
        {
            SendBoth(1);
            _transport.onConnectionState += (state, server) =>
            {
                if (!server || state != ConnectionState.Disconnected) return;
                _transport.Disconnect();
                _transport.Listen(0);
                _transport.Connect("", 0);
                SendBoth(2);
            };

            _transport.StopListening();
            Assert.AreEqual(ConnectionState.Connected, _transport.listenerState);
            Assert.AreEqual(ConnectionState.Connected, _transport.clientState);
            _transport.ReceiveMessages(0);
            CollectionAssert.AreEqual(new[] { 2, -2 }, _received);
        }

        [Test]
        public void DisconnectDuringDeliveryKeepsNewPacketsQueuedByCallback()
        {
            _transport.onDisconnected += (_, _, server) =>
            {
                if (server) return;
                _transport.Connect("", 0);
                SendBoth(3);
            };
            _transport.onDataReceived += (_, packet, server) =>
            {
                if (server && packet.data[packet.offset] == 1)
                    _transport.Disconnect();
            };
            SendBoth(1);
            SendBoth(2);
            _transport.ReceiveMessages(0);
            CollectionAssert.AreEqual(new[] { 1, 3, -3 }, _received);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void QueuedPackersAreReturnedExactlyOnce(bool destroy)
        {
            var first = BitPackerPool.Get();
            var second = BitPackerPool.Get();
            first.Dispose();
            second.Dispose();
            SendBoth(1);
            if (destroy)
                Object.DestroyImmediate(_transport.gameObject);
            else
            {
                _transport.Disconnect();
                _transport.Disconnect();
            }

            using var a = BitPackerPool.Get();
            using var b = BitPackerPool.Get();
            using var c = BitPackerPool.Get();
            CollectionAssert.AreEquivalent(new[] { first, second }, new[] { a, b });
            Assert.AreNotSame(a, c);
            Assert.AreNotSame(b, c);
        }
    }
}
