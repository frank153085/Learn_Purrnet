using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformDeliveryTests
    {
        [Test]
        public void AReorderedAckDoesNotReplaceTheLatestWindow()
        {
            var history = NTDeliveryHistory.Create();
            history.RecordSlot(4, true, false, null);
            ushort seq = history.Advance();
            Assert.AreEqual(1, seq);
            Assert.AreEqual(NTAnchorDecision.Optimistic, history.Decide(seq));

            history.ObserveAck(33, 1u << 31);
            Assert.AreEqual(NTAnchorDecision.Acked, history.Decide(seq));
            history.ObserveAck(32, 0);
            Assert.AreEqual(NTAnchorDecision.Acked, history.Decide(seq));
            history.ObserveAck(33, 0);
            Assert.AreEqual(NTAnchorDecision.Lost, history.Decide(seq));
            history.ObserveAck(34, uint.MaxValue);
            Assert.AreEqual(NTAnchorDecision.Lost, history.Decide(seq));

            history.ring[seq].acked = true;
            Assert.AreEqual(NTAnchorDecision.Acked, history.Decide(seq));
            history.ring[seq].seq += NTUnreliable.RING_SIZE;
            Assert.AreEqual(NTAnchorDecision.Lost, history.Decide(seq));
        }

        [Test]
        public void SequenceWrapDoesNotResetPacketOrder()
        {
            var history = NTDeliveryHistory.Create();
            for (int i = 1; i < ushort.MaxValue; i++)
                history.Advance();
            history.RecordSlot(4, true, false, null);
            Assert.AreEqual(ushort.MaxValue, history.Advance());
            history.ObserveAck(65534, 0);
            Assert.AreEqual(NTAnchorDecision.Optimistic, history.Decide(ushort.MaxValue));
            history.ObserveAck(0, 1);
            Assert.AreEqual(NTAnchorDecision.Acked, history.Decide(ushort.MaxValue));
            Assert.AreEqual(0, history.Advance());
            Assert.AreEqual(65537u, history.nextOrder);
        }

        [Test]
        public void LagRisesImmediatelyAndDecaysGraduallyAcrossTickWrap()
        {
            var history = NTDeliveryHistory.Create();
            history.ObserveLag(4, 65530);
            Assert.AreEqual(10f, history.anchorAckLag);
            history.ObserveLag(10, 8);
            Assert.AreEqual(9.6f, history.anchorAckLag, 0.0001f);
            history.ObserveLag(20, 5);
            Assert.AreEqual(15f, history.anchorAckLag);
        }

        [Test]
        public void RingAndPendingAnchorRetainTheirOwnReferences()
        {
            var history = NTDeliveryHistory.Create();
            var entries = NTSharedEntries.Rent();
            history.RecordSlot(8, true, true, entries);
            history.DeferAnchor(8, entries, true, null, null, 0);
            var seq = history.Advance();
            Assert.AreEqual(2, entries.refs);
            history.DropDueAnchors(9, 2);
            Assert.AreEqual(1, history.deferredAnchors.Count);
            Assert.IsFalse(history.ring[seq].optimistic);
            history.DropDueAnchors(10, 2);
            Assert.IsEmpty(history.deferredAnchors);
            Assert.IsTrue(history.ring[seq].optimistic);
            Assert.AreEqual(1, entries.refs);
            NTUnreliable.Release(history.ring);
            Assert.AreEqual(0, entries.refs);
        }

        [Test]
        public void RepairUsesANewPacketNumberAndKeepsTheOriginalAdoptionOrder()
        {
            var history = NTDeliveryHistory.Create();
            var entries = NTSharedEntries.Rent();
            NTSharedEntries.Retain(entries);
            var original = new NTDeferredAnchor
            {
                seq = 9, order = 31, tick = 8, entries = entries, excluded = new List<NetworkID> { new NetworkID(6) }
            };
            ushort seq = history.RecordRepair(12, original);
            var repair = history.deferredAnchors[0];
            Assert.AreEqual(1, seq);
            Assert.IsFalse(history.ring[seq].anchor);
            Assert.AreEqual(12, history.ring[seq].tick);
            Assert.AreEqual(original.tick, repair.tick);
            Assert.AreEqual(original.order, repair.order);
            Assert.AreEqual(seq, repair.seq);
            Assert.IsTrue(repair.repaired);
            Assert.AreNotSame(original.excluded, repair.excluded);
            CollectionAssert.AreEqual(original.excluded, repair.excluded);
            Assert.AreSame(original.entries, repair.entries);
            Assert.AreEqual(1, entries.refs);
            history.ReleaseDeferred();
            Assert.AreEqual(0, entries.refs);
            Assert.IsEmpty(history.deferredAnchors);
        }
    }
}
