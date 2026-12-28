using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using NUnit.Framework;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using Unity.Collections;

namespace PurrNet.Tests
{
    public sealed class CollectionCodecLifetimeTests
    {
        [OneTimeSetUp]
        public void RegisterCodecs()
        {
            NetworkManager.LoadOrGenerateHashes();
            PackCollections.RegisterStack<int>();
            PackCollections.RegisterList<int>();
            PackCollections.RegisterArray<int>();
            PackCollections.RegisterDisposableDictionary<int, int>();
            PackCollections.RegisterDisposableHashSet<int>();
            PackCollections.RegisterDisposableArray<int>();
            PackCollections.RegisterNativeList<int>();
            PackCollections.RegisterNativeArray<int>();
        }

        private static T Delta<T>(T baseline, T target, T destination)
        {
            using var bits = BitPackerPool.Get();
            DeltaPacker<T>.Write(bits, baseline, target);
            int end = bits.positionInBits;
            bits.ResetPositionAndMode(true);
            DeltaPacker<T>.Read(bits, baseline, ref destination);
            Assert.AreEqual(end, bits.positionInBits);
            return destination;
        }

        [Test]
        public void TruncatedSetHeaderRetiresOnlyTheDestinationLease()
        {
            var destination = DisposableHashSet<int>.Create();
            destination.Add(7);
            var previousLease = destination;
            using var unrelated = DisposableHashSet<int>.Create();
            unrelated.Add(9);
            using var reader = BitPackerPool.Get(new ByteData(new byte[] { 0xff, 1, 0xff }, 1, 1));
            Assert.Throws<IndexOutOfRangeException>(() => reader.ReadDisposableHashSet(ref destination));
            Assert.IsTrue(previousLease.isDisposed);
            Assert.IsTrue(destination.isDisposed);
            Assert.IsTrue(unrelated.Contains(9));
            Assert.AreEqual(9, reader.positionInBits);
        }

        [Test]
        public void ManagedStackReadsLegacyTopFirstWithoutReversingIt()
        {
            var original = new Stack<int>(new[] { 9, 5, 2 });
            using var bits = BitPackerPool.Get();
            Packer<Stack<int>>.Write(bits, original);
            bits.ResetPositionAndMode(true);
            Assert.IsTrue(bits.ReadBit(), "Stack<T> matches the declared reference type");
            Assert.IsTrue(bits.ReadBit(), "Stack is present");
            long count = 0;
            bits.ReadInteger(ref count, 31);
            Assert.AreEqual(3, count);
            Assert.AreEqual(2, Packer<int>.Read(bits));
            bits.ResetPositionAndMode(true);
            var result = new Stack<int>(new[] { 7 });
            Packer<Stack<int>>.Read(bits, ref result);
            CollectionAssert.AreEqual(original, result);
            Assert.AreEqual(2, result.Pop());
        }

        [Test]
        public void ManagedDeltaDoesNotOverwriteTheBaselineWhenDestinationAliasesIt()
        {
            var array = new[] { 4, 2 };
            var list = new List<int>(array);
            var changed = new[] { 2, 7 };
            CollectionAssert.AreEqual(changed, Delta(array, changed, array));
            CollectionAssert.AreEqual(changed, Delta(list, new List<int>(changed), list));
            CollectionAssert.AreEqual(new[] { 4, 2 }, array);
            CollectionAssert.AreEqual(new[] { 4, 2 }, list);
            Assert.IsNull(Delta<int[]>(array, null, array));
            Assert.IsEmpty(Delta<List<int>>(null, new List<int>(), list));
        }

        [Test]
        public void AbsentBaselineDoesNotAppendToRecycledDestination()
        {
            using var target = DisposableList<int>.Create(new[] { 11, 2 });
            var stale = DisposableList<int>.Create(new[] { 9, 10 });
            using var decoded = Delta(default, target, stale);
            CollectionAssert.AreEqual(new[] { 11, 2 }, decoded);
        }

        [Test]
        public void MyersListDeltasCanClearAndCopyWithoutInvalidatingHistory()
        {
            using var source = DisposableList<int>.Create(new[] { 2, 7, 9 });
            using var copy = Delta(source, source, source);
            copy.list[0] = 3;
            Assert.AreEqual(2, source[0]);
            var cleared = Delta(source, default, source);
            Assert.IsTrue(cleared.isDisposed);
            Assert.AreEqual(3, source.Count);
        }

        [Test]
        public void ArrayExtensionAndRegisteredReaderWriteTheDestinationOnly()
        {
            var original = DisposableArray<int>.Create(new[] { 4, 1, 7 });
            using var next = DisposableArray<int>.Create(new[] { 7, 5, 4, 2 });
            var output = DisposableArray<int>.Create(new[] { 99 });
            try
            {
                using var bits = BitPackerPool.Get();
                bits.WriteDeltaDArray(original, next);
                bits.ResetPositionAndMode(true);
                bits.ReadDeltaDArray(ref original, ref output);
                CollectionAssert.AreEqual(next, output);
                using var copy = Delta(original, next, original);
                CollectionAssert.AreEqual(next, copy);
                CollectionAssert.AreEqual(new[] { 4, 1, 7 }, original);
            }
            finally
            {
                output.Dispose();
                original.Dispose();
            }
        }

        [Test]
        public void EmptyArraysSharingStorageStillOwnIndependentLeases()
        {
            using var baseline = DisposableArray<int>.Create(Array.Empty<int>());
            using var next = DisposableArray<int>.Create(new[] { 3 });
            using var previous = DisposableArray<int>.Create(Array.Empty<int>());
            using var output = Delta(baseline, next, previous);
            Assert.IsTrue(previous.isDisposed);
            Assert.IsFalse(baseline.isDisposed);
            CollectionAssert.AreEqual(next, output);
        }

        [TestCase(0, false)]
        [TestCase(1, false)]
        [TestCase(0, true)]
        [TestCase(1, true)]
        public void ShorterArrayDeltaRetiresOnlyTheIndependentOutput(int length, bool aliasesBaseline)
        {
            using var baseline = DisposableArray<int>.Create(new[] { 4, 1, 7 });
            using var target = DisposableArray<int>.Create(length == 0 ? Array.Empty<int>() : new[] { 1 });
            var destination = aliasesBaseline ? baseline : DisposableArray<int>.Create(new[] { 9, 8, 7, 6 });
            var previous = destination;
            try
            {
                destination = Delta(baseline, target, destination);
                Assert.IsFalse(destination.isDisposed);
                Assert.AreEqual(length, destination.Count);
                CollectionAssert.AreEqual(target, destination);
                Assert.AreEqual(!aliasesBaseline, previous.isDisposed);
                destination.Dispose();
                CollectionAssert.AreEqual(new[] { 4, 1, 7 }, baseline);
            }
            finally
            {
                destination.Dispose();
                if (!aliasesBaseline) previous.Dispose();
            }
        }

        [Test]
        public void DictionaryOrderChangesBecomeTheBaselineForSubsequentValueEdits()
        {
            var first = DisposableDictionary<int, int>.Create();
            var reordered = DisposableDictionary<int, int>.Create();
            try
            {
                first.Add(1, 10);
                first.Add(2, 20);
                reordered.Add(2, 20);
                reordered.Add(1, 10);
                using var received = Delta(first, reordered, first);
                CollectionAssert.AreEqual(new[] { 2, 1 }, received.KeysReadOnly);
                CollectionAssert.AreEqual(new[] { 1, 2 }, first.KeysReadOnly);
                var changed = reordered.Duplicate();
                try
                {
                    changed[2] = 30;
                    using var final = Delta(received, changed, received);
                    Assert.AreEqual(30, final[2]);
                    Assert.AreEqual(10, final[1]);
                    Assert.AreEqual(20, received[2]);
                }
                finally { changed.Dispose(); }
            }
            finally
            {
                first.Dispose();
                reordered.Dispose();
            }
        }

        [Test]
        public void SetDeltaCanReplaceAnAliasedResultAndReuseItsLease()
        {
            using var source = DisposableHashSet<int>.Create();
            source.Add(1);
            source.Add(7);
            using var target = DisposableHashSet<int>.Create();
            target.Add(1);
            target.Add(8);
            var decoded = Delta(source, target, source);
            var oldHandle = decoded;
            CollectionAssert.AreEquivalent(target, decoded);
            decoded.Dispose();
            using var next = DisposableHashSet<int>.Create();
            next.Add(9);
            Assert.IsTrue(oldHandle.isDisposed);
            Assert.IsTrue(source.Contains(7));
            CollectionAssert.AreEquivalent(new[] { 9 }, next);
        }

        private static NativeList<int> Native(params int[] items)
        {
            var list = new NativeList<int>(items.Length, Allocator.Temp);
            foreach (var item in items) list.Add(item);
            return list;
        }

        [TestCase(false)]
        [TestCase(true)]
        public void InvalidMyersEditsLeaveBothBaselinesIntact(bool truncate)
        {
            using var source = DisposableList<int>.Create(new[] { 7 });
            using var input = Native(7);
            using var additions = DisposableList<int>.Create(new[] { 2, 4, 6 });
            using var bits = BitPackerPool.Get();
            bits.WriteBit(true);
            bits.WriteBit(true);
            // Lengths 1 -> 4 -> 3 -> 2 -> 5 fit the limit, but six values were decoded.
            var add = new DiffOp<int>(OperationType.Add, 0, additions.Count, additions);
            bits.WriteOperation(add);
            bits.WriteOperation(new DiffOp<int>(OperationType.Delete, 0, 1));
            bits.WriteOperation(new DiffOp<int>(OperationType.Delete, 0, 1));
            bits.WriteOperation(add);
            bits.WriteOperation(DiffOp<int>.FinalOperation());
            using var reader = BitPackerPool.Get(new ByteData(bits.buffer, 0, bits.positionInBytes - (truncate ? 1 : 0)));
            var copy = source;
            var decoded = input;
            int previous = DeserializationLimits.maxCollectionLength;
            try
            {
                DeserializationLimits.maxCollectionLength = truncate ? 6 : 5;
                var error = truncate ? typeof(IndexOutOfRangeException) : typeof(SerializationException);
                Assert.Throws(error, () => MyersPackDisposableLists.ReadDisposableDeltaList(reader, source, ref copy));
                reader.ResetPosition();
                Assert.Throws(error, () => MyersPackNativeLists.ReadNativeListDelta(reader, input, ref decoded));
                Assert.IsTrue(copy.isDisposed);
                Assert.IsFalse(decoded.IsCreated);
                CollectionAssert.AreEqual(new[] { 7 }, source);
                CollectionAssert.AreEqual(new[] { 7 }, input.AsArray().ToArray());
            }
            finally
            {
                DeserializationLimits.maxCollectionLength = previous;
                if (decoded.IsCreated && !PackNativeCollections.SharesStorage(decoded, input)) decoded.Dispose();
                if (!copy.isDisposed && copy.rawList != source.rawList) copy.Dispose();
            }
        }

        [Test]
        public void NativeAndManagedEditsHaveTheSameWireRepresentation()
        {
            var random = new Random(20261228);
            for (int test = 0; test < 36; ++test)
            {
                int[] Items()
                {
                    var items = new int[random.Next(11)];
                    for (int i = 0; i < items.Length; ++i) items[i] = random.Next(-2, 4);
                    return items;
                }

                var before = Items();
                var after = Items();
                using var source = DisposableList<int>.Create(before);
                using var target = DisposableList<int>.Create(after);
                using var input = Native(before);
                using var output = Native(after);
                using var managed = BitPackerPool.Get();
                using var native = BitPackerPool.Get();
                MyersPackDisposableLists.WriteDisposableDeltaList(managed, source, target);
                MyersPackNativeLists.WriteNativeListDelta(native, input, output);
                Assert.AreEqual(managed.positionInBits, native.positionInBits);
                managed.ResetPositionAndMode(true);
                native.ResetPositionAndMode(true);
                var decoded = input;
                var copy = source;
                try
                {
                    MyersPackNativeLists.ReadNativeListDelta(managed, input, ref decoded);
                    MyersPackDisposableLists.ReadDisposableDeltaList(native, source, ref copy);
                    CollectionAssert.AreEqual(after, decoded.AsArray().ToArray());
                    CollectionAssert.AreEqual(after, copy);
                    CollectionAssert.AreEqual(before, input.AsArray().ToArray());
                    CollectionAssert.AreEqual(before, source);
                }
                finally
                {
                    if (decoded.IsCreated && !PackNativeCollections.SharesStorage(decoded, input))
                        decoded.Dispose();
                    copy.Dispose();
                }
            }
        }

        [Test]
        public void NativeArrayDeltaPreservesTheBaselineAndLegacyEmptyState()
        {
            using var source = new NativeArray<int>(new[] { 5, 3 }, Allocator.Temp);
            using var target = new NativeArray<int>(new[] { 3, 2 }, Allocator.Temp);
            using var decoded = Delta(source, target, source);
            CollectionAssert.AreEqual(new[] { 3, 2 }, decoded.ToArray());
            CollectionAssert.AreEqual(new[] { 5, 3 }, source.ToArray());
            using var empty = new NativeArray<int>(0, Allocator.Temp);
            using var cleared = Delta(source, empty, source);
            Assert.IsFalse(cleared.IsCreated);
            Assert.AreEqual(5, source[0]);
        }

        [Test]
        public void UnchangedNativeOperationOwnsASeparateValueList()
        {
            using var input = Native(11, 2);
            var baseline = new DiffOpNative<int>(OperationType.Insert, 3, 2, input);
            using var bits = BitPackerPool.Get();
            bits.WriteBit(false);
            bits.ResetPositionAndMode(true);
            var copy = baseline;
            DiffOpNativeSerializer.DeltaRead(bits, baseline, ref copy);
            copy.values[0] = 7;
            copy.Dispose();
            Assert.AreEqual(11, input[0]);
        }
    }
}
