using NUnit.Framework;
using PurrNet.Modules;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformReceiveStreamTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void ChangingServersDropsTheOldReceiveWindowsAndReleasesTheirSlots(bool promote)
        {
            var module = new NetworkTransformModule(null, null, null, default, null);
            var peer = new PlayerID(17, false);
            var server = module.GetRecvStream(PlayerID.Server);
            var other = module.GetRecvStream(peer);
            Assert.AreNotSame(server, other);
            Assert.AreSame(server, module.GetRecvStream(PlayerID.Server));
            server.acks.window.MarkReceived(0, out _);
            server.acks.Commit(4);
            server.clock.Sample(10, 1);
            other.ring[2] = new NTUnreliableSlot { used = true, seq = 2 };

            if (promote)
                module.PromoteToServerModule();
            else
                module.TransferToNewServer();

            var fresh = module.GetRecvStream(PlayerID.Server);
            Assert.AreNotSame(server, fresh);
            Assert.AreNotSame(other, module.GetRecvStream(peer));
            Assert.IsFalse(other.ring[2].used);
            Assert.IsFalse(fresh.acks.hasPending);
            Assert.IsFalse(fresh.clock.initialized);
            Assert.IsTrue(fresh.acks.window.MarkReceived(0, out _));
        }

        [Test]
        public void SequenceWrapKeepsTheLastThirtyTwoPacketsAndRejectsDuplicates()
        {
            var window = new NTReceiveAcks.Window();
            Assert.IsTrue(window.MarkReceived(ushort.MaxValue, out long first));
            Assert.AreEqual(0, first);
            Assert.IsTrue(window.MarkReceived(31, out long next));
            Assert.AreEqual(32, next);
            Assert.AreEqual(1u << 31, window.ackBits);
            Assert.IsFalse(window.MarkReceived(ushort.MaxValue, out _));
            Assert.IsFalse(window.MarkReceived(65534, out _));
            Assert.IsTrue(window.MarkReceived(30, out long late));
            Assert.AreEqual(31, late);
            Assert.AreEqual((1u << 31) | 1u, window.ackBits);
            Assert.IsFalse(window.MarkReceived(31, out _));
            Assert.IsTrue(window.MarkReceived(64, out _));
            Assert.AreEqual(0, window.ackBits);
        }

        [Test]
        public void RollingBackATruncatedPacketPreservesThePriorAck()
        {
            var acks = new NTReceiveAcks();
            acks.window.MarkReceived(5, out _);
            acks.Commit(1);
            var saved = acks.window;
            Assert.IsTrue(acks.window.MarkReceived(8, out _));
            acks.window = saved;
            Assert.IsTrue(acks.hasPending);
            var header = acks.TakeHeader();
            Assert.AreEqual(5, header.seq);
            Assert.AreEqual(0, header.ackBits);
            Assert.IsFalse(acks.hasPending);
            Assert.IsTrue(acks.window.MarkReceived(8, out _));
        }

        [Test]
        public void TimeAndAnchorFlushesRestartAfterConsumingTheHeader()
        {
            var acks = new NTReceiveAcks();
            acks.window.MarkReceived(1, out _);
            acks.Commit(1);
            for (int i = 1; i < NTUnreliable.ACK_INTERVAL_TICKS; i++)
                Assert.IsFalse(acks.ShouldFlushAfterTick());
            Assert.IsTrue(acks.ShouldFlushAfterTick());
            acks.TakeHeader();
            Assert.IsFalse(acks.ShouldFlushAfterTick());

            acks.window.MarkReceived(2, out _);
            acks.Commit(NTUnreliable.BASELINE_ANCHOR_TICKS);
            Assert.IsFalse(acks.ShouldFlushAfterPacket());
            Assert.IsTrue(acks.ShouldFlushAfterTick());
            acks.TakeHeader();
            acks.window.MarkReceived(3, out _);
            acks.Commit(5);
            Assert.IsFalse(acks.ShouldFlushAfterTick());
        }

        [Test]
        public void BusyStreamsFlushHalfwayThroughTheWindow()
        {
            var acks = new NTReceiveAcks();
            for (ushort seq = 1; seq <= NTUnreliable.ACK_WINDOW / 2; seq++)
            {
                Assert.IsFalse(acks.ShouldFlushAfterPacket());
                acks.window.MarkReceived(seq, out _);
                acks.Commit(1);
            }

            Assert.IsTrue(acks.ShouldFlushAfterPacket());
            var header = acks.TakeHeader();
            Assert.AreEqual(16, header.seq);
            Assert.AreEqual(0x7FFFu, header.ackBits);
            Assert.IsFalse(acks.ShouldFlushAfterPacket());
            Assert.IsFalse(acks.ShouldFlushAfterTick());
        }

        [Test]
        public void TimingUsesTheWorstRecentOffsetAndRetainsItThroughSilence()
        {
            var clock = new NTReceiveClock();
            clock.UpdateVouchedTick(10, 16);
            Assert.IsFalse(clock.vouchedValid);
            clock.Sample(100, 90);
            clock.Sample(110, 96);
            clock.UpdateVouchedTick(116, 16);
            Assert.IsTrue(clock.vouchedValid);
            Assert.AreEqual(101, clock.vouchedTick);
            clock.UpdateVouchedTick(150, 16);
            Assert.AreEqual(135, clock.vouchedTick);
            clock.Sample(151, 142);
            clock.UpdateVouchedTick(152, 16);
            Assert.AreEqual(142, clock.vouchedTick);
        }

        [Test]
        public void LocalAndRemoteTickWrapDoNotInvalidateTheOffset()
        {
            var clock = new NTReceiveClock();
            clock.Sample(uint.MaxValue - 2, 65530);
            clock.UpdateVouchedTick(2, 16);
            Assert.IsTrue(clock.vouchedValid);
            Assert.AreEqual(65534, clock.vouchedTick);
            clock.Sample(4, 0);
            clock.UpdateVouchedTick(6, 16);
            Assert.AreEqual(1, clock.vouchedTick);
        }
    }
}
