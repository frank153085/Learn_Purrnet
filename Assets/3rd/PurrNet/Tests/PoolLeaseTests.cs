using System;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Packing;
using PurrNet.Pooling;

namespace PurrNet.Tests
{
    public sealed class PoolLeaseTests
    {
        private sealed class Item
        {
            public bool fail;
            public override int GetHashCode() => fail ? throw new InvalidOperationException() : 42;
        }

        [Test]
        public void ResizeExpiresAliasesAndIteratorsBeforeArrayReuse()
        {
            var owner = DisposableArray<int>.Create(new[] { 3, 7 });
            try
            {
                var stale = owner;
                var iterator = owner.GetEnumerator();
                Assert.IsTrue(iterator.MoveNext());
                owner.Resize(17);
                Assert.IsTrue(stale.isDisposed);
                Assert.IsNull(stale.array);
                Assert.Throws<ObjectDisposedException>(() => stale[0] = -1);
                Assert.Throws<ObjectDisposedException>(() => iterator.MoveNext());
                Assert.Throws<ObjectDisposedException>(() => _ = iterator.Current);
                stale.Dispose();
                Assert.AreEqual(3, owner[0]);
                Assert.AreEqual(7, owner[1]);
                for (int i = 2; i < owner.Count; ++i) Assert.AreEqual(0, owner[i]);
                var current = owner;
                owner.Resize(17);
                owner.Resize(0);
                Assert.AreEqual(17, owner.Count);
                Assert.IsFalse(current.isDisposed);
                Assert.AreSame(current.array, owner.array);
            }
            finally { owner.Dispose(); }
        }

        [Test]
        public void OnlyLiveAliasesShareALeaseEvenForEmptyArrays()
        {
            var owner = DisposableArray<int>.Create(0);
            var alias = owner;
            using var separate = DisposableArray<int>.Create(0);
            try
            {
                Assert.IsTrue(owner.SharesLeaseWith(alias));
                Assert.IsFalse(owner.SharesLeaseWith(separate));
                Assert.IsFalse(owner.SharesLeaseWith(default));
                owner.Dispose();
                Assert.IsFalse(alias.SharesLeaseWith(alias));
                owner = DisposableArray<int>.Create(0);
                Assert.IsFalse(owner.SharesLeaseWith(alias));
                Assert.IsFalse(alias.SharesLeaseWith(owner));
            }
            finally { owner.Dispose(); }
        }

        [TestCase(1)]
        [TestCase(2)]
        public void DuplicateStopsIfTheCopierReplacesTheSource(int count)
        {
            var first = new Item();
            var replacement = new Item();
            var source = DisposableArray<Item>.Create(count);
            source[0] = first;
            var original = PurrCopy<Item>.Copy;
            int calls = 0;
            Item observed = null;
            try
            {
                PurrCopy<Item>.Copy = (in Item item) =>
                {
                    calls++;
                    source.Dispose();
                    source = DisposableArray<Item>.Create(count);
                    source[0] = replacement;
                    observed = item;
                    return item;
                };
                Assert.Throws<ObjectDisposedException>(() => source.Duplicate());
                Assert.AreEqual(1, calls);
                Assert.AreSame(first, observed);
                Assert.AreSame(replacement, source[0]);
            }
            finally
            {
                PurrCopy<Item>.Copy = original;
                source.Dispose();
            }
        }

        [Test]
        public void DisposedCopiesCannotReturnStorageOfAnotherOwner()
        {
            var original = DisposableList<Item>.Create();
            var storage = original.list;
            var alias = original;
            original.Dispose();
            int count = ListPool<Item>.GetCount();
            alias.Dispose();
            Assert.AreEqual(count, ListPool<Item>.GetCount());
            using var next = DisposableList<Item>.Create();
            Assert.AreSame(storage, next.list);
            next.Add(new Item());
            alias.Dispose();
            Assert.IsNull(alias.list);
            Assert.Throws<ObjectDisposedException>(() => alias.Clear());
            Assert.AreEqual(1, next.Count);
        }

        [Test]
        public void OrderedIteratorsExpireWithTheirLease()
        {
            var dictionary = DisposableDictionary<int, int>.Create();
            var set = DisposableHashSet<int>.Create();
            dictionary.Add(1, 2);
            set.Add(1);
            var d = dictionary.GetEnumerator();
            var s = set.GetEnumerator();
            Assert.IsTrue(d.MoveNext() && s.MoveNext());
            dictionary.Dispose();
            set.Dispose();
            using var next = DisposableDictionary<int, int>.Create();
            using var nextSet = DisposableHashSet<int>.Create();
            next.Add(1, 3);
            nextSet.Add(3);
            Assert.Throws<ObjectDisposedException>(() => _ = d.Current);
            Assert.Throws<ObjectDisposedException>(() => _ = s.Current);
            Assert.Throws<ObjectDisposedException>(() => d.MoveNext());
            Assert.Throws<ObjectDisposedException>(() => s.MoveNext());
        }

        [Test]
        public void VersionExhaustionRetiresTheLease()
        {
            var lease = DisposableLeasePool.Rent(out int version);
            Assert.IsFalse(DisposableLeasePool.TryReturn(lease, version - 1));
            lease.version = int.MaxValue;
            Assert.IsTrue(DisposableLeasePool.TryReturn(lease, int.MaxValue));
            Assert.IsFalse(DisposableLeasePool.TryReturn(lease, int.MaxValue));
            var next = DisposableLeasePool.Rent(out int nextVersion);
            try { Assert.AreNotSame(lease, next); }
            finally { DisposableLeasePool.Return(next, nextVersion); }
        }

        [Test]
        public void BrokenSourcesReturnBothStorageAndOrderedIndex()
        {
            DisposableHashSet<Item>.Create().Dispose();
            int lists = ListPool<Item>.GetCount();
            int sets = HashSetPool<Item>.GetCount();
            Assert.Throws<InvalidOperationException>(() => DisposableList<Item>.Create(Broken()));
            Assert.AreEqual(lists, ListPool<Item>.GetCount());
            Assert.Throws<InvalidOperationException>(() => DisposableHashSet<Item>.Create(Broken()));
            Assert.AreEqual(lists, ListPool<Item>.GetCount());
            Assert.AreEqual(sets, HashSetPool<Item>.GetCount());

            var key = new Item();
            var input = new Dictionary<Item, int> { { key, 1 } };
            key.fail = true;
            var warmup = DisposableDictionary<Item, int>.Create();
            var storage = warmup.dictionary;
            warmup.Dispose();
            Assert.Throws<InvalidOperationException>(() => DisposableDictionary<Item, int>.Create(input));
            Assert.AreEqual(lists, ListPool<Item>.GetCount());
            using var next = DisposableDictionary<Item, int>.Create();
            Assert.AreSame(storage, next.dictionary);
            Assert.AreEqual(0, next.Count);

            static IEnumerable<Item> Broken()
            {
                yield return new Item();
                throw new InvalidOperationException();
            }
        }

        [Test]
        public void BrokenCopyLeavesTheOriginalAliveAndReturnsTheCopy()
        {
            using var list = DisposableList<Item>.Create();
            list.Add(new Item());
            DisposableList<Item>.Create(9).Dispose();
            var before = ListPool<Item>.GetCount();
            var original = PurrCopy<Item>.Copy;
            try
            {
                PurrCopy<Item>.Copy = (in Item _) => throw new InvalidOperationException();
                Assert.Throws<InvalidOperationException>(() => list.Duplicate());
                Assert.AreEqual(1, list.Count);
                Assert.AreEqual(before, ListPool<Item>.GetCount());
                Assert.Throws<InvalidOperationException>(() => DisposableArray<Item>.Create(list.list.ToArray()));
            }
            finally { PurrCopy<Item>.Copy = original; }
        }

        [Test]
        public void SinglePassSymmetricDifferenceKeepsOrderAndNoDuplicates()
        {
            using var set = DisposableHashSet<int>.Create(new[] { 2, 1, 7 });
            int reads = 0;
            set.SymmetricExceptWith(Once());
            Assert.AreEqual(1, reads);
            CollectionAssert.AreEqual(new[] { 2, 7, 4, 3 }, set);
            IEnumerable<int> Once()
            {
                reads++;
                yield return 1;
                yield return 4;
                yield return 4;
                yield return 3;
            }
        }

        [Test]
        public void ZeroCapacityReturnsCannotSatisfyPositiveListRequests()
        {
            var empty = ListPool<Item>.Instantiate();
            empty.Capacity = 0;
            ListPool<Item>.Destroy(empty);
            var one = ListPool<Item>.Instantiate(1);
            try { Assert.GreaterOrEqual(one.Capacity, 1); }
            finally { ListPool<Item>.Destroy(one); }

            var pool = new ListPool<Item>();
            foreach (int size in new[] { 1, 2, 3, 4, 5, 8, 9, 16, 17, 33, 64, 65 })
            {
                var list = pool.Allocate(size);
                Assert.GreaterOrEqual(list.Capacity, size);
                pool.Delete(list);
                Assert.AreSame(list, pool.Allocate(size));
            }
        }

        [Test]
        public void CollectionPoolReturnsEmptyReusedStorage()
        {
            var list = CollectionPool<List<Item>, Item>.New();
            list.Add(new Item());
            CollectionPool<List<Item>, Item>.Destroy(list);
            var next = CollectionPool<List<Item>, Item>.New();
            try
            {
                Assert.AreSame(list, next);
                Assert.AreEqual(0, next.Count);
            }
            finally { CollectionPool<List<Item>, Item>.Destroy(next); }
        }
    }
}
