using System;
using System.Runtime.Serialization;
using System.Text;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class ObjectCodecTests
    {
        private const int Marker = 0x355;

        private static void AppendMarkerAndRewind(BitPacker stream)
        {
            stream.WriteBits(Marker, 10);
            stream.ResetPositionAndMode(true);
        }

        private static void AssertMarker(BitPacker stream) => Assert.AreEqual(Marker, stream.ReadBits(10));

        [Test]
        public void BoundsIntUsesTheExistingFloatingCenterBytes()
        {
            var bounds = new BoundsInt(-10, -3, 5, 5, 2, 3);
            // Original serializer writes center.y, center.x, center.z as IEEE 754, then size.x/y/z.
            byte[] original =
            {
                0, 0, 0, 0xc0, 0, 0, 0xf0, 0xc0, 0, 0, 0xd0, 0x40,
                5, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0
            };
            using var output = BitPackerPool.Get();
            BitPackerUnityExtensions.Write(output, bounds);
            CollectionAssert.AreEqual(original, output.ToByteData().span.ToArray());
            using var input = BitPackerPool.Get(original);
            var decoded = default(BoundsInt);
            BitPackerUnityExtensions.Read(input, ref decoded);
            Assert.AreEqual(bounds, decoded);
            Assert.AreEqual(0, input.remainingBits);
        }

        [TestCase(-16, -2, -33, 7, 0, 1)]
        [TestCase(3, 2, 1, 0, 0, 0)]
        [TestCase(-1, -8, 2, -1, 8, 9)]
        public void BoundsIntRecoversTheCornerAtUnalignedOffsets(int x, int y, int z, int w, int h, int d)
        {
            using var stream = BitPackerPool.Get();
            var bounds = new BoundsInt(x, y, z, w, h, d);
            stream.WriteBits(6, 3);
            Packer<BoundsInt>.Write(stream, bounds);
            AppendMarkerAndRewind(stream);
            Assert.AreEqual(6, stream.ReadBits(3));
            Assert.AreEqual(bounds, Packer<BoundsInt>.Read(stream));
            AssertMarker(stream);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("Aé中Ωxyz12345")]
        public void ByteStringsAndUtf8KeepDistinctWireFormats(string text)
        {
            using var stream = BitPackerPool.Get();
            PackStrings.Write(stream, text);
            Assert.AreEqual(text == null ? 1 : 33 + text.Length * 8, stream.positionInBits);
            int start = stream.positionInBits;
            StringUTF8Extensions.Write(stream, text);
            Assert.AreEqual(text == null ? 1 : 32 + Encoding.UTF8.GetByteCount(text) * 8, stream.positionInBits - start);
            AppendMarkerAndRewind(stream);
            string decoded = "old";
            PackStrings.Read(stream, ref decoded);
            var expected = text == null ? null : new string(Array.ConvertAll(text.ToCharArray(), c => (char)(byte)c));
            Assert.AreEqual(expected, decoded);
            StringUTF8 unicode = "old";
            StringUTF8Extensions.Read(stream, ref unicode);
            Assert.AreEqual(text, unicode.value);
            Assert.AreEqual(text?.GetHashCode() ?? 0, unicode.GetHashCode());
            AssertMarker(stream);
        }

        [Test]
        public void OversizeWritesAndTruncatedByteStringsLeaveTheFieldBoundaryIntact()
        {
            using var stream = BitPackerPool.Get();
            stream.WriteBits(5, 3);
            Assert.Throws<ArgumentOutOfRangeException>(() => PackStrings.Write(stream, new string('z', 65537)));
            Assert.AreEqual(3, stream.positionInBits);
            stream.WriteBit(true);
            stream.WriteBits(3, 32);
            stream.WriteBits(1, 8);
            stream.ResetPositionAndMode(true);
            stream.SkipBits(3);
            string old = "old";
            Assert.Throws<SerializationException>(() => PackStrings.Read(stream, ref old));
            Assert.AreEqual(3, stream.positionInBits);
            Assert.AreEqual("old", old);
        }

        [Test]
        public void NullAndUnspawnedReferencesDoNotLeakTheOldIdentity()
        {
            var go = new GameObject("unspawned");
            try
            {
                var original = go.AddComponent<NetworkIdentity>();
                using var stream = BitPackerPool.Get();
                PackNetworkIdentity.WriteIdentity(stream, original);
                PackNetworkIdentity.WriteTransform(stream, null);
                AppendMarkerAndRewind(stream);
                NetworkIdentity identity = original;
                PackNetworkIdentity.ReadIdentity(stream, ref identity);
                Assert.IsNull(identity);
                Transform transform = go.transform;
                PackNetworkIdentity.ReadTransform(stream, ref transform);
                Assert.IsNull(transform);
                AssertMarker(stream);
            }
            finally { UnityProxy.DestroyImmediateDirectly(go); }
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void MissingPrefabOrNetworkAssetClearsReusedTargetAndConsumesItsId(int format)
        {
            var go = new GameObject("previous target");
            try
            {
                using var stream = BitPackerPool.Get();
                stream.WriteBit(true);
                stream.WriteBit(false);
                stream.WriteBit(format != 0);
                if (format != 0)
                {
                    stream.WriteBit(format == 1);
                    stream.WriteBit(true);
                    Packer<NetworkAssetID>.Write(stream, new NetworkAssetID(12345));
                }
                else Packer<PrefabID>.Write(stream, new PrefabID(12345));
                AppendMarkerAndRewind(stream);
                var result = go.transform;
                PackNetworkIdentity.ReadTransform(stream, ref result);
                Assert.IsNull(result);
                AssertMarker(stream);
            }
            finally { UnityProxy.DestroyImmediateDirectly(go); }
        }

        [Test]
        public void ReplacingAWrapperNeverWritesIntoItsBorrowedArray()
        {
            var borrowed = new byte[32];
            BitPacker target = BitPackerPool.Get(new ByteData(borrowed, 7, 5));
            try
            {
                using var stream = BitPackerPool.Get();
                stream.WriteBits(3, 2);
                PackByteData.Write(stream, new ByteData(new byte[] { 61, 1, 2, 3, 62 }, 1, 3));
                AppendMarkerAndRewind(stream);
                stream.SkipBits(2);
                PackByteData.Read(stream, ref target);
                Assert.IsFalse(target.isWrapper);
                Assert.AreEqual(24, target.remainingBits);
                CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, target.ToByteData().span.ToArray());
                CollectionAssert.AreEqual(new byte[32], borrowed);
                AssertMarker(stream);
            }
            finally { target.Dispose(); }
        }

        [Test]
        public void BitDataSliceStartsAtItsAbsoluteBitOriginWithoutConsumingTheSource()
        {
            using var input = BitPackerPool.Get(new ByteData(new byte[] { 0xff, 0xb8, 0x01, 0xff }, 1, 2));
            using var stream = BitPackerPool.Get();
            var view = new BitData(input, 11, 6);
            stream.WriteBit(true);
            PackByteData.Write(stream, view);
            Assert.AreEqual(8, input.positionInBits);
            AppendMarkerAndRewind(stream);
            Assert.IsTrue(stream.ReadBit());
            BitData slice = default;
            PackByteData.Read(stream, ref slice);
            Assert.AreEqual(6, slice.bitLength.value);
            using (slice.AutoScope())
                Assert.AreEqual(0x37, stream.ReadBits(6));
            AssertMarker(stream);
        }

        private sealed class Replaced : IDisposable
        {
            public int disposals;
            public void Dispose() => ++disposals;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ChangingAnObjectToNullOrADifferentTypeReleasesTheOldOutput(bool clear)
        {
            using var stream = BitPackerPool.Get();
            object next = clear ? null : (object)25;
            Assert.IsTrue(PackDeltaObj.WriteDeltaObject(stream, 10, next));
            AppendMarkerAndRewind(stream);
            var previous = new Replaced();
            object target = previous;
            PackDeltaObj.ReadDeltaObject(stream, 10, ref target);
            Assert.AreEqual(1, previous.disposals);
            Assert.AreEqual(next, target);
            AssertMarker(stream);
        }

        [Test]
        public void ChangedUtf8DeltaDocumentsTheLegacyLowByteFormat()
        {
            using var stream = BitPackerPool.Get();
            StringUTF8 before = "before", after = "é中";
            Assert.IsTrue(DeltaPacker<StringUTF8>.Write(stream, before, after));
            AppendMarkerAndRewind(stream);
            StringUTF8 decoded = default;
            DeltaPacker<StringUTF8>.Read(stream, before, ref decoded);
            Assert.AreEqual("é-", decoded.value);
            AssertMarker(stream);
        }

        [Test]
        public void ReusedLengthPrefixedPackerDoesNotRetainTailBytes()
        {
            using var stream = BitPackerPool.Get();
            using var source = BitPackerPool.Get(new ByteData(new byte[] { 9, 1, 2, 8 }, 1, 2));
            PackByteData.Write(stream, new BitPackerWithLength(2, source));
            PackByteData.Write(stream, default(BitPackerWithLength));
            AppendMarkerAndRewind(stream);
            BitPackerWithLength received = default;
            PackByteData.Read(stream, ref received);
            try
            {
                var first = received.packer;
                Assert.AreEqual(2, received.originalLength);
                Assert.AreEqual(513, first.ReadBits(16));
                PackByteData.Read(stream, ref received);
                Assert.AreSame(first, received.packer);
                Assert.AreEqual(0, received.packer.remainingBits);
                Assert.AreEqual(0, received.originalLength);
                AssertMarker(stream);
            }
            finally { received.Dispose(); }
        }

        [Test]
        public void OwnershipRunsCannotWrapFromTheLastIdToZero()
        {
            using var stream = BitPackerPool.Get();
            using var list = DisposableList<NetworkID>.Create();
            var ids = new[] { ulong.MaxValue - 1, ulong.MaxValue, 0UL, 1UL, 2UL, 3UL, 4UL };
            foreach (ulong id in ids) list.Add(new NetworkID(id));
            var packet = new OwnershipChange { identities = list, isAdding = true };
            PackOwnerShipChange.WriteOwnershipChange(stream, packet);
            AppendMarkerAndRewind(stream);
            OwnershipChange read = default;
            try
            {
                PackOwnerShipChange.ReadOwnershipChange(stream, ref read);
                Assert.AreEqual(ids.Length, read.identities.Count);
                for (int i = 0; i < ids.Length; i++)
                    Assert.AreEqual(ids[i], read.identities[i].id.value);
                AssertMarker(stream);
            }
            finally { read.Dispose(); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void UnchangedDeltaCopiesBeforeReleasingItsAliasedDestination(bool constrained)
        {
            using var stream = BitPackerPool.Get();
            stream.WriteBit(false);
            AppendMarkerAndRewind(stream);
            var result = BitPackerPool.Get();
            result.WriteBits(51, 8);
            try
            {
                bool changed = constrained
                    ? DeltaReadingScope.ContinueDisposable(stream, result, ref result)
                    : DeltaReadingScope.Continue(stream, result, ref result);
                Assert.IsFalse(changed);
                result.ResetPositionAndMode(true);
                Assert.AreEqual(51, result.ReadBits(8));
                AssertMarker(stream);
            }
            finally { result.Dispose(); }
        }
    }
}
