using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed class ReflectionBindingTests
    {
        private GameObject _root;
        private ReflectionDispatchProbe _target;
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        [SetUp]
        public void CreateProbe()
        {
            _root = new GameObject("Reflection bindings");
            _target = _root.AddComponent<ReflectionDispatchProbe>();
        }

        [TearDown]
        public void DestroyProbe()
        {
            NetworkReflection.__bypassMethodDispatch = false;
            UnityProxy.DestroyImmediateDirectly(_root);
        }

        internal static void AssignTarget(NetworkReflection reflection, ReflectionDispatchProbe target) =>
            typeof(NetworkReflection).GetField("_trackedBehaviour", Private).SetValue(reflection, target);

        internal static NetworkReflection CreateTracker(ReflectionDispatchProbe target)
        {
            var go = new GameObject("Tracker");
            go.SetActive(false);
            go.transform.SetParent(target.transform);
            var tracker = go.AddComponent<NetworkReflection>();
            AssignTarget(tracker, target);
            tracker.trackedMethods = new List<ReflectionMethodData>
            {
                new() { name = "Record", rpcType = ReflectionRPCType.ObserversRpc },
                new() { name = "Throw", rpcType = ReflectionRPCType.ServerRpc }
            };
            tracker.trackedFields = new List<ReflectionData>
            {
                new() { name = "Tracked", type = ReflectionType.Property }
            };
            go.SetActive(true);
            return tracker;
        }

        internal static NetworkReflection BackReference(ReflectionDispatchProbe target)
        {
            var field = target.GetType().GetField("__purrnet_reflection");
            Assert.NotNull(field, "The test assembly must be processed by the reflection RPC injector.");
            return (NetworkReflection)field.GetValue(target);
        }

        private static ReflectedValue[] Slots(NetworkReflection tracker) =>
            (ReflectedValue[])typeof(NetworkReflection).GetField("_reflectedValues", Private).GetValue(tracker);

        [Test]
        public void FirstSnapshotAndActualChangesEachInvokeTheSetterOnce()
        {
            var slot = Slots(CreateTracker(_target))[0];
            Assert.IsTrue(slot.SetValue(0));
            Assert.IsFalse(slot.SetValue(0));
            Assert.IsTrue(slot.SetValue(7));
            Assert.IsFalse(slot.SetValue(7));
            Assert.AreEqual((2, 7), (_target.writes, _target.value));
            _target.value = 9;
            Assert.IsTrue(slot.TrySample(out object sample));
            Assert.AreEqual(9, sample);
            Assert.IsFalse(slot.Update());
        }

        [Test]
        public void UnsupportedAccessorsKeepTheirInspectorSlots()
        {
            var tracker = CreateTracker(_target);
            tracker.trackedFields = new List<ReflectionData>
            {
                new() { name = "ReadOnly", type = ReflectionType.Property },
                new() { name = "Item", type = ReflectionType.Property },
                new() { name = "Missing", type = ReflectionType.Field },
                new() { name = "value", type = ReflectionType.Field }
            };
            foreach (var member in new[] { "ReadOnly", "Item", "Missing" })
                LogAssert.Expect(LogType.Error, new Regex("Cannot track ReflectionDispatchProbe." + member));
            typeof(NetworkReflection).GetMethod("OnEarlySpawn", Private, null, Type.EmptyTypes, null).Invoke(tracker, null);
            var slots = Slots(tracker);
            Assert.AreEqual(4, slots.Length);
            for (int i = 0; i < 3; i++) Assert.IsFalse(slots[i].isValid);
            Assert.IsTrue(slots[3].SetValue(22));
            Assert.AreEqual(22, _target.value);
        }

        [Test]
        public void AccessorExceptionsDoNotAdvanceTheSnapshotAndCanRetry()
        {
            var slot = Slots(CreateTracker(_target))[0];
            _target.fail = true;
            LogAssert.Expect(LogType.Error, new Regex("Cannot read Tracked: getter failed"));
            Assert.IsFalse(slot.TrySample(out _));
            Assert.IsFalse(slot.Update());
            LogAssert.Expect(LogType.Error, new Regex("Cannot write Tracked: setter failed"));
            Assert.IsFalse(slot.SetValue(1));
            Assert.IsFalse(slot.SetValue(1));
            Assert.AreEqual(0, slot.lastValue);
            _target.fail = false;
            Assert.IsTrue(slot.SetValue(1));
            Assert.AreEqual((1, 1), (_target.value, _target.writes));
        }

        [Test]
        public void PoolResetReleasesBothTheOldAccessorAndTheInjectedReference()
        {
            var tracker = CreateTracker(_target);
            Assert.AreSame(tracker, BackReference(_target));
            tracker.ResetIdentity();
            Assert.IsNull(BackReference(_target));
            Assert.IsNull(Slots(tracker));
            var other = _root.AddComponent<ReflectionDispatchProbe>();
            AssignTarget(tracker, other);
            typeof(NetworkReflection).GetMethod("OnEarlySpawn", Private, null, Type.EmptyTypes, null).Invoke(tracker, null);
            Assert.AreSame(tracker, BackReference(other));
            Assert.IsTrue(Slots(tracker)[0].SetValue(12));
            Assert.AreEqual((0, 12), (_target.value, other.value));
        }

        [Test]
        public void DestroyOnlyClearsTheReferenceOwnedByThatTracker()
        {
            var first = CreateTracker(_target);
            var second = CreateTracker(_target);
            UnityProxy.DestroyImmediateDirectly(first.gameObject);
            Assert.AreSame(second, BackReference(_target));
            UnityProxy.DestroyImmediateDirectly(second.gameObject);
            Assert.IsNull(BackReference(_target));
        }

        [Test]
        public void NestedFailureRestoresTheOuterDispatchGuard()
        {
            var tracker = CreateTracker(_target);
            var invoke = typeof(NetworkReflection).GetMethod("ExecuteMethodLocally", Private);
            foreach (bool previous in new[] { true, false })
            {
                NetworkReflection.__bypassMethodDispatch = previous;
                var error = Assert.Throws<TargetInvocationException>(() =>
                    invoke.Invoke(tracker, new object[] { 1, Array.Empty<object>(), ReflectionRPCType.ServerRpc }));
                Assert.AreEqual("nested dispatch", error.GetBaseException().Message);
                Assert.AreEqual(previous, NetworkReflection.__bypassMethodDispatch);
            }
        }

        [Test]
        public void AmbiguousNullDoesNotSelectAnArbitraryOverloadAndByRefStaysLocal()
        {
            CreateTracker(_target);
            var method = new ReflectedMethod(_target, new ReflectionMethodData { name = "Ambiguous" });
            Assert.IsNull(method.Resolve(new object[] { null }));
            Assert.IsNotNull(method.Resolve(new object[] { "abc" }));
            int value = 1;
            _target.Mutate(ref value);
            Assert.AreEqual(2, value);
        }
    }

    public sealed partial class NetworkManagerHostSmokeTests
    {
        [UnityTest]
        public IEnumerator ReflectionBindingInjectedOverloadsDispatchOnlyAfterSpawnAndFieldsBatchOnce()
        {
            manager.StartHost();
            yield return WaitForHost("reflection dispatch");
            Assert.IsTrue(manager.TryGetSceneID(_host.scene, out var scene));
            Assert.IsTrue(manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(scene, out var hierarchy));
            var go = new GameObject("Reflection host target");
            var target = go.AddComponent<ReflectionDispatchProbe>();
            var tracker = ReflectionBindingTests.CreateTracker(target);
            int sends = 0;
            void CountRpc() => ++sends;
            try
            {
                Assert.AreSame(tracker, ReflectionBindingTests.BackReference(target));
                target.Record(1);
                Assert.IsFalse(target.bypassed);
                tracker.PreparePrefabInfo(79, 0, false, false);
                hierarchy.ManualEarlySpawn(tracker, new NetworkID(779));
                hierarchy.ManualFinalizeSpawn(tracker);
                hierarchy.ManualAddObserver(tracker, manager.localPlayer);
                manager.onBeforeServerRpc += CountRpc;

                target.value = 9;
                tracker.TriggerOnObserversAdded(new[] { manager.localPlayer, new PlayerID(19, false) }, false);
                tracker.OnTick(0);
                Assert.AreEqual(1, sends);
                ++target.value;
                tracker.OnTick(0);
                tracker.OnTick(0);
                Assert.AreEqual(2, sends);

                target.Record(3);
                target.Record("abc");
                Assert.AreEqual(4, sends);
                Assert.IsTrue(target.bypassed);
                Assert.IsFalse(NetworkReflection.__bypassMethodDispatch);
                Assert.AreEqual((4, 3), (target.numbers, target.strings));
            }
            finally
            {
                manager.onBeforeServerRpc -= CountRpc;
                manager.GetModule<RPCModule>(true).TransferToNewServer();
                if (tracker.isSpawned) hierarchy.ManualDespawn(tracker);
                UnityProxy.DestroyImmediateDirectly(go);
            }
        }
    }
}
