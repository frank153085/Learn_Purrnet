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
        public void WordAndTailCopiesRespectBothBitOffsetsAndPhysicalEnd()
        {
            var random = new Random(401);
            for (int origin = 0; origin < 8; ++origin)
            for (int start = 0; start < 8; ++start)
            foreach (int bits in new[] { 1, 7, 8, 9, 63, 64, 65, 79, 80, 127, 128, 129 })
            {
                var source = new byte[(origin + bits + 7) / 8];
                var target = new byte[(start + bits + 7) / 8];
                random.NextBytes(source);
                random.NextBytes(target);
                var expected = (byte[])target.Clone();
                for (int i = 0; i < bits; ++i)
                {
                    int bit = (source[(origin + i) >> 3] >> ((origin + i) & 7)) & 1;
                    int index = (start + i) >> 3;
                    int mask = 1 << ((start + i) & 7);
                    expected[index] = (byte)((expected[index] & ~mask) | (bit * mask));
                }

                BitBuffer.Copy(source, origin, target, start, bits, padded: false);
                CollectionAssert.AreEqual(expected, target, $"origin {origin}, start {start}, bits {bits}");
            }
        }

        [Test]
        public void RightwardSpanAliasRetainsLegacyForwardWordOrder()
        {
            // WriteBytes streams words from the live span. BitData copies, by contrast,
            // promise to preserve the original source bits across overlapping views.
            using var writer = BitPackerPool.Get();
            for (byte i = 0; i < 20; ++i)
                writer.WriteBits(i, 8);
            writer.SetBitPosition(9);
            writer.WriteBytes(writer.buffer.AsSpan(0, 16));
            Assert.AreEqual(137, writer.positionInBits);
            CollectionAssert.AreEqual(new byte[]
            {
                0, 1, 2, 4, 6, 8, 10, 12, 14, 28, 18, 20, 22, 24, 26, 28, 30, 16, 18, 19
            }, new ArraySegment<byte>(writer.buffer, 0, 20));
        }

        [Test]
        public void TruncatedUnalignedByteRangeChangesNeitherDestinationNorCursor()
        {
            var bytes = new byte[18];
            Array.Fill(bytes, (byte)0xc6);
            using var view = BitPackerPool.Get(new ByteData(bytes, 1, 16));
            view.SkipBits(1);
            var destination = new byte[16];
            Assert.Throws<IndexOutOfRangeException>(() => view.ReadBytes(destination));
            Assert.AreEqual(9, view.positionInBits);
            CollectionAssert.AreEqual(new byte[16], destination);
            Assert.Throws<IndexOutOfRangeException>(() => view.WriteBytes(destination));
            Assert.AreEqual(9, view.positionInBits);
            Assert.IsTrue(Array.TrueForAll(bytes, b => b == 0xc6));
        }

        [Test]
        public void UnalignedBulkWritesPreserveSurroundingBitsAndSourceCursor()
        {
            var bytes = new byte[26];
            for (int i = 0; i < bytes.Length; ++i) bytes[i] = (byte)(0xd7 + i * 37);
            using var reader = BitPackerPool.Get(new ByteData(bytes, 1, bytes.Length - 1));
            using var writer = BitPackerPool.Get();
            var expected = new byte[32];
            writer.EnsureBitsExist(expected.Length * 8);
            for (int offset = 1; offset <= 7; ++offset)
            foreach (int bits in new[] { 56, 63, 64, 65, 72, 80, 120, 127, 128, 129, 136, 191, 192, 193 })
            {
                int start = 8 + offset;
                Array.Fill(expected, (byte)0xa5);
                for (int i = 0; i < bits; ++i)
                {
                    int target = start + i;
                    int mask = 1 << (target & 7);
                    int bit = (bytes[1 + (i >> 3)] >> (i & 7)) & 1;
                    expected[target >> 3] = (byte)((expected[target >> 3] & ~mask) | (bit * mask));
                }

                void Check(bool span)
                {
                    Array.Fill(writer.buffer, (byte)0xa5, 0, expected.Length);
                    writer.SetBitPosition(start);
                    if (span) writer.WriteBytes(bytes.AsSpan(1, bits >> 3));
                    else writer.WriteBitDataWithoutConsumingIt(new BitData(reader, 8, bits));
                    Assert.AreEqual(8, reader.positionInBits);
                    Assert.AreEqual(start + bits, writer.positionInBits);
                    CollectionAssert.AreEqual(expected, new ArraySegment<byte>(writer.buffer, 0, expected.Length),
                        $"offset {offset}, bits {bits}, span {span}");
                }

                Check(false);
                if ((bits & 7) == 0) Check(true);
            }
        }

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
