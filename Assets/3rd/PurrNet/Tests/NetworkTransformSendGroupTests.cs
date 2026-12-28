using NUnit.Framework;
using PurrNet.Modules;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformSendGroupTests
    {
        private NetworkTransformModule _module;

        [SetUp]
        public void SetUp() => _module = new NetworkTransformModule(null, null, null, default, null);

        [TearDown]
        public void TearDown() => _module.TransferToNewServer();

        [Test]
        public void RemovingOnePeerKeepsBothSurvivorsOnTheirOwnAckWindows()
        {
            var shared = NTLastAdaptiveWrite.Rent();
            for (ushort i = 1; i <= 3; i++)
            {
                var peer = _module.GetSendStream(new PlayerID(i, false));
                peer.slots.EnsureCapacity(1);
                peer.slots.BeginOverride(0, shared);
                peer.delivery.RecordSlot(i, true, false, null);
                peer.delivery.ObserveAck(2, i == 1 ? 1u : 0u);
            }
            _module.ReleaseSendStream(new PlayerID(2, false));

            Assert.AreEqual(2, shared.refs);
            foreach (ushort id in new ushort[] { 1, 3 })
            {
                var survivor = _module.GetSendStream(new PlayerID(id, false));
                Assert.AreSame(shared, survivor.slots.adaptiveByIndex[0]);
                Assert.AreEqual(id == 1 ? NTAnchorDecision.Acked : NTAnchorDecision.Lost, survivor.delivery.Decide(1));
            }
        }

        [Test]
        public void RepeatingAnOverrideKeepsOneEntryAndPreservesThePrivateWrite()
        {
            var peer = _module.GetSendStream(new PlayerID(2, false));
            var shared = _module.GetSendStream(new PlayerID(1, false));
            peer.slots.EnsureCapacity(1);
            shared.slots.EnsureCapacity(1);
            var initial = NTLastAdaptiveWrite.Rent();
            shared.slots.SetAdaptiveAt(0, initial);
            peer.slots.BeginOverride(0, initial);
            var local = NTLastAdaptiveWrite.Rent();
            peer.slots.SetAdaptiveAt(0, local);
            peer.slots.BeginOverride(0, initial);

            Assert.AreEqual(1, peer.slots.overrideCount);
            Assert.AreSame(local, peer.slots.adaptiveByIndex[0]);
            Assert.AreEqual(1, initial.refs);
            Assert.AreEqual(1, local.refs);
        }

        [Test]
        public void RejoiningStartsAnIndependentWindowAndKeepsTheOtherPeersHistory()
        {
            var first = new PlayerID(1, false);
            var second = new PlayerID(2, false);
            var left = _module.GetSendStream(first);
            var right = _module.GetSendStream(second);
            var write = NTLastAdaptiveWrite.Rent();
            write.tick = 27;
            foreach (var peer in new[] { left, right })
            {
                peer.slots.EnsureCapacity(1);
                peer.slots.BeginOverride(0, write);
                peer.delivery.ObserveAck(5, 1);
            }
            Assert.AreEqual(2, write.refs);

            _module.ReleaseSendStream(first);
            _module.ReleaseSendStream(first);

            Assert.AreSame(right, _module.GetSendStream(second));
            Assert.AreEqual(1, write.refs);
            Assert.AreEqual(27, right.slots.adaptiveByIndex[0].tick);
            Assert.IsTrue(right.delivery.hasAckWindow);
            var fresh = _module.GetSendStream(first);
            Assert.AreNotSame(left, fresh);
            Assert.IsFalse(fresh.delivery.hasAckWindow);
            Assert.AreEqual(1, fresh.delivery.nextSeq);
            Assert.IsFalse(fresh.slots.IsOverridden(0));
        }

        [Test]
        public void PromotionReleasesEveryAdaptiveReferenceAndRestartsDelivery()
        {
            var first = new PlayerID(1, false);
            var left = _module.GetSendStream(first);
            var right = _module.GetSendStream(new PlayerID(2, false));
            var write = NTLastAdaptiveWrite.Rent();
            left.slots.EnsureCapacity(1);
            right.slots.EnsureCapacity(1);
            left.slots.SetAdaptiveAt(0, write);
            right.slots.BeginOverride(0, write);
            Assert.AreEqual(2, write.refs);

            _module.PromoteToServerModule();

            Assert.AreEqual(0, write.refs);
            var fresh = _module.GetSendStream(first);
            Assert.AreNotSame(left, fresh);
            Assert.IsTrue(fresh.asServer);
            Assert.IsFalse(fresh.delivery.hasAckWindow);
            Assert.AreEqual(1, fresh.delivery.nextSeq);
        }
    }
}
