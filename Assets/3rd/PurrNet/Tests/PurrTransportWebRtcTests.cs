#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using System.Reflection;
using System.Text;
using NUnit.Framework;
using PurrNet.Transports;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class PurrTransportWebRtcTests
    {
        private sealed class Peer : IPurrWebRtcPeer
        {
            public event Action onConnect;
            public event Action onDisconnect;
            public event Action<ArraySegment<byte>> onData;
            public event Action<Exception> onError { add { } remove { } }
            public event Action<string> onSignal { add { } remove { } }
            public bool isConnected { get; private set; }
            public byte receivedDeliveryMethod => 2;
            public int sent;
            public int disconnects;
            public int receivedSignals;
            public bool rejectSignal;

            public void ConnectPeer(bool initiator, string iceServersJson)
            {
                isConnected = true;
                onConnect?.Invoke();
            }

            public void Disconnect()
            {
                disconnects++;
                isConnected = false;
                onDisconnect?.Invoke();
            }

            public void Receive(params byte[] data) => onData?.Invoke(data);
            public void Send(ArraySegment<byte> data, byte deliveryMethod) => sent++;
            public void ReceiveSignal(string signal)
            {
                receivedSignals++;
                if (rejectSignal)
                    throw new InvalidOperationException("Peer rejected signal");
            }
            public void ProcessMessageQueue() { }
        }

        private static ArraySegment<byte> Signal(string type, string token) =>
            Encoding.UTF8.GetBytes($"\u0007{{\"type\":\"{type}\",\"token\":\"{token}\",\"clientId\":7,\"direct\":true}}");

        [TestCase(false)]
        [TestCase(true)]
        public void ClientCloseRetiresResourcesAfterPeerOrObserverFailure(bool failPeer)
        {
            var previous = PurrWebRtcPeerProvider.nativeFactory;
            var go = new GameObject("WebRTC client cleanup");
            go.SetActive(false);
            try
            {
                var transport = go.AddComponent<PurrTransport>();
                const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                typeof(PurrTransport).GetField("_hasHostingMode", flags).SetValue(transport, true);
                JsonUtility.FromJsonOverwrite("{\"_hostingMode\":0}", transport);
                transport.attemptDirectConnection = true;
                var peer = new Peer();
                PurrWebRtcPeerProvider.nativeFactory = () => peer;
                var sessions = (PurrTransport.WebRtcSessions)typeof(PurrTransport).GetProperty("webRtc", flags).GetValue(transport);
                var channel = (PurrTransport.RelayChannel)typeof(PurrTransport).GetField("_clientChannel", flags).GetValue(transport);
                channel.Open(transport);
                channel.SetState(transport, ConnectionState.Connected);
                sessions.HandleSignal(Signal("introduce", "client"), false);
                if (failPeer) peer.onDisconnect += () => throw new InvalidOperationException("peer");
                int notified = 0;
                transport.onDisconnected += (_, _, _) =>
                {
                    notified++;
                    transport.Disconnect();
                    if (!failPeer) throw new InvalidOperationException("observer");
                };

                var error = Assert.Throws<InvalidOperationException>(() => transport.Disconnect());
                Assert.AreEqual(failPeer ? "peer" : "observer", error.Message);
                Assert.AreEqual(ConnectionState.Disconnected, transport.clientState);
                Assert.IsNull(channel.web);
                Assert.IsFalse(sessions.hasHost);
                transport.Disconnect();
                Assert.AreEqual(1, notified);
                Assert.AreEqual(1, peer.disconnects);
            }
            finally
            {
                PurrWebRtcPeerProvider.nativeFactory = previous;
                Object.Destroy(go);
            }
        }

        [Test]
        public void FailedClientNegotiationWaitsForRelayDecisionAndIgnoresFurtherSignals()
        {
            var previous = PurrWebRtcPeerProvider.nativeFactory;
            var go = new GameObject("WebRTC negotiation failure");
            go.SetActive(false);
            try
            {
                var transport = go.AddComponent<PurrTransport>();
                transport.attemptDirectConnection = true;
                var peer = new Peer { rejectSignal = true };
                PurrWebRtcPeerProvider.nativeFactory = () => peer;
                var sessions = new PurrTransport.WebRtcSessions(transport);
                sessions.HandleSignal(Signal("introduce", "waiting"), false);
                var signal = Encoding.UTF8.GetBytes(
                    "\u0007{\"type\":\"signal\",\"token\":\"waiting\",\"clientId\":7,\"signal\":\"sample\"}");
                sessions.HandleSignal(signal, false);
                sessions.HandleSignal(signal, false);
                Assert.AreEqual(1, peer.receivedSignals);
                Assert.AreEqual(1, peer.disconnects, "Synchronous disconnect must not fail the peer again");
                Assert.IsTrue(sessions.clientPending);
                Assert.IsFalse(sessions.clientDirect);

                sessions.HandleSignal(Encoding.UTF8.GetBytes(
                    "\u0007{\"type\":\"commit\",\"token\":\"waiting\",\"clientId\":7,\"direct\":false}"), false);
                Assert.IsFalse(sessions.hasHost);
                Assert.IsFalse(sessions.clientPending);
                Assert.AreEqual(2, peer.disconnects);
            }
            finally
            {
                PurrWebRtcPeerProvider.nativeFactory = previous;
                Object.Destroy(go);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void HostClearPreservesTheClientAndAReentrantReplacement(bool throwOnDisconnect)
        {
            var previous = PurrWebRtcPeerProvider.nativeFactory;
            var go = new GameObject("WebRTC role cleanup");
            go.SetActive(false);
            try
            {
                var transport = go.AddComponent<PurrTransport>();
                transport.attemptDirectConnection = true;
                var old = new Peer();
                var client = new Peer();
                var replacement = new Peer();
                var peers = new[] { old, client, replacement };
                int opened = 0;
                PurrWebRtcPeerProvider.nativeFactory = () => peers[opened++];
                var sessions = new PurrTransport.WebRtcSessions(transport);
                sessions.HandleSignal(Signal("introduce", "old"), true);
                old.Receive(1);
                sessions.HandleSignal(Signal("introduce", "client"), false);
                sessions.HandleSignal(Signal("commit", "client"), false);
                old.onDisconnect += () =>
                {
                    sessions.Clear(true);
                    sessions.HandleSignal(Signal("introduce", "new"), true);
                    replacement.Receive(2);
                    sessions.HandleSignal(Signal("commit", "new"), true);
                    if (throwOnDisconnect)
                        throw new InvalidOperationException("Disconnect failed");
                };

                if (throwOnDisconnect)
                    Assert.Throws<InvalidOperationException>(() => sessions.Clear(true));
                else
                    sessions.Clear(true);

                old.Receive(3);
                Assert.AreEqual(3, opened);
                Assert.AreEqual(1, old.disconnects);
                Assert.IsTrue(sessions.clientDirect);
                Assert.AreEqual(0, client.disconnects);
                Assert.IsTrue(sessions.IsDirect(7));
                var pending = sessions.TakePendingHostData(7);
                Assert.AreEqual(1, pending.Count);
                CollectionAssert.AreEqual(new byte[] { 2 }, pending[0]);

                sessions.Clear(false);
                Assert.IsFalse(sessions.hasHost);
                Assert.AreEqual(1, client.disconnects);
                Assert.IsTrue(sessions.IsDirect(7));
                sessions.Clear(true);
                Assert.AreEqual(1, replacement.disconnects);
            }
            finally
            {
                PurrWebRtcPeerProvider.nativeFactory = previous;
                Object.Destroy(go);
            }
        }

        [Test]
        public void DirectPeerRequiresMatchingCommitAndBuffersReliableDataUntilJoin()
        {
            var previous = PurrWebRtcPeerProvider.nativeFactory;
            var go = new GameObject("Offline WebRTC test");
            go.SetActive(false);
            try
            {
                var transport = go.AddComponent<PurrTransport>();
                transport.attemptDirectConnection = true;
                var peer = new Peer();
                PurrWebRtcPeerProvider.nativeFactory = () => peer;
                var sessions = new PurrTransport.WebRtcSessions(transport);
                var client = new Connection(7);

                sessions.HandleSignal(Signal("introduce", "first"), true);
                peer.Receive(1, 2);
                sessions.HandleSignal(Signal("commit", "stale"), true);
                Assert.IsFalse(sessions.TrySend(client, ByteData.empty, Channel.ReliableOrdered, true));

                sessions.HandleSignal(Signal("commit", "first"), true);
                peer.Receive(3);
                var queued = sessions.TakePendingHostData(7);
                Assert.AreEqual(2, queued.Count);
                CollectionAssert.AreEqual(new byte[] { 1, 2 }, queued[0]);
                CollectionAssert.AreEqual(new byte[] { 3 }, queued[1]);
                Assert.IsNull(sessions.TakePendingHostData(7));
                Assert.IsTrue(sessions.TrySend(client, ByteData.empty, Channel.ReliableOrdered, true));
                Assert.AreEqual(1, peer.sent);

                sessions.Reject(7);
                Assert.IsFalse(peer.isConnected);
                Assert.IsTrue(sessions.IsRejected(7));
                sessions.ClientLeft(7);
                Assert.IsFalse(sessions.IsRejected(7));
            }
            finally
            {
                PurrWebRtcPeerProvider.nativeFactory = previous;
                Object.Destroy(go);
            }
        }
    }
}
#endif
