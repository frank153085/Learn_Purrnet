using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformSlotLifecycleTests
    {
        private readonly List<NetworkTransform> _objects = new();
        private GameObject _root;
        private NetworkTransformModule _module;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Transform slot lifecycle");
            _root.SetActive(false);
            var manager = _root.AddComponent<NetworkManager>();
            _module = new NetworkTransformModule(manager, null, null, default, null);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var nt in _objects)
            {
                if (nt.registration.registered)
                    _module.Unregister(nt);
            }
            _objects.Clear();
            _module.TransferToNewServer();
            Object.DestroyImmediate(_root);
        }

        private NetworkTransform Register(ulong id)
        {
            var go = new GameObject("Transform " + id);
            go.SetActive(false);
            go.transform.SetParent(_root.transform);
            var nt = go.AddComponent<NetworkTransform>();
            _objects.Add(nt);
            nt.SetID(new NetworkID(id));
            _module.Register(nt);
            return nt;
        }

        private static NTUnreliableEntry Capture(NetworkTransform nt, ushort tick) => new NTUnreliableEntry
        {
            transform = nt, nid = nt.registration.id, life = nt.registration.life,
            tick = tick, revision = nt.capturedRevision, genEpoch = nt.sendGenEpoch
        };

        private static void AssertCapacity(NTUnreliableSendStream stream, int capacity)
        {
            Assert.AreEqual(capacity, stream.slots.baselines.Length);
            Assert.AreEqual(capacity, stream.slots.pendingByIndex.Length);
            Assert.AreEqual(capacity, stream.slots.ackCompleted.Length);
            Assert.AreEqual(capacity, stream.slots.adaptiveByIndex.Length);
            Assert.AreEqual(capacity, stream.slots.overrideCapacity);
        }

        [Test]
        public void InvalidationByIdAndRegisteredTransformKeepTheSameFloorAndPendingMembership()
        {
            var nt = Register(49);
            var id = nt.registration.id;
            var index = nt.registration.GetIndex(false);
            var left = new PlayerID(1, false);
            var right = new PlayerID(2, false);
            var byId = _module.GetSendStream(left);
            var byTransform = _module.GetSendStream(right);
            nt.SetIsSpawned(true, false);
            try
            {
                Assert.IsTrue(nt.TryAddObserver(left));
                Assert.IsTrue(nt.TryAddObserver(right));
                var shared = NTLastAdaptiveWrite.Rent();
                foreach (var stream in new[] { byId, byTransform })
                {
                    stream.pendingInitialized = true;
                    stream.slots.baselines[index] = new NTBaselineSlot { has = true, tick = 6 };
                    stream.generationOverrides[id] = new NTUnreliableGeneration { epoch = 5 };
                    stream.SetAdaptive(nt, shared);
                }

                foreach (bool enqueue in new[] { true, true, false, false })
                {
                    _module.InvalidateSendBaseline(left, id, enqueue);
                    _module.InvalidateSendBaseline(right, nt, enqueue);
                    Assert.AreEqual(byId.slots.baselines[index], byTransform.slots.baselines[index]);
                    Assert.IsTrue(byId.slots.baselines[index].hasFloor);
                    Assert.IsFalse(byId.slots.baselines[index].has);
                    Assert.AreEqual(0, shared.refs);
                    foreach (var stream in new[] { byId, byTransform })
                    {
                        Assert.IsNull(stream.GetAdaptive(nt));
                        Assert.IsFalse(stream.generationOverrides.ContainsKey(id));
                        Assert.AreEqual(enqueue, stream.IsPending(nt));
                        Assert.AreEqual(enqueue ? 1 : 0, stream.pending.Count);
                    }
                }
            }
            finally
            {
                nt.SetIsSpawned(false, false);
            }
        }

        [Test]
        public void GrowingParallelArraysKeepsPriorBaselinesReferencesAndTheDeliveryWindow()
        {
            var stream = _module.GetSendStream(new PlayerID(1, false));
            stream.slots.EnsureCapacity(1);
            AssertCapacity(stream, 16);
            Assert.IsNull(stream.slots.prevBaselines);
            var original = stream.slots.baselines;
            stream.slots.TrackPrevious();
            stream.slots.EnsureCapacity(1);
            Assert.AreSame(original, stream.slots.baselines);
            Assert.AreEqual(16, stream.slots.prevBaselines.Length);

            stream.slots.baselines[15] = new NTBaselineSlot { has = true, tick = 14 };
            stream.slots.prevBaselines[15] = new NTBaselineSlot { hasFloor = true, floorTick = 11 };
            stream.slots.pendingByIndex[15] = true;
            stream.slots.ackCompleted[15] = true;
            stream.slots.BeginOverride(15, null);
            var write = NTLastAdaptiveWrite.Rent();
            stream.slots.SetAdaptiveAt(15, write);
            stream.slots.SetAdaptiveAt(15, write);
            write.tick = 13;
            var ring = stream.delivery.ring;
            stream.delivery.RecordSlot(14, true, false, null);
            ushort seq = stream.delivery.Advance();
            stream.delivery.ObserveAck((ushort)(seq + 1), 1);

            stream.slots.EnsureCapacity(17);
            AssertCapacity(stream, 32);
            stream.slots.EnsureCapacity(73);
            AssertCapacity(stream, 73);
            Assert.AreEqual(73, stream.slots.prevBaselines.Length);
            Assert.AreEqual(14, stream.slots.baselines[15].tick);
            Assert.AreEqual(11, stream.slots.prevBaselines[15].floorTick);
            Assert.IsTrue(stream.slots.pendingByIndex[15] && stream.slots.ackCompleted[15] && stream.slots.IsOverridden(15));
            Assert.IsFalse(stream.slots.pendingByIndex[72] || stream.slots.ackCompleted[72] || stream.slots.IsOverridden(72));
            Assert.IsFalse(stream.slots.baselines[72].has || stream.slots.prevBaselines[72].hasFloor);
            Assert.IsNull(stream.slots.adaptiveByIndex[72]);
            Assert.AreSame(write, stream.slots.adaptiveByIndex[15]);
            Assert.AreEqual(1, write.refs);
            Assert.AreEqual(13, write.tick);
            Assert.AreSame(ring, stream.delivery.ring);
            Assert.IsTrue(stream.delivery.hasAckWindow);
            Assert.AreEqual(NTAnchorDecision.Acked, stream.delivery.Decide(seq));
        }

        [Test]
        public void UnregisterClearsOnlyReleasedSlotsAcrossPeersAndReusesEachSlotOnce()
        {
            var left = _module.GetSendStream(new PlayerID(1, false));
            var right = _module.GetSendStream(new PlayerID(2, false));
            var low = Register(100);
            var survivor = Register(200);
            for (ulong id = 201; id < 215; id++)
                Register(id);
            var high = Register(300);
            Assert.AreEqual(16, high.registration.GetIndex(false));
            var shared = NTLastAdaptiveWrite.Rent();
            foreach (var peer in new[] { left, right })
            {
                AssertCapacity(peer, 32);
                Assert.IsNull(peer.slots.prevBaselines);
                NetworkTransformModule.AddPending(peer, high);
                NetworkTransformModule.AddPending(peer, survivor);
                NetworkTransformModule.AddPending(peer, low);
                peer.slots.baselines[16] = new NTBaselineSlot { has = true, tick = 31 };
                peer.slots.baselines[1] = new NTBaselineSlot { has = true, tick = 32 };
                peer.generationOverrides[high.registration.id] = new NTUnreliableGeneration { epoch = 7 };
                peer.SetAdaptive(high, shared);
                peer.SetAdaptive(survivor, shared);
            }
            Assert.AreEqual(4, shared.refs);
            var highId = high.registration.id;
            _module.Unregister(low);
            _module.Unregister(high);
            _module.Unregister(high);
            Assert.AreEqual(2, shared.refs);
            foreach (var peer in new[] { left, right })
            {
                CollectionAssert.AreEqual(new[] { survivor }, peer.pending);
                Assert.IsFalse(peer.slots.pendingByIndex[0] || peer.slots.pendingByIndex[16]);
                Assert.IsTrue(peer.IsPending(survivor));
                Assert.IsFalse(peer.slots.baselines[16].has);
                Assert.AreEqual(32, peer.slots.baselines[1].tick);
                Assert.IsFalse(peer.generationOverrides.ContainsKey(highId));
                Assert.IsNull(peer.slots.adaptiveByIndex[16]);
                Assert.AreSame(shared, peer.GetAdaptive(survivor));
            }
            Assert.AreEqual(16, Register(75).registration.GetIndex(false));
            Assert.AreEqual(0, Register(80).registration.GetIndex(false));
            Assert.AreEqual(17, Register(85).registration.GetIndex(false));
            _module.Unregister(survivor);
            Assert.AreEqual(0, shared.refs);
        }

        [Test]
        public void OldAckSkipsDifferentInstanceWithSameIdSlotAndLifeButCompletesItsSibling()
        {
            var original = Register(40);
            var sibling = Register(10);
            var peer = _module.GetSendStream(new PlayerID(1, false));
            NetworkTransformModule.AddPending(peer, original);
            NetworkTransformModule.AddPending(peer, sibling);
            var entries = NTSharedEntries.Rent();
            entries.hasAbsolute = true;
            entries.Add(Capture(original, 20));
            entries.Add(Capture(sibling, 20));
            peer.delivery.RecordSlot(20, false, false, entries);
            ushort old = peer.delivery.Advance();
            _module.Unregister(original);
            var replacement = Register(40);
            Assert.AreEqual(0, replacement.registration.GetIndex(false));
            Assert.AreEqual(entries[0].life, replacement.registration.life);
            NetworkTransformModule.AddPending(peer, replacement);
            _module.ProcessAck(peer, old, 0);
            Assert.AreEqual(0, entries.refs);
            Assert.IsFalse(peer.slots.baselines[0].has);
            Assert.IsTrue(peer.slots.baselines[1].has);
            CollectionAssert.AreEqual(new[] { replacement }, peer.pending);
            Assert.IsFalse(peer.slots.ackCompleted[0] || peer.slots.ackCompleted[1]);

            // Entries without a direct reference use the module's sorted ID lookup.
            var fresh = NTSharedEntries.Rent();
            fresh.hasAbsolute = true;
            var entry = Capture(replacement, 21);
            entry.transform = null;
            fresh.Add(entry);
            peer.delivery.RecordSlot(21, false, false, fresh);
            _module.ProcessAck(peer, peer.delivery.Advance(), 1);
            Assert.AreEqual(0, fresh.refs);
            Assert.AreEqual(21, peer.slots.baselines[0].tick);
            Assert.IsEmpty(peer.pending);
            Assert.IsFalse(peer.IsPending(replacement));
        }

        [Test]
        public void DroppingPeersRetiresSharedRingAndDeferredAnchorReferencesIndependently()
        {
            _module.PromoteToServerModule();
            var nt = Register(7);
            var first = new PlayerID(1, false);
            var left = _module.GetSendStream(first);
            var right = _module.GetSendStream(new PlayerID(2, false));
            var entries = NTSharedEntries.Rent();
            entries.hasAbsolute = true;
            entries.Add(Capture(nt, 5));
            foreach (var peer in new[] { left, right })
            {
                peer.delivery.RecordSlot(5, true, false, entries);
                peer.delivery.DeferAnchor(5, entries, false, null, null, 0);
                peer.delivery.Advance();
            }
            Assert.AreEqual(4, entries.refs);
            _module.Unregister(nt);
            Assert.AreEqual(4, entries.refs);
            _module.ProcessAck(left, 1, 0);
            _module.ProcessAck(left, 1, 0);
            Assert.AreEqual(3, entries.refs);
            _module.sendGroups.Release(first);
            Assert.AreEqual(2, entries.refs);
            Assert.IsEmpty(left.delivery.deferredAnchors);
            Assert.AreEqual(1, right.delivery.deferredAnchors.Count);
            _module.TransferToNewServer();
            Assert.AreEqual(0, entries.refs);
            Assert.IsEmpty(right.delivery.deferredAnchors);
        }
    }
}
