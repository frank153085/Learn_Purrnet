using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class RawNetManagerLifecycleTests
    {
        private sealed class CountingTransport : LocalTransport, ITransport
        {
            internal readonly List<string> trace = new();

            void ITransport.ReceiveMessages(float delta)
            {
                trace.Add("receive");
                base.ReceiveMessages(delta);
            }

            void ITransport.SendMessages(float delta)
            {
                trace.Add("send");
                base.SendMessages(delta);
            }

            void ITransport.UnityUpdate(float delta)
            {
                trace.Add("poll");
                base.UnityUpdate(delta);
            }
        }

        private GameObject _host;
        private CountingTransport _transport;
        private RawNetManager _manager;

        [OneTimeSetUp]
        public void RegisterPackers() => NetworkManager.CallAllRegisters();

        [SetUp]
        public void SetUp()
        {
            _host = new GameObject("Raw host lifecycle");
            _host.SetActive(false);
            _transport = _host.AddComponent<CountingTransport>();
            _manager = _host.AddComponent<RawNetManager>();
            _manager.startServerFlags = _manager.startClientFlags = StartFlags.None;
            // RawNetManager exposes the transport as an inspector setting only.
            typeof(RawNetManager).GetField("_transport", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(_manager, _transport);
            _host.SetActive(true);
        }

        [TearDown]
        public void TearDown()
        {
            if (_manager.clientState != ConnectionState.Disconnected)
                _manager.StopClient();
            if (_manager.isServer)
                _manager.StopServer();
            Object.DestroyImmediate(_host);
        }

        private T Module<T>(bool server) where T : INetworkModule
        {
            Assert.IsTrue(_manager.TryGetModule<T>(out var module, server));
            return module;
        }

        private void Deliver(int value)
        {
            // RawNetManager does not automatically route the transport's data events to the broadcasters.
            using var data = BitPackerPool.Get();
            Packer<uint>.Write(data, Hasher.GetStableHashU32<int>());
            Packer<int>.Write(data, value);
            Module<BroadcastModule>(true).OnDataReceived(new Connection(1), data.ToByteData(), true);
            Module<BroadcastModule>(false).OnDataReceived(default, data.ToByteData(), false);
        }

        [Test]
        public void DuplicateSubscriptionsKeepOrderAndSingleRemovalAcrossRestart()
        {
            var server = new List<int>();
            var client = new List<int>();
            void First(Connection _, int value, bool asServer) => (asServer ? server : client).Add(value);
            void Last(Connection _, int value, bool asServer) => (asServer ? server : client).Add(-value);

            _manager.Subscribe<int>(First);
            _manager.Subscribe<int>(Last);
            _manager.StartHost();
            _manager.Subscribe<int>(First);
            Deliver(1);
            _manager.Unsubscribe<int>(First, true);
            Deliver(2);
            CollectionAssert.AreEqual(new[] { 1, -1, 1, -2, 2 }, server);
            CollectionAssert.AreEqual(new[] { 1, -1, 1, 2, -2, 2 }, client);

            var previous = _manager.broadcastModule;
            Assert.AreSame(Module<BroadcastModule>(true), previous);
            _manager.StopClient();
            _manager.StopServer();
            Assert.AreSame(previous, _manager.broadcastModule);
            _manager.StartHost();
            Assert.AreNotSame(previous, _manager.broadcastModule);
            server.Clear();
            client.Clear();
            Deliver(3);
            _manager.Unsubscribe<int>(First);
            Deliver(4);
            CollectionAssert.AreEqual(new[] { -3, 3, -4 }, server);
            CollectionAssert.AreEqual(new[] { 3, -3, 3, -4, 4 }, client);
        }

        [Test]
        public void RawDispatchKeepsItsCallbacksWhenSubscriptionsChange()
        {
            _manager.StartHost();
            var raw = Module<BroadcastModule>(false);
            var events = new List<string>();
            void Last(Connection _, int value, bool server) => events.Add("last" + value);
            void Added(Connection _, int value, bool server) => events.Add("added" + value);
            void First(Connection _, int value, bool server)
            {
                events.Add("first" + value);
                raw.Unsubscribe<int>(First);
                raw.Unsubscribe<int>(Last);
                raw.Subscribe<int>(Added);
                Deliver(2);
            }

            raw.Subscribe<int>(First);
            raw.Subscribe<int>(Last);
            Deliver(1);
            Deliver(3);
            CollectionAssert.AreEqual(new[] { "first1", "added2", "last1", "added3" }, events);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PlayerDispatchSeesSubscriptionChangesOnlyInLaterMessages(bool clearManager)
        {
            _manager.StartHost();
            var raw = Module<BroadcastModule>(false);
            var players = new PlayersBroadcaster(raw, null);
            var events = new List<string>();
            void Last(PlayerID _, int value, bool server) => events.Add("last" + value);
            void Added(PlayerID _, int value, bool server) => events.Add("added" + value);
            void First(PlayerID _, int value, bool server)
            {
                events.Add("first" + value);
                if (clearManager)
                    players.ClearManagerSubscriptions();
                else
                    players.Unsubscribe<int>(First);
                players.Subscribe<int>(Added);
                Deliver(2);
            }

            players.Enable(false);
            try
            {
                players.Subscribe<int>(First, clearManager);
                players.Subscribe<int>(Last);
                Deliver(1);
                Deliver(3);
                CollectionAssert.AreEqual(new[] { "first1", "last2", "added2", "last1", "last3", "added3" }, events);
            }
            finally
            {
                players.Disable(false);
            }
        }

        [UnityTest]
        public IEnumerator ClientPumpsUntilServerTicksTakeOver()
        {
            var trace = _transport.trace;
            _manager.onPreTick += server => trace.Add(server ? "server pre" : "client pre");
            _manager.onTick += server => trace.Add(server ? "server tick" : "client tick");
            _manager.onPostTick += server => trace.Add(server ? "server post" : "client post");

            _manager.StartClient();
            yield return WaitFor(() => trace.Contains("client post"));
            Assert.AreEqual(ConnectionState.Connecting, _manager.clientState);
            var clientTick = new[] { "client pre", "receive", "send", "client tick", "client post" };
            Assert.AreEqual(0, trace.Count % clientTick.Length);
            for (int i = 0; i < trace.Count; i++)
                Assert.AreEqual(clientTick[i % clientTick.Length], trace[i]);

            trace.Clear();
            _manager.StartServer();
            yield return WaitFor(() => trace.Contains("server post") && trace.Contains("client post"));
            int serverTicks = trace.FindAll(s => s == "server tick").Count;
            Assert.AreEqual(serverTicks, trace.FindAll(s => s == "receive").Count);
            Assert.AreEqual(serverTicks, trace.FindAll(s => s == "send").Count);
        }

        [UnityTest]
        public IEnumerator HostPumpsOnlyOnServerTicksAndReplacesBothBindingsOnRestart()
        {
            var actual = _transport.trace;
            var expected = new List<string>();
            _manager.onPreTick += server => actual.Add(server ? "server pre" : "client pre");
            _manager.onTick += server => actual.Add(server ? "server tick" : "client tick");
            _manager.onPostTick += server => actual.Add(server ? "server post" : "client post");
            _manager.StartHost();
            var serverTicks = Module<TickManager>(true);
            var clientTicks = Module<TickManager>(false);
            Assert.AreSame(serverTicks, _manager.tickModule);
            int servers = 0, clients = 0;
            serverTicks.onTick += () =>
            {
                servers++;
                expected.AddRange(new[] { "server pre", "receive", "send", "server tick", "server post" });
            };
            clientTicks.onTick += () =>
            {
                clients++;
                expected.AddRange(new[] { "client pre", "client tick", "client post" });
            };
            yield return WaitFor(() => servers >= 2 && clients >= 2);
            CollectionAssert.AreEqual(expected, actual);

            // Stop disconnects the transport. The existing tick modules run until the next registration.
            _manager.StopClient();
            _manager.StopServer();
            Assert.AreEqual(ConnectionState.Disconnected, _manager.serverState);
            Assert.AreEqual(ConnectionState.Disconnected, _manager.clientState);
            Assert.AreSame(serverTicks, Module<TickManager>(true));
            Assert.AreSame(clientTicks, Module<TickManager>(false));
            int stoppedServers = servers, stoppedClients = clients;
            yield return WaitFor(() => servers > stoppedServers && clients > stoppedClients);
            CollectionAssert.AreEqual(expected, actual);

            _manager.StartHost();
            var nextServer = Module<TickManager>(true);
            var nextClient = Module<TickManager>(false);
            Assert.AreNotSame(serverTicks, nextServer);
            Assert.AreNotSame(clientTicks, nextClient);
            actual.Clear();
            yield return WaitFor(() => nextServer.localTick >= 2 && nextClient.localTick >= 2);
            Assert.Contains("server tick", actual);
            Assert.Contains("client tick", actual);
            actual.Clear();
            int oldServers = servers, oldClients = clients;
            serverTicks.Update();
            clientTicks.Update();
            Assert.Greater(servers, oldServers);
            Assert.Greater(clients, oldClients);
            Assert.IsEmpty(actual, "Replaced tick managers must no longer forward callbacks or pump the transport.");
        }

        [UnityTest]
        public IEnumerator RepeatedFlushRequestsAddOneSendAndNoExtraReceive()
        {
            _manager.StartHost();
            var trace = _transport.trace;
            _manager.RequestSendFlushThisFrame();
            _manager.RequestSendFlushThisFrame();
            yield return WaitFor(() => trace.Contains("send"));
            yield return null;
            Assert.AreEqual(trace.FindAll(s => s == "receive").Count + 1, trace.FindAll(s => s == "send").Count);
            CollectionAssert.DoesNotContain(trace, "poll");
        }

        private static IEnumerator WaitFor(Func<bool> done)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 5;
            while (!done())
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Raw manager did not advance.");
                yield return null;
            }
        }
    }
}
