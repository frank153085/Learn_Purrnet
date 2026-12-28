using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using PurrNet.Transports;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class TransportSessionBoundaryTests
    {
        private GameObject _go;

        [SetUp]
        public void Create()
        {
            _go = new GameObject("Offline transport session");
            _go.SetActive(false);
        }

        [TearDown]
        public void Destroy() => Object.DestroyImmediate(_go);

        [TestCase(false)]
        [TestCase(true)]
        public void CancellingLocalStartupFromStateNotificationAllowsRetry(bool server)
        {
            var local = _go.AddComponent<LocalTransport>();
            int opened = 0;
            bool cancel = true;
            local.onConnected += (_, _) => opened++;
            local.onConnectionState += (state, asServer) =>
            {
                if (!cancel || state != ConnectionState.Connecting || server != asServer)
                    return;
                cancel = false;
                if (server) local.StopListening();
                else local.Disconnect();
            };
            local.Listen(0);
            local.Connect("", 0);
            Assert.AreEqual(0, opened);
            Assert.AreEqual(ConnectionState.Disconnected, server ? local.listenerState : local.clientState);
            if (server) local.Listen(0);
            else local.Connect("", 0);
            Assert.AreEqual(2, opened);
        }

        [Test]
        public void CompositeRetiresChildRoutesAcrossReconnectAndRelisten()
        {
            var local = _go.AddComponent<LocalTransport>();
            var composite = _go.AddComponent<CompositeTransport>();
            typeof(CompositeTransport).GetField("_transports", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(composite, new GenericTransport[] { local });

            int clientOpens = 0;
            var sent = new List<Connection>();
            composite.onConnected += (_, server) => { if (!server) clientOpens++; };
            composite.onDataSent += (connection, _, server) => { if (server) sent.Add(connection); };
            composite.StartServerInternalOnly();
            composite.Connect("", 0);
            var original = composite.connections[0];
            composite.Disconnect();
            composite.Connect("", 0);
            var second = composite.connections[0];
            composite.StopListening();
            composite.StartServerInternalOnly();
            composite.Connect("", 0);
            var current = composite.connections[0];
            Assert.AreEqual(3, clientOpens);
            foreach (var stale in new[] { original, second, default, new Connection(-1) })
            {
                Assert.IsFalse(composite.FlushConnection(stale, true));
                Assert.AreEqual(8192, composite.GetMTU(stale, Channel.ReliableOrdered, true));
                composite.SendToClient(stale, ByteData.empty);
                composite.CloseConnection(stale);
            }
            Assert.AreEqual(ConnectionState.Connected, composite.clientState);
            composite.SendToClient(current, new ByteData(new byte[] { 1 }));
            CollectionAssert.AreEqual(new[] { current }, sent);
            composite.StopListening();
        }

        [Test]
        public void CancellingWebListenerBeforeConstructionNeverStartsAServer()
        {
            var web = _go.AddComponent<WebTransport>();
            web.onConnectionState += (state, server) =>
            {
                if (server && state == ConnectionState.Connecting)
                    web.StopListening();
            };
            web.Listen(0);
            web.Listen(0);
            Assert.AreEqual(ConnectionState.Disconnected, web.listenerState);
        }

        [Test]
        public void CancelledProbeRetiresTheClientOnceAndAcceptsAnotherPing()
        {
            var local = _go.AddComponent<LocalTransport>();
            int closes = 0;
            local.onConnectionState += (state, server) =>
            {
                if (!server && state == ConnectionState.Disconnected) ++closes;
            };
            var cancelled = local.Ping(new System.Threading.CancellationToken(true));
            Assert.IsTrue(cancelled.IsCompleted);
            Assert.AreEqual("Cancelled.", cancelled.Result.error);
            Assert.AreEqual(1, closes);
            Assert.IsFalse(local.isPinging);
            local.Listen(0);
            var retry = local.Ping();
            Assert.IsTrue(retry.IsCompleted);
            Assert.IsTrue(retry.Result.success);
            Assert.AreEqual(2, closes);
        }

        [Test]
        public void ProbeReleasesItsSlotEvenWhenDisconnectNotificationThrows()
        {
            var local = _go.AddComponent<LocalTransport>();
            local.Listen(0);
            int closes = 0;
            local.onDisconnected += (_, _, server) =>
            {
                if (!server && ++closes == 1) throw new InvalidOperationException("disconnect");
            };
            var ping = local.Ping();
            Assert.IsTrue(ping.IsCompleted);
            Assert.Throws<InvalidOperationException>(() => ping.GetAwaiter().GetResult());
            Assert.IsFalse(local.isPinging);
            Assert.AreEqual(ConnectionState.Disconnected, local.clientState);
            var retry = local.Ping();
            Assert.IsTrue(retry.IsCompleted);
            Assert.IsTrue(retry.Result.success);
            Assert.AreEqual(2, closes);
        }

        [Test]
        public void ResetAndNestedSendRespectTheOuterFragmentLease()
        {
            using var layer = new FragmentationLayer();
            int packets = 0;
            layer.Send(new ByteData(new byte[37]), 20, packet =>
            {
                ++packets;
                var copy = packet.Duplicate();
                layer.Send(new ByteData(new byte[] { 99 }), 20, _ => { });
                Assert.AreEqual(copy, packet);
                layer.Reset();
            });
            Assert.AreEqual(1, packets);
            Assert.IsFalse(layer.Receive(new ByteData(new byte[5], 4, 2), out _));
        }

        [Test]
        public void ConflictingAndMalformedPartsCannotPoisonAPendingMessage()
        {
            using var layer = new FragmentationLayer();
            var parts = new List<ByteData>();
            var original = new ByteData(new byte[37]);
            layer.Send(original, 20, packet => parts.Add(packet.Duplicate()));
            Assert.IsFalse(layer.Receive(parts[1], out _));

            var conflict = parts[0].Duplicate();
            conflict.data[conflict.offset + 5] = 38; // Valid shape, different length for this message.
            conflict.data[conflict.offset + 13] = 99;
            Assert.IsFalse(layer.Receive(conflict, out _));
            var invalid = parts[0].Duplicate();
            invalid.data[invalid.offset + 11] = invalid.data[invalid.offset + 12];
            Assert.IsFalse(layer.Receive(invalid, out _));
            Assert.AreEqual(1, layer.pendingCount);
            Assert.AreEqual(original.length, layer.pendingBytes);

            for (int i = parts.Count - 1; i > 0; --i)
                Assert.IsFalse(layer.Receive(parts[i], out _));
            Assert.IsTrue(layer.Receive(parts[0], out var complete));
            Assert.AreEqual(original, complete);
            Assert.AreEqual(0, layer.pendingCount);
            Assert.AreEqual(0, layer.pendingBytes);
        }

        [Test]
        public void CompletedSequenceSupersedesFragmentsOnItsStreamOnly()
        {
            using var layer = new FragmentationLayer();
            var pieces = new List<ByteData>();
            var large = new ByteData(new byte[37]);
            layer.SendSequenced(large, 20, packet => pieces.Add(packet.Duplicate()));
            Assert.IsFalse(layer.Receive(1, 0, true, pieces[0], out _));
            Assert.IsFalse(layer.Receive(1, 1, true, pieces[0], out _));
            Assert.AreEqual(large.length * 2, layer.pendingBytes);

            ByteData latest = default;
            layer.SendSequenced(new ByteData(new byte[] { 9 }), 20, packet => latest = packet.Duplicate());
            Assert.IsTrue(layer.Receive(1, 0, true, latest, out _));
            Assert.IsFalse(layer.Receive(1, 0, true, latest, out _));
            Assert.IsFalse(layer.Receive(1, 0, true, pieces[1], out _));
            Assert.AreEqual(large.length, layer.pendingBytes);
            for (var i = 1; i < pieces.Count; i++)
                Assert.AreEqual(i == pieces.Count - 1, layer.Receive(1, 1, true, pieces[i], out _));
            Assert.AreEqual(0, layer.pendingBytes);
            Assert.AreEqual(0, layer.pendingCount);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ExpiryReleasesBudgetBeforeCallbackAndAcceptsReentrantFragments(bool throws)
        {
            using var layer = new FragmentationLayer();
            var fragments = new List<ByteData>();
            var bytes = new byte[37];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)i;
            var message = new ByteData(bytes, 2, 31);
            layer.Send(message, 20, packet => fragments.Add(packet.Duplicate()));
            Assert.IsFalse(layer.Receive(fragments[0], out _));
            int drops = 0;
            layer.onMessageDropped = info =>
            {
                ++drops;
                Assert.AreEqual(FragmentDropReason.Expired, info.reason);
                Assert.AreEqual(0x05040302u, info.firstWord);
                Assert.AreEqual(0, layer.pendingBytes);
                Assert.IsFalse(layer.Receive(fragments[0], out _));
                if (throws) throw new InvalidOperationException();
            };
            if (throws) Assert.Throws<InvalidOperationException>(() => layer.CleanupStale(0));
            else layer.CleanupStale(0);
            Assert.AreEqual(1, drops);
            Assert.AreEqual(message.length, layer.pendingBytes);
            Assert.IsFalse(layer.Receive(fragments[0], out _));
            for (int i = fragments.Count - 1; i > 1; --i)
                Assert.IsFalse(layer.Receive(fragments[i], out _));
            Assert.IsTrue(layer.Receive(fragments[1], out var assembled));
            Assert.AreEqual(message, assembled);
            Assert.AreEqual(0, layer.pendingCount);
            Assert.AreEqual(0, layer.pendingBytes);
        }

        [Test]
        public void ReentrantRelayJoinsKeepTheirReaderAndIgnoreMalformedAndDuplicateIds()
        {
            var transport = _go.AddComponent<PurrTransport>();
            var join = (Action<ArraySegment<byte>>)typeof(PurrTransport)
                .GetMethod("OnRelayClientsConnected", BindingFlags.Instance | BindingFlags.NonPublic)
                .CreateDelegate(typeof(Action<ArraySegment<byte>>), transport);
            var connected = new List<int>();
            transport.onConnected += (conn, _) =>
            {
                connected.Add(conn.connectionId);
                if (conn.connectionId == 3)
                    join(new byte[] { 0, 4, 0, 0, 0 });
            };
            join(new byte[] { 0, 7, 0, 0, 0, 1 });
            join(new ArraySegment<byte>(new byte[] { 90, 0, 3, 0, 0, 0, 5, 0, 0, 0, 90 }, 1, 9));
            join(new byte[] { 0, 5, 0, 0, 0 });
            CollectionAssert.AreEqual(new[] { 3, 4, 5 }, connected);
        }

        [Test]
        public void RelayFinishDoesNotDisconnectReplacementStartedFromCallback()
        {
            var transport = _go.AddComponent<PurrTransport>();
            var channel = new PurrTransport.RelayChannel(true);
            transport.onConnectionState += (state, _) =>
            {
                if (state == ConnectionState.Disconnecting)
                    channel.SetState(transport, ConnectionState.Connecting);
            };
            channel.SetState(transport, ConnectionState.Connected);
            channel.FinishDisconnect(transport);
            Assert.AreEqual(ConnectionState.Connecting, channel.state);
        }

#if !UNITY_WEBGL || UNITY_EDITOR
        private sealed class Peer : IPurrWebRtcPeer
        {
            public event Action onConnect;
            public event Action onDisconnect;
            public event Action<ArraySegment<byte>> onData;
            public event Action<Exception> onError { add { } remove { } }
            public event Action<string> onSignal { add { } remove { } }
            public bool isConnected { get; private set; }
            public byte receivedDeliveryMethod => 2;
            public bool throwOnClose;
            public bool detached => onConnect == null && onDisconnect == null && onData == null;
            public Action poll;
            public void ConnectPeer(bool initiator, string iceServersJson)
            {
                isConnected = true;
                onConnect?.Invoke();
            }
            public void Disconnect()
            {
                isConnected = false;
                onDisconnect?.Invoke();
                if (throwOnClose) throw new InvalidOperationException("Close failed");
            }
            public void Receive(ArraySegment<byte> data) => onData?.Invoke(data);
            public void Send(ArraySegment<byte> data, byte deliveryMethod) { }
            public void ReceiveSignal(string signal) { }
            public void ProcessMessageQueue() => poll?.Invoke();
        }

        private static ArraySegment<byte> Signal(string type, int id) =>
            Encoding.UTF8.GetBytes($"\u0007{{\"type\":\"{type}\",\"token\":\"t\",\"clientId\":{id},\"direct\":true}}");

        [Test]
        public void ReentrantPollingAndFailedClosePreserveReliableDataAndDetachAllPeers()
        {
            var transport = _go.AddComponent<PurrTransport>();
            transport.attemptDirectConnection = true;
            var sessions = new PurrTransport.WebRtcSessions(transport);
            var first = new Peer { throwOnClose = true };
            var second = new Peer();
            var previous = PurrWebRtcPeerProvider.nativeFactory;
            try
            {
                PurrWebRtcPeerProvider.nativeFactory = () => first;
                sessions.HandleSignal(Signal("introduce", 7), true);
                PurrWebRtcPeerProvider.nativeFactory = () => second;
                sessions.HandleSignal(Signal("introduce", 9), true);
                var payload = new byte[] { 0, 1, 2, 3 };
                first.Receive(new ArraySegment<byte>(payload, 1, 2));
                payload[1] = 8;
                sessions.HandleSignal(Signal("commit", 7), true);
                CollectionAssert.AreEqual(new byte[] { 1, 2 }, sessions.TakePendingHostData(7)[0]);
                int polls = 0;
                first.poll = () => { if (++polls == 1) sessions.Poll(); };
                sessions.Poll();
                Assert.AreEqual(1, polls);
                Assert.Throws<InvalidOperationException>(() => sessions.Clear(true));
                Assert.IsTrue(first.detached && second.detached);
                Assert.IsFalse(first.isConnected || second.isConnected);
            }
            finally
            {
                PurrWebRtcPeerProvider.nativeFactory = previous;
                first.throwOnClose = false;
                sessions.Clear(true);
            }
        }
#endif
    }
}
