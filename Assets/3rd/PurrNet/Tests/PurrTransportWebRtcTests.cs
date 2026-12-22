#if !UNITY_WEBGL || UNITY_EDITOR
using System;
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

            public void ConnectPeer(bool initiator, string iceServersJson)
            {
                isConnected = true;
                onConnect?.Invoke();
            }

            public void Disconnect()
            {
                isConnected = false;
                onDisconnect?.Invoke();
            }

            public void Receive(params byte[] data) => onData?.Invoke(data);
            public void Send(ArraySegment<byte> data, byte deliveryMethod) => sent++;
            public void ReceiveSignal(string signal) { }
            public void ProcessMessageQueue() { }
        }

        private static ArraySegment<byte> Signal(string type, string token) =>
            Encoding.UTF8.GetBytes($"\u0007{{\"type\":\"{type}\",\"token\":\"{token}\",\"clientId\":7,\"direct\":true}}");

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
