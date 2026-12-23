#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class WebTransportLifecycleTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo Client = typeof(WebTransport).GetField("_client", Private);
        private readonly List<ConnectionState> _states = new();
        private readonly List<(DisconnectReason, ConnectionState)> _closed = new();
        private WebTransport _transport;

        [SetUp]
        public void SetUp()
        {
            _states.Clear();
            _closed.Clear();
            var go = new GameObject("Offline WebTransport");
            go.SetActive(false);
            _transport = go.AddComponent<WebTransport>();
            _transport.onConnectionState += (state, server) =>
            {
                if (!server) _states.Add(state);
            };
            _transport.onDisconnected += (_, reason, server) =>
            {
                if (!server) _closed.Add((reason, _transport.clientState));
            };
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                var client = Client.GetValue(_transport);
                if (client != null)
                {
                    _transport.Disconnect();
                    Handler<Action>(client, "onDisconnect")?.Invoke();
                }
            }
            finally
            {
                Object.DestroyImmediate(_transport.gameObject);
            }
        }

        private T Bind<T>(string method) where T : Delegate =>
            (T)typeof(WebTransport).GetMethod(method, Private).CreateDelegate(typeof(T), _transport);

        // Drive the real SimpleWeb subscriptions without calling Connect, which opens a
        // socket and starts a receive thread. The browser client requires a JS handle.
        private static T Handler<T>(object client, string name) where T : Delegate =>
            (T)Client.FieldType.GetField(name, Private).GetValue(client);

        private object OpenClient()
        {
            Bind<Action>("ConstructClient")();
            var client = Client.GetValue(_transport);
            Handler<Action>(client, "onConnect")();
            Assert.AreEqual(ConnectionState.Connected, _transport.clientState);
            return client;
        }

        private static IOException ReceiveError(SocketError error) =>
            new IOException("Receive failed", new SocketException((int)error));

        [Test]
        public void OnlyASingleHeartbeatByteIsHiddenAndPayloadSlicesStayIntact()
        {
            var client = OpenClient();
            var receive = Handler<Action<ArraySegment<byte>>>(client, "onData");
            var payloads = new List<ByteData>();
            _transport.onDataReceived += (_, data, server) =>
            {
                Assert.IsFalse(server);
                payloads.Add(data);
            };
            var bytes = new byte[] { 7, 0xFF, 42, 3 };
            receive(new ArraySegment<byte>(bytes, 1, 1));
            receive(new ArraySegment<byte>(bytes, 1, 2));
            Assert.AreEqual(1, payloads.Count);
            Assert.AreSame(bytes, payloads[0].data);
            Assert.AreEqual(1, payloads[0].offset);
            Assert.AreEqual(2, payloads[0].length);
        }

        [TestCase(SocketError.TimedOut)]
        [TestCase(SocketError.WouldBlock)]
        public void WrappedSocketTimeoutIsConsumedOnceAndDoesNotLeakIntoReconnect(SocketError error)
        {
            var client = OpenClient();
            var close = Handler<Action>(client, "onDisconnect");
            Handler<Action<Exception>>(client, "onError")(ReceiveError(error));
            close();
            close();
            CollectionAssert.AreEqual(new[]
            {
                ConnectionState.Connected, ConnectionState.Disconnecting, ConnectionState.Disconnected
            }, _states);
            Assert.AreEqual(1, _closed.Count);
            Assert.AreEqual((DisconnectReason.Timeout, ConnectionState.Disconnected), _closed[0]);

            var next = OpenClient();
            Handler<Action>(next, "onDisconnect")();
            Assert.AreEqual(2, _closed.Count);
            Assert.AreEqual((DisconnectReason.ClientRequest, ConnectionState.Disconnected), _closed[1]);
        }

        [Test]
        public void TimeoutCallbackCanOpenANewClientBeforeReturning()
        {
            var old = OpenClient();
            object next = null;
            _transport.onDisconnected += (_, reason, server) =>
            {
                if (server || reason != DisconnectReason.Timeout) return;
                Assert.IsNull(Handler<Action>(old, "onDisconnect"));
                next = OpenClient();
            };
            Handler<Action<Exception>>(old, "onError")(ReceiveError(SocketError.TimedOut));
            Handler<Action>(old, "onDisconnect")();
            Assert.NotNull(next);
            Assert.AreSame(next, Client.GetValue(_transport));
            Assert.AreEqual(ConnectionState.Connected, _transport.clientState);
            Assert.IsNull(Handler<Action<Exception>>(old, "onError"));
            Handler<Action>(next, "onDisconnect")();
            Assert.AreEqual(2, _closed.Count);
            Assert.AreEqual(DisconnectReason.ClientRequest, _closed[1].Item1);
        }

        [Test]
        public void ExplicitCloseOverridesEarlierAndLaterTimeoutErrorsAndSuppressesSends()
        {
            var client = OpenClient();
            var error = Handler<Action<Exception>>(client, "onError");
            int sent = 0;
            _transport.onDataSent += (_, _, _) => sent++;
            error(ReceiveError(SocketError.TimedOut));
            _transport.Disconnect();
            error(ReceiveError(SocketError.WouldBlock));
            _transport.SendToServer(new ByteData(new byte[] { 1 }, 0, 1));
            Assert.AreEqual(0, sent);
            Assert.IsEmpty(_closed);
            Handler<Action>(client, "onDisconnect")();
            Assert.AreEqual(1, _closed.Count);
            Assert.AreEqual((DisconnectReason.ClientRequest, ConnectionState.Disconnected), _closed[0]);
        }

        [UnityTest]
        public IEnumerator HeartbeatRenewsDeadlineThenIdleTimeoutDetachesBeforeLateClose()
        {
            typeof(WebTransport).GetField("_timeoutInSeconds", Private).SetValue(_transport, .15f);
            var client = OpenClient();
            var checkTimeout = Bind<Action>("CheckClientTimeout");
            var receive = Handler<Action<ArraySegment<byte>>>(client, "onData");
            yield return new WaitForSecondsRealtime(.2f);
            receive(new ArraySegment<byte>(new byte[] { 0xFF }));
            checkTimeout();
            Assert.AreEqual(ConnectionState.Connected, _transport.clientState);

            yield return new WaitForSecondsRealtime(.2f);
            _transport.UnityUpdate(0f);
            Assert.AreEqual(1, _closed.Count);
            Assert.AreEqual((DisconnectReason.Timeout, ConnectionState.Disconnected), _closed[0]);
            Assert.IsNull(Handler<Action>(client, "onDisconnect"));
            Assert.IsNull(Handler<Action<ArraySegment<byte>>>(client, "onData"));
            Assert.IsNull(Handler<Action>(client, "onConnect"));
            Assert.IsNull(Handler<Action<Exception>>(client, "onError"));
        }

        [Test]
        public void ServerConsumesTimeoutForOnlyTheAffectedConnectionAndAllowsIdReuse()
        {
            var connect = Bind<Action<int>>("OnClientConnectedToServer");
            var error = Bind<Action<int, Exception>>("OnServerError");
            var close = Bind<Action<int>>("OnClientDisconnectedFromServer");
            var closed = new List<(int, DisconnectReason)>();
            _transport.onDisconnected += (conn, reason, server) =>
            {
                Assert.IsTrue(server);
                closed.Add((conn.connectionId, reason));
            };
            connect(11);
            connect(12);
            error(11, ReceiveError(SocketError.TimedOut));
            close(12);
            close(11);
            connect(11);
            close(11);
            CollectionAssert.AreEqual(new[]
            {
                (12, DisconnectReason.ClientRequest), (11, DisconnectReason.Timeout),
                (11, DisconnectReason.ClientRequest)
            }, closed);
            Assert.IsEmpty(_transport.connections);
        }
    }
}
#endif
