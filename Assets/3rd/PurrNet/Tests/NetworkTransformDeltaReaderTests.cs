using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformDeltaReaderTests
    {
        [OneTimeSetUp]
        public void RegisterPackers() => NetworkManager.CallAllRegisters();

        [Test]
        public void ASharedSampleCannotDisplaceTheSameTickPatchAcrossWrap()
        {
            var history = new NTRecvHistory();
            history.Store(1, default, default, 7, true);
            var stream = new NTUnreliableRecvStream { hasPatches = true, lastPatchTick = ushort.MaxValue };
            Assert.IsTrue(NetworkTransformModule.HasPreferredPatch(stream, false, 1, history));
            Assert.IsFalse(NetworkTransformModule.HasPreferredPatch(stream, true, 1, history));
            stream.lastPatchTick = (ushort)(ushort.MaxValue + 2 - NTUnreliable.MAX_BASELINE_AGE);
            Assert.IsFalse(NetworkTransformModule.HasPreferredPatch(stream, false, 1, history));
            history.Invalidate(1);
            Assert.IsTrue(history.IsPatched(1));
            history.Store(1 + NTUnreliable.MAX_BASELINE_AGE, default, default, 8);
            Assert.IsFalse(history.IsPatched(1));
            history.Invalidate(1);
            Assert.IsTrue(history.TryGet(1 + NTUnreliable.MAX_BASELINE_AGE, out _, out _, out var generation));
            Assert.AreEqual(8, generation);
        }

        [Test]
        public void OnlyANormalDeltaWithAMissingAnchorCanWaitForARepair()
        {
            var sample = new NTReceiveSample { dist = 2 };
            Assert.IsTrue(NetworkTransformModule.ShouldAwaitRepair(true, false, sample));
            Assert.IsFalse(NetworkTransformModule.ShouldAwaitRepair(false, false, sample));
            Assert.IsFalse(NetworkTransformModule.ShouldAwaitRepair(true, true, sample));
            sample.absolute = true;
            Assert.IsFalse(NetworkTransformModule.ShouldAwaitRepair(true, false, sample));
            sample.absolute = false;
            sample.dist = 0;
            Assert.IsFalse(NetworkTransformModule.ShouldAwaitRepair(true, false, sample));
        }

        [Test]
        public void SkippingAnEntryStillUpdatesTheDistanceAndIdentityChain()
        {
            using var packer = BitPackerPool.Get();
            Packer<int>.Write(packer, 2);
            var first = new NetworkID(41);
            var second = new NetworkID(43);
            PackedInt length = 2 + NTUnreliable.DISTANCE_BITS + 1;
            DeltaPacker<PackedInt>.Write(packer, default, length);
            DeltaPacker<NetworkID>.Write(packer, default, first);
            packer.WriteBits(0, 2);
            packer.WriteBits(4, NTUnreliable.DISTANCE_BITS);
            packer.WriteBits(1, 1);
            DeltaPacker<PackedInt>.Write(packer, length, 3);
            DeltaPacker<NetworkID>.Write(packer, first, second);
            packer.WriteBits(0, 1);
            packer.WriteBits(1, 1);
            packer.WriteBits(1, 1);

            int end = packer.positionInBits;
            packer.ResetPositionAndMode(true);
            var reader = new NetworkTransformModule.DeltaReader(packer, end);
            Assert.IsTrue(reader.TryReadCount(out int count));
            Assert.AreEqual(2, count);
            Assert.IsTrue(reader.TryReadHeader(out var id, out int next, out _, out _, out int distance));
            Assert.AreEqual(first, id);
            Assert.AreEqual(5, distance);
            packer.SetBitPosition(next);
            Assert.IsTrue(reader.TryReadHeader(out id, out int bodyEnd, out bool absolute, out _, out distance));
            Assert.AreEqual(second, id);
            Assert.IsFalse(absolute);
            Assert.AreEqual(5, distance);
            Assert.AreEqual(end, bodyEnd);
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(10)]
        public void AbsoluteHeaderMustFitBothDeclaredAndAvailableBits(int length)
        {
            using var packer = BitPackerPool.Get();
            DeltaPacker<PackedInt>.Write(packer, default, length);
            DeltaPacker<NetworkID>.Write(packer, default, new NetworkID(5));
            packer.WriteBits(1, 1);
            Packer<byte>.Write(packer, 11);

            int end = packer.positionInBits;
            packer.ResetPositionAndMode(true);
            var reader = new NetworkTransformModule.DeltaReader(packer, end);
            Assert.IsFalse(reader.TryReadHeader(out _, out _, out _, out _, out _));
        }

        [Test]
        public void RejectsAnEntryCountThatExceedsTheRemainingBits()
        {
            using var packer = BitPackerPool.Get();
            Packer<int>.Write(packer, 1);
            int end = packer.positionInBits;
            packer.ResetPositionAndMode(true);
            var reader = new NetworkTransformModule.DeltaReader(packer, end);
            Assert.IsFalse(reader.TryReadCount(out _));
        }
    }
}
