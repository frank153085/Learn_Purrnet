using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class NetworkIdentitySpawnLifecycleTests
    {
        private static string Side(bool server) => server ? "server" : "client";

        private sealed class Probe : NetworkIdentity
        {
            public readonly List<(string callback, bool full, bool server, bool client)> calls = new();

            public void Record(string callback) =>
                calls.Add((callback, isFullySpawned, IsSpawned(true), IsSpawned(false)));

            protected override void OnInitializeModules() =>
                RegisterModuleInternal("trace", nameof(TraceModule), new TraceModule(), true);

            protected override void OnEarlySpawn(bool asServer) => Record("early " + Side(asServer));
            protected override void OnEarlySpawn() => Record("early");
            protected override void OnSpawned(bool asServer) => Record("spawn " + Side(asServer));
            protected override void OnSpawned() => Record("spawn");
            protected override void OnDespawned(bool asServer) => Record("despawn " + Side(asServer));
            protected override void OnDespawned() => Record("despawn");
            protected override void OnPoolReset() => Record("reset");
            protected override void PromoteToServer() => Record("promote");
        }

        private sealed class TraceModule : NetworkModule
        {
            private void Record(string callback) => ((Probe)parent).Record("module " + callback);
            public override void OnEarlySpawn(bool asServer) => Record("early " + Side(asServer));
            public override void OnEarlySpawn() => Record("early");
            public override void OnSpawn(bool asServer) => Record("spawn " + Side(asServer));
            public override void OnSpawn() => Record("spawn");
            public override void OnDespawned(bool asServer) => Record("despawn " + Side(asServer));
            public override void OnDespawned() => Record("despawn");
            public override void OnPoolReset() => Record("reset");
            public override void PromoteToServer() => Record("promote");
        }

        private NetworkManager _manager;
        private NetworkRules _rules;
        private Probe _probe;
        private bool _runInBackground;

        [SetUp]
        public void SetUp()
        {
            _runInBackground = Application.runInBackground;
            var host = new GameObject("Spawn lifecycle");
            host.SetActive(false);
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            var transport = host.AddComponent<LocalTransport>();
            _manager = host.AddComponent<NetworkManager>();
            _manager.transport = transport;
            _manager.startServerFlags = _manager.startClientFlags = StartFlags.None;
            _manager.SetNetworkRules(_rules);
            host.SetActive(true);

            var go = new GameObject("Spawn probe");
            go.SetActive(false);
            _probe = go.AddComponent<Probe>();
        }

        [TearDown]
        public void TearDown()
        {
            _probe.ResetIdentity();
            Object.DestroyImmediate(_probe.gameObject);
            Object.DestroyImmediate(_manager.gameObject);
            Object.DestroyImmediate(_rules);
            Application.runInBackground = _runInBackground;
        }

        private void Expect(bool full, bool server, bool client, params string[] callbacks)
        {
            Assert.AreEqual(callbacks.Length, _probe.calls.Count);
            for (int i = 0; i < callbacks.Length; i++)
                Assert.AreEqual((callbacks[i], full, server, client), _probe.calls[i], $"callback {i}");
            _probe.calls.Clear();
        }

        private void BindHost()
        {
            _probe.SetIdentity(_manager, null, default, true, true);
            _probe.TriggerEarlySpawnEvent(true);
            _probe.TriggerEarlySpawnEvent(false);
            Expect(false, true, true, "early server", "module early server", "early", "module early",
                "early client", "module early client");
        }

        [Test]
        public void QueuedExceptionLogsOnceAndDrainsInOrderBeforeSharedSpawn()
        {
            BindHost();
            _probe.QueueOnSpawned(() =>
            {
                _probe.Record("A");
                throw new System.InvalidOperationException("queued work");
            });
            _probe.QueueOnSpawned(() =>
            {
                _probe.Record("B");
                _probe.QueueOnSpawned(() => _probe.Record("D"));
            });
            _probe.QueueOnSpawned(() => _probe.Record("C"));

            LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: queued work"));
            _probe.TriggerSpawnEvent(true);
            Expect(false, true, true, "spawn server", "module spawn server", "A", "B", "C", "D",
                "spawn", "module spawn");
            Assert.IsTrue(_probe.isFullySpawned);

            _probe.TriggerSpawnEvent(false);
            Expect(true, true, true, "spawn client", "module spawn client");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void FirstRoleDrainsTheQueueBeforeSharedSpawnAndBeforeBecomingFullySpawned()
        {
            BindHost();
            _probe.QueueOnSpawned(() =>
            {
                _probe.Record("first");
                _probe.QueueOnSpawned(() => _probe.Record("nested"));
            });
            _probe.QueueOnSpawned(() => _probe.Record("second"));
            _probe.TriggerSpawnEvent(true);
            Expect(false, true, true, "spawn server", "module spawn server", "first", "second", "nested",
                "spawn", "module spawn");
            Assert.IsTrue(_probe.isFullySpawned);
            _probe.TriggerSpawnEvent(false);
            Expect(true, true, true, "spawn client", "module spawn client");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RejoiningOneHostRoleRepeatsSharedEarlySpawnButNotSharedSpawn(bool server)
        {
            BindHost();
            _probe.TriggerSpawnEvent(true);
            _probe.TriggerSpawnEvent(false);
            var module = _probe.modules[0];
            _probe.calls.Clear();
            var role = Side(server);
            _probe.TriggerDespawnEvent(server);
            _probe.TriggerDespawnEvent(server);
            Expect(true, true, true, "despawn " + role, "module despawn " + role);
            Assert.IsFalse(_probe.IsSpawned(server));
            Assert.IsTrue(_probe.IsSpawned(!server));
            Assert.IsTrue(_probe.isFullySpawned);

            _probe.QueueOnSpawned(() => _probe.Record("pending"));
            _probe.SetIdentity(_manager, null, default, server, false);
            _probe.TriggerEarlySpawnEvent(server);
            Expect(true, true, true, "early " + role, "module early " + role, "early", "module early");
            _probe.TriggerSpawnEvent(server);
            Expect(true, true, true, "spawn " + role, "module spawn " + role);
            Assert.AreSame(module, _probe.modules[0]);

            _probe.TriggerDespawnEvent(false);
            Expect(true, true, true, "despawn client", "module despawn client");
            _probe.TriggerDespawnEvent(true);
            Expect(false, true, false, "despawn server", "module despawn server", "despawn", "module despawn");
            Assert.IsFalse(_probe.isSpawned);
            Assert.IsEmpty(_probe.modules);
            _probe.SetIdentity(_manager, null, default, true, false);
            _probe.TriggerSpawnEvent(true);
            Expect(false, true, false, "spawn server", "module spawn server", "pending", "spawn", "module spawn");
        }

        [Test]
        public void PoolResetNotifiesBeforeClientThenServerDespawnAndDropsQueuedWork()
        {
            BindHost();
            _probe.TriggerSpawnEvent(true);
            _probe.TriggerSpawnEvent(false);
            _probe.calls.Clear();
            _probe.QueueOnSpawned(() => _probe.Record("stale"));
            _probe.ResetIdentity();
            CollectionAssert.AreEqual(new[]
            {
                ("reset", true, true, true), ("module reset", true, true, true),
                ("despawn client", true, true, true), ("module despawn client", true, true, true),
                ("despawn server", false, true, false), ("module despawn server", false, true, false),
                ("despawn", false, true, false), ("module despawn", false, true, false)
            }, _probe.calls);
            Assert.IsTrue(_probe.isInPool);
            Assert.IsFalse(_probe.isSpawned || _probe.isFullySpawned);
            Assert.IsNull(_probe.networkManager);
            _probe.calls.Clear();
            BindHost();
            Assert.IsFalse(_probe.isInPool);
            _probe.QueueOnSpawned(() => _probe.Record("fresh"));
            _probe.TriggerSpawnEvent(true);
            Expect(false, true, true, "spawn server", "module spawn server", "fresh", "spawn", "module spawn");
            _probe.TriggerSpawnEvent(false);
        }

        [Test]
        public void PromotionCallbacksObserveTheCompletedServerSpawn()
        {
            _probe.SetIdentity(_manager, null, default, false, false);
            _probe.TriggerEarlySpawnEvent(false);
            _probe.TriggerSpawnEvent(false);
            _probe.calls.Clear();
            _probe.TriggerDespawnEvent(false);
            Expect(false, false, true, "despawn client", "module despawn client", "despawn", "module despawn");
            _probe.SetIdentity(_manager, null, default, true, false);
            _probe.TriggerEarlySpawnEvent(true);
            _probe.TriggerSpawnEvent(true);
            Expect(false, true, false, "early server", "module early server", "early", "module early",
                "spawn server", "module spawn server", "spawn", "module spawn");
            _probe.TriggerPromoteToServer();
            Expect(true, true, false, "promote", "module promote");
        }
    }
}
