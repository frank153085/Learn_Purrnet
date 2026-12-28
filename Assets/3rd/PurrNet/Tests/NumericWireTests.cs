using System;
using System.Runtime.Serialization;
using NUnit.Framework;
using PurrNet.Packing;
using UnityEngine;
using Half = PurrNet.Packing.Half;

namespace PurrNet.Tests
{
    public sealed class NumericWireTests
    {
        [OneTimeSetUp]
        public void Register() => NetworkManager.CallAllRegisters();

        [Test]
        public void QuantizedConversionsPreserveLowBitsAtIntegerExtremes()
        {
            foreach (int n in new[] { 0, -1, 1, 16777217, -16777217, int.MaxValue, int.MinValue })
            {
                CompressedFloat encoded = new PackedInt(n);
                Assert.AreEqual(n, encoded.rounded);
                Assert.AreEqual(n, ((PackedInt)encoded).value);
                Assert.AreEqual(n, new CompressedFloat(n).ToPackedInt().value);
            }
        }

        [Test]
        public void BoxedSizeHasTheSameEqualityAsTypedSize()
        {
            object value = new Size(12);
            Assert.IsTrue(value.Equals(new Size(12)));
            Assert.IsFalse(value.Equals(new Size(13)));
            Assert.IsFalse(value.Equals(new PackedULong(12)));
        }

        [Test]
        public void HalfEqualityDistinguishesOperatorsFromNaNKeysAndPreservesRawWireBits()
        {
            var minusZero = Half.FromRawValue(0x8000);
            var plusZero = Half.FromRawValue(0);
            var otherNaN = Half.FromRawValue(0x7e03);
            Assert.IsTrue(minusZero == plusZero);
            Assert.AreEqual(0, minusZero.CompareTo(plusZero));
            Assert.AreEqual(plusZero.GetHashCode(), minusZero.GetHashCode());
            Assert.IsTrue(otherNaN != Half.FromRawValue(0x7e03));
            Assert.IsTrue(otherNaN.Equals(Half.NaN));
            Assert.AreEqual(otherNaN.GetHashCode(), Half.NaN.GetHashCode());
            using var data = BitPackerPool.Get();
            Packer<Half>.Write(data, minusZero);
            DeltaPacker<Half>.Write(data, minusZero, plusZero);
            DeltaPacker<Half>.Write(data, plusZero, otherNaN);
            int written = data.positionInBits;
            data.ResetPositionAndMode(true);
            var first = Packer<Half>.Read(data);
            Assert.AreEqual(0x8000, first.rawValue);
            Half result = default;
            DeltaPacker<Half>.Read(data, first, ref result);
            Assert.AreEqual(0, result.rawValue);
            DeltaPacker<Half>.Read(data, plusZero, ref result);
            Assert.AreEqual(0x7e03, result.rawValue);
            Assert.AreEqual(written, data.positionInBits);
        }

        [Test]
        public void EverySignedByteAndShortCanRoundTripZigzag()
        {
            for (int n = short.MinValue; n <= short.MaxValue; n++)
            {
                if (PackingIntegers.ZigzagDecode(PackingIntegers.ZigzagEncode((short)n)) != n)
                    Assert.Fail("Int16 " + n);
                if (n >= sbyte.MinValue && n <= sbyte.MaxValue &&
                    PackingIntegers.ZigzagDecode(PackingIntegers.ZigzagEncode((sbyte)n)) != n)
                    Assert.Fail("Int8 " + n);
            }
        }

        [Test]
        public void PrefixFitsOrFailsBeforeTouchingAdjacentData()
        {
            using var data = BitPackerPool.Get();
            data.WriteBit(true);
            Assert.Throws<ArgumentOutOfRangeException>(() => PackingIntegers.WritePrefixed(data, 128UL, 8));
            Assert.Throws<ArgumentOutOfRangeException>(() => PackingIntegers.WritePrefixed(data, 64UL, 5));
            Assert.AreEqual(1, data.positionInBits);
            PackingIntegers.WritePrefixed(data, 127UL, 8);
            PackingIntegers.WritePrefixed(data, ulong.MaxValue, 65);
            data.WriteBit(false);
            int written = data.positionInBits;
            data.ResetPositionAndMode(true);
            Assert.IsTrue(data.ReadBit());
            ulong read = 0;
            PackingIntegers.ReadPrefixed(data, ref read, 8);
            Assert.AreEqual(127UL, read);
            PackingIntegers.ReadPrefixed(data, ref read, 65);
            Assert.AreEqual(ulong.MaxValue, read);
            Assert.IsFalse(data.ReadBit());
            Assert.AreEqual(written, data.positionInBits);
        }

        [Test]
        public void TruncatedOrInvalidPrefixLeavesDestinationAndCursorIntact()
        {
            using var data = BitPackerPool.Get();
            data.WriteBits(7, 3);
            data.ResetPositionAndMode(true);
            ulong value = 35;
            Assert.Throws<SerializationException>(() => PackingIntegers.ReadPrefixed(data, ref value, 5));
            Assert.Throws<IndexOutOfRangeException>(() => PackingIntegers.ReadPrefixed(data, ref value, 8));
            Assert.AreEqual(35UL, value);
            Assert.Zero(data.positionInBits);
        }

        [Test]
        public void RotationsAndVectorsStayWithinQuantizationBounds()
        {
            using var data = BitPackerPool.Get();
            PackedQuaternion previous = Quaternion.identity;
            for (int i = 0; i <= 360; i += 3)
            {
                var rotation = Quaternion.Euler(i, -i * .25f, i * .7f);
                var quantized = new PackedQuaternion(rotation);
                data.ResetPositionAndMode(false);
                DeltaPacker<PackedQuaternion>.Write(data, previous, quantized);
                int written = data.positionInBits;
                data.ResetPositionAndMode(true);
                PackedQuaternion decoded = default;
                DeltaPacker<PackedQuaternion>.Read(data, previous, ref decoded);
                Assert.AreEqual(quantized, decoded);
                // Three rounded coordinates, then a reconstructed component of magnitude >= 1/2.
                // Allow its final rounding and Unity's single precision acos.
                float step = 1f / (1 << (NormalizedFloat.BIT_RESOLUTION - 1));
                float angleBudget = (2f * Mathf.Sqrt(3f) + 1f) * step * Mathf.Rad2Deg + .01f;
                Assert.LessOrEqual(Quaternion.Angle(rotation, decoded), angleBudget);
                Assert.AreEqual(written, data.positionInBits);
                previous = decoded;
                var raw = new Vector3(i / 7f, -i / 11f, i / 37f);
                Assert.Less((raw - (Vector3)(CompressedVector3)raw).magnitude, .001f);
            }
        }
    }
}
