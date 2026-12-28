using System;
using System.Runtime.Serialization;
using System.Text;
using NUnit.Framework;
using PurrNet.Packing;
using PurrNet.Transports;

namespace PurrNet.Tests
{
    public sealed class BitPackerSliceTests
    {
        [Test]
        public void IncompleteStringHeaderPreservesTheSliceCursor()
        {
            using var reader = BitPackerPool.Get(new ByteData(new byte[] { 0xff, 0x08, 0 }, 1, 1));
            reader.SkipBits(3);
            Assert.Throws<IndexOutOfRangeException>(() => reader.ReadString(Encoding.UTF8));
            Assert.AreEqual(11, reader.positionInBits);
            Assert.IsTrue(reader.ReadBit());
        }

        [TestCase(0)]
        [TestCase(5)]
        public void InvalidStringLengthOrEncodingDoesNotConsumeTheHeader(int start)
        {
            using var reader = BitPackerPool.Get();
            reader.AdvanceBits(start);
            reader.WriteBit(true);
            reader.WriteBits(2, 31);
            reader.WriteBits(0xff, 8);
            reader.ResetPositionAndMode(true);
            reader.SkipBits(start);
            Assert.Throws<SerializationException>(() => reader.ReadString(Encoding.UTF8));
            Assert.AreEqual(start, reader.positionInBits);
            reader.ResetMode(false);
            reader.WriteBitsAt(start + 1, 1, 31);
            reader.ResetMode(true);
            Assert.Throws<DecoderFallbackException>(() => reader.ReadString(new UTF8Encoding(false, true)));
            Assert.AreEqual(start, reader.positionInBits);
        }

        [TestCase(0)]
        [TestCase(3)]
        public void ValidStringsUseTheOriginalBitLayout(int start)
        {
            using var data = BitPackerPool.Get();
            data.AdvanceBits(start);
            data.WriteString(Encoding.UTF8, null);
            data.WriteString(Encoding.UTF8, "");
            string text = new string('猫', 100);
            data.WriteString(Encoding.UTF8, text);
            int end = data.positionInBits;
            Assert.AreEqual(start + 1 + 32 + 32 + 300 * 8, end);
            data.ResetPositionAndMode(true);
            data.SkipBits(start);
            Assert.IsNull(data.ReadString(Encoding.UTF8));
            Assert.AreEqual("", data.ReadString(Encoding.UTF8));
            Assert.AreEqual(text, data.ReadString(Encoding.UTF8));
            Assert.AreEqual(end, data.positionInBits);
        }

        [TestCase(0, 8, 117)]
        [TestCase(3, 11, 169)]
        [TestCase(2, 5, 128)]
        [TestCase(14, 1, 131)]
        [TestCase(8, 16, 152)]
        public void OverlappingBitViewsCopyTheOriginalRange(int source, int target, int bits)
        {
            using var destination = BitPackerPool.Get();
            var bytes = new byte[24];
            for (int i = 0; i < bytes.Length; ++i) bytes[i] = (byte)(0x93 + i * 37);
            destination.WriteBytes(bytes);
            destination.SetBitPosition(target);
            using var reader = BitPackerPool.Get(new ByteData(destination.buffer, 0, bytes.Length));
            reader.SkipBits(7);
            destination.WriteBitDataWithoutConsumingIt(new BitData(reader, source, bits));
            Assert.AreEqual(7, reader.positionInBits);
            Assert.AreEqual(target + bits, destination.positionInBits);
            for (int i = 0; i < bytes.Length * 8; ++i)
            {
                int origin = i >= target && i < target + bits ? source + i - target : i;
                Assert.AreEqual((bytes[origin / 8] >> (origin & 7)) & 1,
                    (destination.buffer[i / 8] >> (i & 7)) & 1, $"bit {i}");
            }
        }

        [Test]
        public void DuplicatedBitDataSurvivesScopeFailureAndSourceMutation()
        {
            var bytes = new byte[] { 0, 0x58, 0xab, 0x31 };
            using var reader = BitPackerPool.Get(new ByteData(bytes, 1, 2));
            var slice = new BitData(reader, 11, 11);
            using var copy = slice.Duplicate();
            Assert.Throws<IndexOutOfRangeException>(() =>
            {
                using var scope = slice.AutoScope();
                reader.ReadBits(14);
            });
            Assert.AreEqual(8, reader.positionInBits);
            Array.Clear(bytes, 0, bytes.Length);
            copy.packer.ResetPositionAndMode(true);
            Assert.AreEqual((0xab58UL >> 3) & 0x7ff, copy.packer.ReadBits(11));
        }

        [Test]
        public void CopyChecksWrittenBytesBeforeGrowingEitherBuffer()
        {
            using var source = BitPackerPool.Get();
            using var target = BitPackerPool.Get();
            source.WriteBits(0xab, 8);
            target.WriteBit(true);
            var sourceBuffer = source.buffer;
            var targetBuffer = target.buffer;
            int oversized = (Math.Max(sourceBuffer.Length, targetBuffer.Length) + 1) * 8;
            Assert.Throws<IndexOutOfRangeException>(() => target.WriteBitsWithoutConsumingIt(source, oversized));
            Assert.Throws<IndexOutOfRangeException>(() => target.WriteBits(source, 1));
            Assert.AreSame(sourceBuffer, source.buffer);
            Assert.AreSame(targetBuffer, target.buffer);
            Assert.AreEqual(8, source.positionInBits);
            Assert.AreEqual(1, target.positionInBits);
            source.SetBitPosition(0);
            target.WriteBits(source, 8);
            target.ResetPositionAndMode(true);
            Assert.AreEqual(0x157UL, target.ReadBits(9));
        }

        [Test]
        public void InvalidSlicesReturnTheirRentalsAndDropExternalReferences()
        {
            var backing = new byte[] { 1, 2 };
            var wrapper = BitPackerPool.Get(backing);
            wrapper.Dispose();
            Assert.AreNotSame(backing, wrapper.buffer);
            Assert.Throws<ArgumentOutOfRangeException>(() => BitPackerPool.Get(new ByteData(backing, 1, 2)));
            using var reader = BitPackerPool.Get(new ByteData(backing, 1, 1));
            Assert.AreSame(wrapper, reader);
            var destination = BitPackerPool.Get();
            destination.Dispose();
            Assert.Throws<IndexOutOfRangeException>(() => new BitData(reader, 0, 8).Duplicate());
            using var next = BitPackerPool.Get();
            Assert.AreSame(destination, next);
            Assert.AreEqual(0, next.positionInBits);
            Assert.AreEqual(8, reader.positionInBits);
        }

        [Test]
        public void BufferWriterSuppliesWritableStorageWithoutASizeHint()
        {
            using var writer = new BitPackerWrapper(BitPackerPool.Get());
            Assert.Greater(writer.GetSpan().Length, 0);
            writer.GetSpan()[0] = 0x53;
            writer.Advance(1);
            Assert.Greater(writer.GetMemory().Length, 0);
            writer.GetMemory().Span[0] = 0x82;
            writer.Advance(1);
            writer.packer.ResetPositionAndMode(true);
            Assert.AreEqual(0x8253UL, writer.packer.ReadBits(16));
        }

        [Test]
        public void RegisteredIntReadersAndWritersInteroperateAcrossTheNativeAndManagedPaths()
        {
            NetworkManager.CallAllRegisters();
            Assert.IsTrue(NativePacker<int>.HasPacker());
            Assert.IsTrue(NativeDeltaPacker<int>.HasPacker());
            Assert.IsTrue(DeltaPacker<int>.HasPacker());
            using var data = BitPackerPool.Get();
            Packer<int>.Write(data, -77);
            NativePacker<int>.Write(data, 919);
            DeltaPacker<int>.Write(data, 919, 920);
            NativeDeltaPacker<int>.Write(data, 920, -41);
            int end = data.positionInBits;
            data.ResetPositionAndMode(true);
            int result = 0;
            NativePacker<int>.Read(data, ref result);
            Assert.AreEqual(-77, result);
            Assert.AreEqual(919, Packer<int>.Read(data));
            NativeDeltaPacker<int>.Read(data, 919, ref result);
            Assert.AreEqual(920, result);
            DeltaPacker<int>.Read(data, 920, ref result);
            Assert.AreEqual(-41, result);
            Assert.AreEqual(end, data.positionInBits);
        }
    }
}
