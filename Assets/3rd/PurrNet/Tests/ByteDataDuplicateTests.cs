using System;
using NUnit.Framework;
using PurrNet.Packing;
using PurrNet.Transports;

namespace PurrNet.Tests
{
    public sealed class ByteDataDuplicateTests
    {
        [Test]
        public void RegisteredCopyDuplicatesTheSlice()
        {
            NetworkManager.CallAllRegisters();
            var source = new ByteData(new byte[] { 9, 7, 0, 8 }, 1, 2);
            var copy = PurrCopy<ByteData>.Duplicate(source);
            CollectionAssert.AreEqual(new byte[] { 7, 0 }, copy.data);
            Assert.AreEqual(0, copy.offset);
        }

        [Test]
        public void MissingBufferRemainsInvalid() =>
            Assert.Throws<ArgumentNullException>(() => default(ByteData).Duplicate());

        [TestCase(0, 5)]
        [TestCase(0, 2)]
        [TestCase(1, 3)]
        [TestCase(3, 2)]
        [TestCase(5, 0)]
        public void DuplicateCopiesOnlyTheSelectedBytesAndOwnsItsBuffer(int offset, int length)
        {
            var buffer = new byte[] { 0xF0, 0, 7, 0xAB, 0xFF };
            var source = new ByteData(new ArraySegment<byte>(buffer, offset, length));
            var expected = source.span.ToArray();

            var copy = source.Duplicate();

            Assert.AreEqual(0, copy.offset);
            Assert.AreEqual(length, copy.length);
            Assert.AreEqual(length, copy.data.Length);
            Assert.AreNotSame(buffer, copy.data);
            Assert.AreEqual(source, copy);
            Array.Clear(buffer, 0, buffer.Length);
            CollectionAssert.AreEqual(expected, copy.data);
        }
    }
}
