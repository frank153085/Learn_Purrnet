using System;
using NUnit.Framework;
using PurrNet.Packing;
using PurrNet.Transports;

namespace PurrNet.Tests
{
    public sealed class BitPackerCursorTests
    {
        [Test]
        public void DuplicateCopiesTheWholeSliceAndRestartsAtZero()
        {
            var bytes = new byte[] { 0xff, 0x42, 0x5d, 0x99 };
            using var source = BitPackerPool.Get(new ByteData(bytes, 1, 2));
            source.SkipBits(7);
            using var copy = source.Duplicate();
            bytes[1] = 0;
            Assert.AreNotSame(bytes, copy.buffer);
            Assert.AreEqual(15, source.positionInBits);
            Assert.AreEqual(0, copy.positionInBits);
            Assert.AreEqual(16, copy.remainingBits);
            Assert.AreEqual(0x5d42UL, copy.ReadBits(16));
        }

        [Test]
        public void UnalignedCopyFromAnotherViewOfTheSameBufferPreservesSource()
        {
            using var writer = BitPackerPool.Get();
            for (int i = 0; i < 12; i++)
                writer.WriteBits((ulong)(i + 17), 8);
            writer.WriteBits(5, 3);
            writer.EnsureBitsExist(80);
            using var slice = BitPackerPool.Get(new ByteData(writer.buffer, 1, 10));
            writer.WriteBitsWithoutConsumingIt(slice, 80);
            Assert.AreEqual(8, slice.positionInBits);
            Assert.AreEqual(179, writer.positionInBits);
            writer.ResetPositionAndMode(true);
            writer.SetBitPosition(96);
            Assert.AreEqual(5UL, writer.ReadBits(3));
            for (int i = 0; i < 10; i++)
            {
                Assert.AreEqual((ulong)(18 + i), slice.ReadBits(8));
                Assert.AreEqual((ulong)(18 + i), writer.ReadBits(8));
            }
        }

        [Test]
        public void SliceUsesAbsolutePositionsAndOnlyCountsCompleteRemainingBytes()
        {
            var bytes = new byte[] { 0xFF, 0xD6, 0x35, 0xFF };
            using var reader = BitPackerPool.Get(new ByteData(bytes, 1, 2));
            Assert.AreEqual(8, reader.positionInBits);
            Assert.AreEqual(2, reader.length);
            Assert.AreEqual(6UL, reader.ReadBits(3));
            Assert.AreEqual(11, reader.positionInBits);
            Assert.AreEqual(2, reader.positionInBytes);
            Assert.AreEqual(13, reader.remainingBits);
            Assert.AreEqual(1, reader.remainingBytes);

            var copy = reader.ReadByteDataViewOrCopy(1);
            Assert.AreNotSame(bytes, copy.data);
            Assert.AreEqual(0xBA, copy.data[copy.offset]);
            Assert.AreEqual(5, reader.remainingBits);
            Assert.AreEqual(0, reader.remainingBytes);
            Assert.AreEqual(6UL, reader.ReadBits(5));

            reader.ResetPosition();
            Assert.AreEqual(8, reader.positionInBits);
            var view = reader.ReadByteDataViewOrCopy(2);
            Assert.AreSame(bytes, view.data);
            Assert.AreEqual(1, view.offset);
            Assert.AreEqual(2, view.length);
            Assert.AreEqual(0, reader.remainingBits);
        }

        [Test]
        public void InvalidReadsAndSeeksCannotEscapeTheSliceOrMoveTheCursor()
        {
            using var reader = BitPackerPool.Get(new ByteData(new byte[] { 0, 0xA0, 0 }, 1, 1));
            reader.SkipBits(5);
            Assert.Throws<IndexOutOfRangeException>(() => reader.SetBitPosition(7));
            Assert.Throws<IndexOutOfRangeException>(() => reader.SkipBits(-6));
            Assert.Throws<IndexOutOfRangeException>(() => reader.SkipBytes(uint.MaxValue));
            Assert.Throws<IndexOutOfRangeException>(() => reader.ReadBits(4));
            Assert.Throws<IndexOutOfRangeException>(() => reader.ReadBytes(new byte[1]));
            Assert.Throws<ArgumentOutOfRangeException>(() => reader.AdvanceBits(-1));
            Assert.AreEqual(13, reader.positionInBits);
            Assert.AreEqual(5UL, reader.ReadBits(3));
            Assert.AreEqual(0UL, reader.ReadBits(0));
            Assert.Throws<IndexOutOfRangeException>(() => reader.ReadBit());
            Assert.AreEqual(16, reader.positionInBits);
        }

        [Test]
        public void RewindingAWriterPreservesThePaddedReadEndUntilAWriteReset()
        {
            using var packer = BitPackerPool.Get();
            packer.WriteBits(0x5A5UL, 11);
            packer.SetBitPosition(3);
            Assert.AreEqual(1, packer.length);
            packer.ResetMode(true);
            Assert.AreEqual(3, packer.positionInBits);
            Assert.AreEqual(2, packer.length);
            Assert.AreEqual(13, packer.remainingBits);

            packer.ResetPosition();
            Assert.AreEqual(0x5A5UL, packer.ReadBits(11));
            Assert.AreEqual(5, packer.remainingBits);
            packer.ResetPositionAndMode(false);
            Assert.IsTrue(packer.isWriting);
            Assert.AreEqual(0, packer.length);
            packer.ResetPositionAndMode(true);
            Assert.AreEqual(0, packer.remainingBits);
            Assert.Throws<IndexOutOfRangeException>(() => packer.ReadBit());
        }

        [Test]
        public void BackpatchesExtendTheReadEndWithoutAdvancingTheWriter()
        {
            using var packer = BitPackerPool.Get();
            Assert.AreEqual(0, packer.AdvanceOneBitAndSet());
            packer.WriteBitsAt(7, 0xA5, 8);
            packer.WriteAt(17, true);
            Assert.AreEqual(1, packer.positionInBits);
            Assert.AreEqual(1, packer.length);

            packer.AdvanceBits(15);
            packer.ResetFlagAtAndMovePosition(0);
            Assert.AreEqual(1, packer.positionInBits);
            packer.ResetPositionAndMode(true);
            Assert.AreEqual(24, packer.remainingBits);
            Assert.IsFalse(packer.ReadBit());
            packer.SetBitPosition(7);
            Assert.AreEqual(0xA5UL, packer.ReadBits(8));
            packer.SkipBits(2);
            Assert.IsTrue(packer.ReadBit());
        }

        [Test]
        public void CopyUsesTheSliceStartWhileConsumingCopyUsesTheCurrentPosition()
        {
            using var source = BitPackerPool.Get(new ByteData(new byte[] { 0, 0xD6, 0x35 }, 1, 2));
            using var destination = BitPackerPool.Get();
            source.SkipBits(3);
            destination.WriteBit(true);
            destination.WriteBitsWithoutConsumingIt(source, 8);
            Assert.AreEqual(11, source.positionInBits);
            destination.WriteBits(source, 8);
            Assert.AreEqual(19, source.positionInBits);
            Assert.Throws<IndexOutOfRangeException>(() => destination.WriteBits(source, 6));
            Assert.AreEqual(19, source.positionInBits);
            Assert.AreEqual(17, destination.positionInBits);

            destination.ResetPositionAndMode(true);
            Assert.IsTrue(destination.ReadBit());
            Assert.AreEqual(0xD6UL, destination.ReadBits(8));
            Assert.AreEqual(0xBAUL, destination.ReadBits(8));
        }

        [Test]
        public void InvalidWrapperRangesLeaveThePreviousBufferAndReadWindowIntact()
        {
            var bytes = new byte[] { 0, 0xA5 };
            using var reader = BitPackerPool.Get(new ByteData(bytes, 1, 1));
            reader.SkipBits(4);
            var other = new byte[2];
            Assert.Throws<ArgumentOutOfRangeException>(() => reader.MakeWrapper(new ByteData(other, -1, 1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => reader.MakeWrapper(new ByteData(other, 1, 2)));
            Assert.AreSame(bytes, reader.buffer);
            Assert.AreEqual(12, reader.positionInBits);
            Assert.AreEqual(4, reader.remainingBits);
            Assert.AreEqual(0xAUL, reader.ReadBits(4));
        }

        [Test]
        public void ReturningAWrapperReleasesExternalStorageAndResetsBothBounds()
        {
            var external = new byte[] { 0x11, 0x22, 0x33 };
            var wrapper = BitPackerPool.Get(new ByteData(external, 1, 2));
            wrapper.SkipBits(3);
            wrapper.Dispose();

            // Inspect the synchronous reset before any further rental on this thread.
            Assert.AreEqual(0, wrapper.buffer.Length);
            Assert.AreEqual(0, wrapper.positionInBits);
            Assert.AreEqual(0, wrapper.remainingBits);
            Assert.IsTrue(wrapper.isWriting);

            using var next = BitPackerPool.Get(new byte[] { 0x77 });
            Assert.AreEqual(8, next.remainingBits);
            Assert.AreEqual(0x77UL, next.ReadBits(8));
            CollectionAssert.AreEqual(new byte[] { 0x11, 0x22, 0x33 }, external);
        }
    }
}
