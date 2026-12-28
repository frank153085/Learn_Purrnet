using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PurrNet.Packing;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class NetworkIdentityModuleRegistryTests
    {
        private sealed class Probe : NetworkIdentity
        {
            public readonly List<string> calls = new();

            protected override void OnInitializeModules()
            {
                var first = new TraceModule();
                RegisterModuleInternal("first", nameof(TraceModule), first, true);
                first.RegisterModuleInternal("missing", nameof(TraceModule), null, false);
                first.RegisterModuleInternal("second", nameof(TraceModule), new TraceModule(), false);
            }

            protected override void OnSerialize(BitPacker packer) => calls.Add("write identity");
            protected override void OnDeserialize(BitPacker packer) => calls.Add("read identity");
            protected override void OnPoolReset() => calls.Add("reset identity");
        }

        private sealed class TraceModule : NetworkModule
        {
            private void Record(string phase) => ((Probe)parent).calls.Add(phase + " " + name);
            public override void OnInitializeModules() => Record("init");
            public override void OnSerialize(BitPacker packer) => Record("write");
            public override void OnDeserialize(BitPacker packer) => Record("read");
            public override void OnPoolReset() => Record("reset");
            public override void OnDespawned() => Record("despawn");
        }

        private NetworkManager _manager;
        private NetworkRules _rules;
        private Probe _probe;
        private bool _runInBackground;

        [SetUp]
        public void SetUp()
        {
            _runInBackground = Application.runInBackground;
            var host = new GameObject("Module registry tests");
            host.SetActive(false);
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            var transport = host.AddComponent<LocalTransport>();
            _manager = host.AddComponent<NetworkManager>();
            _manager.transport = transport;
            _manager.startServerFlags = _manager.startClientFlags = StartFlags.None;
            _manager.SetNetworkRules(_rules);
            host.SetActive(true);

            var go = new GameObject("Module probe");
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

        private void Spawn(bool server)
        {
            _probe.SetIdentity(_manager, null, default, server, false);
            _probe.TriggerSpawnEvent(server);
        }

        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public void ControllerForwardsExplicitRoleEvenBeforeSpawn(bool ownerHasAuthority, bool asServer)
        {
            var module = new NetworkModule();
            Assert.IsFalse(module.IsController(ownerHasAuthority, asServer));
            _probe.RegisterModuleInternal("role", nameof(NetworkModule), module, true);
            Assert.IsFalse(_probe.isSpawned);
            Assert.AreEqual(_probe.IsController(ownerHasAuthority, asServer),
                module.IsController(ownerHasAuthority, asServer));
        }

        [Test]
        public void NullSlotsReserveWireIdsButDoNotParticipateInCallbacks()
        {
            Spawn(true);
            Assert.AreEqual(2, _probe.modules.Count);
            Assert.IsTrue(_probe.TryGetModule(0, out var first));
            Assert.AreSame(first, _probe.modules[0]);
            Assert.IsFalse(_probe.TryGetModule(1, out var missing));
            Assert.IsNull(missing);
            Assert.IsTrue(_probe.TryGetModule(2, out var second));
            Assert.AreSame(second, _probe.modules[1]);
            Assert.AreSame(_probe, second.parent);
            Assert.AreEqual(2, second.index);
            Assert.IsFalse(_probe.TryGetModule(-1, out _));
            Assert.IsFalse(_probe.TryGetModule(3, out _));
            StringAssert.Contains("TraceModule missing", _probe.DescribeMissingModule(1, true));
            StringAssert.Contains("is null on the server", _probe.DescribeMissingModule(1, true));
            StringAssert.Contains("on the client, which only has 3 modules", _probe.DescribeMissingModule(3, false));

            using var packer = BitPackerPool.Get();
            _probe.TriggerOnSerialize(packer);
            packer.ResetPositionAndMode(true);
            _probe.TriggerOnDeserialize(packer);
            CollectionAssert.AreEqual(new[] { "init first", "init second", "write first", "write second",
                "write identity", "read first", "read second", "read identity" }, _probe.calls);

            LogAssert.Expect(LogType.Warning, new Regex(@"^\[NetworkIdentity\.Modules\] Module in Probe is null: <i>TraceModule</i> direct"));
            _probe.RegisterModuleInternal("direct", nameof(TraceModule), null, true);
            Assert.IsFalse(_probe.TryGetModule(3, out _));
            Assert.AreEqual(2, _probe.modules.Count);
        }

        [Test]
        public void LastRoleClearsLookupsButOnlyResetRestartsRegistrationIds()
        {
            Spawn(true);
            var view = _probe.modules;
            var initial = view[0];
            Spawn(false);
            _probe.TriggerDespawnEvent(false);
            _probe.PrepareForAsyncDestroy();
            Assert.AreSame(initial, view[0]);
            Assert.IsTrue(_probe.TryGetModule(2, out _));
            CollectionAssert.AreEqual(new[] { "init first", "init second" }, _probe.calls);

            _probe.TriggerDespawnEvent(true);
            Assert.IsEmpty(view);
            Assert.IsFalse(_probe.TryGetModule(0, out _));
            StringAssert.Contains("only has 0 modules", _probe.DescribeMissingModule(1, true));
            var late = new NetworkModule();
            _probe.RegisterModuleInternal("late", nameof(NetworkModule), late, true);
            Assert.AreEqual(3, late.index);
            _probe.ResetIdentity();
            Assert.IsEmpty(view);
            var fresh = new NetworkModule();
            _probe.RegisterModuleInternal("fresh", nameof(NetworkModule), fresh, true);
            Assert.AreEqual(0, fresh.index);
            Assert.AreSame(fresh, view[0]);
        }

        [Test]
        public void PreservedModulesReceivePoolResetBeforeReuseInRegistrationOrder()
        {
            Spawn(true);
            var view = _probe.modules;
            var old = view[0];
            _probe.calls.Clear();
            _probe.TriggerDespawnEvent(true, preserveModules: true);
            Assert.IsTrue(_probe.TryGetModule(2, out _));
            StringAssert.Contains("TraceModule missing", _probe.DescribeMissingModule(1, true));
            _probe.ResetIdentity();
            CollectionAssert.AreEqual(new[] { "despawn first", "despawn second", "reset identity",
                "reset first", "reset second" }, _probe.calls);
            Assert.IsEmpty(view);
            StringAssert.Contains("only has 0 modules", _probe.DescribeMissingModule(1, true));

            _probe.RegisterModuleInternal("before setup", nameof(NetworkModule), new NetworkModule(), true);
            Spawn(true);
            Assert.AreSame(view, _probe.modules);
            Assert.AreNotSame(old, view[0]);
            Assert.AreEqual(0, view[0].index);
            Assert.AreEqual(2, view[1].index);
        }

        [Test]
        public void NullSlotsCountAgainstTheByteLimit()
        {
            for (int i = 0; i < byte.MaxValue - 1; i++)
                _probe.RegisterModuleInternal("missing", nameof(NetworkModule), null, false);

            var last = new NetworkModule();
            _probe.RegisterModuleInternal("last", nameof(NetworkModule), last, true);
            Assert.AreEqual(254, last.index);
            var error = Assert.Throws<Exception>(() =>
                _probe.RegisterModuleInternal("overflow", nameof(NetworkModule), null, false));
            StringAssert.Contains("Too many modules in Probe! Max is 255.", error.Message);
            Assert.AreEqual(1, _probe.modules.Count);
        }
    }
}
