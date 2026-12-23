using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class StatisticsLifecycleTests
    {
        private bool _runInBackground;
        private GameObject _host;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private NetworkVisibilityRuleSet _visibilityCopy;
        private NetworkManager _manager;
        private LocalTransport _transport;

        [UnitySetUp]
        public IEnumerator CreateManager()
        {
            _runInBackground = Application.runInBackground;
            _host = new GameObject("Statistics lifecycle");
            _host.SetActive(false);
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;
            _transport = _host.AddComponent<LocalTransport>();
            _manager = _host.AddComponent<NetworkManager>();
            _manager.startServerFlags = StartFlags.None;
            _manager.startClientFlags = StartFlags.None;
            _manager.transport = _transport;
            _manager.SetNetworkRules(_rules);
            _manager.SetPrefabProvider(_prefabs);
            var originalVisibility = _manager.visibilityRules;
            _host.SetActive(true);
            if (_manager.visibilityRules != originalVisibility)
                _visibilityCopy = _manager.visibilityRules;
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator DestroyManager()
        {
            try
            {
                _manager.enabled = true;
                if (_manager.isClient || _manager.clientState == ConnectionState.Connecting)
                    _manager.StopClient();
                if (_manager.isServer)
                    _manager.StopServer();
                yield return WaitForShutdown();
            }
            finally
            {
                NetworkPoolManager.RemovePool(_prefabs);
                Object.Destroy(_host);
                Object.Destroy(_prefabs);
                Object.Destroy(_rules);
                if (_visibilityCopy)
                    Object.Destroy(_visibilityCopy);
                _visibilityCopy = null;
                Application.runInBackground = _runInBackground;
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator LowTickHostSamplesTrafficAndRestartsClientWarmup()
        {
            _manager.tickRate = 8;
            var stats = _host.AddComponent<StatisticsManager>();
            stats.checkInterval = 0.1f;
            _manager.StartHost();
            yield return WaitForHost();
            Assert.IsTrue(stats.connectedServer && stats.connectedClient);

            // Drain packets sent before the observation window. At 8 Hz the probe rate
            // uses the 5 Hz minimum, with one probe allowed at the start of the window.
            _manager.ReceiveNow();
            int probes = 0;
            _manager.GetModule<PlayersBroadcaster>(true).Subscribe<StatisticsManager.PacketMessage>(
                (player, message, asServer) => probes++);
            float start = Time.unscaledTime;
            yield return WaitFor(() => stats.hasPingEstimate && stats.upload > 0 && stats.download > 0 &&
                probes >= 2 && Time.unscaledTime - start >= 1f, "ping warmup and traffic sample");
            Assert.LessOrEqual(probes, 1 + Mathf.FloorToInt((Time.unscaledTime - start + 0.001f) * 5f));

            _manager.StopClient();
            yield return WaitFor(() => _manager.clientState == ConnectionState.Disconnected, "client shutdown");
            Assert.IsTrue(stats.connectedServer);
            Assert.IsFalse(stats.connectedClient);
            Assert.IsFalse(stats.hasPingEstimate);
            Assert.AreEqual((0, 0, 0), (stats.ping, stats.jitter, stats.packetLoss));

            _manager.StartClient();
            yield return WaitFor(() => stats.connectedClient, "client restart");
            Assert.IsFalse(stats.hasPingEstimate);
            yield return WaitFor(() => stats.hasPingEstimate, "new ping warmup");
            _manager.StopClient();
            _manager.StopServer();
            yield return WaitForShutdown();
            Assert.IsFalse(stats.connectedServer || stats.connectedClient);
        }

        [UnityTest]
        public IEnumerator ClientFirstHostKeepsOneEchoWhileDisabledAndUnsubscribesOnDestroy()
        {
            var stats = _host.AddComponent<StatisticsManager>();
            _manager.StartClient();
            yield return WaitFor(() => _transport.clientState == ConnectionState.Connecting, "pending client");
            Assert.IsFalse(stats.connectedClient || stats.connectedServer);
            _manager.StartServer();
            yield return WaitForHost();
            Assert.IsTrue(stats.connectedClient && stats.connectedServer);

            AssertTransportSubscriptions(stats, 1);
            int echoes = 0;
            _manager.GetModule<PlayersBroadcaster>(false).Subscribe<StatisticsManager.PacketMessage>(
                (player, message, asServer) =>
                {
                    if (message.sequenceId == uint.MaxValue)
                        echoes++;
                });
            void Probe()
            {
                _manager.SendToServer(new StatisticsManager.PacketMessage { sequenceId = uint.MaxValue });
                _transport.ReceiveMessages(0f);
            }

            stats.enabled = false;
            Probe();
            Assert.AreEqual(1, echoes);
            stats.enabled = true;
            Probe();
            Assert.AreEqual(2, echoes);

            Object.Destroy(stats);
            yield return null;
            Probe();
            Assert.AreEqual(2, echoes);
            AssertTransportSubscriptions(stats, 0);
        }

        [UnityTest]
        public IEnumerator LateAttachmentDetectsOneStallAndRecoversOnClientTraffic()
        {
            _manager.StartHost();
            yield return WaitForHost();
            var stats = _host.AddComponent<StatisticsManager>();
            yield return WaitFor(() => stats.connectedServer && stats.connectedClient, "late attachment");
            AssertTransportSubscriptions(stats, 1);

            var changes = new List<(bool stalled, float elapsed)>();
            stats.onConnectionStalledChanged += (value, elapsed) => changes.Add((value, elapsed));
            // Stop the local receive pump while the statistics component keeps updating.
            _manager.enabled = false;
            yield return WaitFor(() => stats.isConnectionStalled, "connection stall");
            yield return null;
            Assert.AreEqual(1, changes.Count);
            Assert.IsTrue(changes[0].stalled);
            Assert.GreaterOrEqual(changes[0].elapsed, 2f);

            _manager.Send(_manager.localPlayer, new StatisticsManager.PacketMessage());
            _manager.ReceiveNow();
            Assert.IsFalse(stats.isConnectionStalled);
            Assert.AreEqual(2, changes.Count);
            Assert.AreEqual((false, 0f), changes[1]);
            _manager.enabled = true;
        }

        private void AssertTransportSubscriptions(StatisticsManager stats, int expected)
        {
            foreach (string eventName in new[] { nameof(LocalTransport.onDataReceived), nameof(LocalTransport.onDataSent) })
            {
                var field = typeof(LocalTransport).GetField(eventName, BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.IsNotNull(field, eventName);
                var handlers = ((Delegate)field.GetValue(_transport))?.GetInvocationList() ?? Array.Empty<Delegate>();
                // A destroyed Unity object still has a managed identity if an event retained it.
                Assert.AreEqual(expected, Array.FindAll(handlers, d => ReferenceEquals(d.Target, stats)).Length, eventName);
            }
        }

        private IEnumerator WaitForHost() =>
            WaitFor(() => _manager.isHost && _manager.isLocalPlayerReady && _manager.playerCount == 1, "host login");

        private IEnumerator WaitForShutdown() =>
            WaitFor(() => _manager.serverState == ConnectionState.Disconnected &&
                _manager.clientState == ConnectionState.Disconnected, "host shutdown");

        private static IEnumerator WaitFor(Func<bool> done, string phase)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 10;
            while (!done())
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                    Assert.Fail($"Timed out during {phase}.");
                yield return null;
            }
        }
    }
}
