using System;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class HierarchySpawnPrototypeCacheTests
    {
        private static readonly PlayerID A = new(1, false);
        private static readonly PlayerID B = new(2, false);
        private static readonly PlayerID C = new(3, false);
        private static readonly PlayerID Absent = new(4, false);

        private readonly List<GameObjectPrototype> _owned = new();
        private readonly List<NetworkIdentity> _children = new();
        private SpawnPrototypeCache _cache;
        private NetworkIdentity _root;
        private NetworkIdentity _child;

        [SetUp]
        public void SetUp()
        {
            _cache = SpawnPrototypeCache.Create();
            _children.Clear();
            var root = new GameObject("Prototype root");
            root.SetActive(false);
            var child = new GameObject("Prototype child");
            child.transform.SetParent(root.transform);
            _root = root.AddComponent<NetworkIdentity>();
            _child = child.AddComponent<NetworkIdentity>();
            _root.PreparePrefabInfo(7, 0, false, false);
            _child.PreparePrefabInfo(7, 1, false, false);
            _root.SetID(new NetworkID(11));
            _child.SetID(new NetworkID(12));

            _root.TryAddObserver(A);
            _root.TryAddObserver(B);
            _root.TryAddObserver(C);
            _child.TryAddObserver(A);
            _child.TryAddObserver(B);
        }

        [TearDown]
        public void TearDown()
        {
            _cache.Clear();
            foreach (var prototype in _owned)
            {
                if (!prototype.framework.isDisposed)
                    prototype.Dispose();
            }
            _owned.Clear();
            _child.ClearObservers();
            _root.ClearObservers();
            Object.DestroyImmediate(_root.gameObject);
        }

        private GameObjectPrototype Capture(Transform scope, PlayerID observer, bool expectBorrowed)
        {
            _children.Clear();
            bool captured = _cache.TryGetOrCreate(scope, observer, _children, out var prototype, out var borrowed);
            if (captured && !borrowed)
                _owned.Add(prototype);
            Assert.IsTrue(captured);
            Assert.AreEqual(expectBorrowed, borrowed);
            return prototype;
        }

        [Test]
        public void MatchingPlayersBorrowOneCloneIncludingPendingObservers()
        {
            var first = Capture(_root.transform, A, false);
            Assert.IsTrue(_cache.TryGetForGroup(_root.transform, out var entry));
            Assert.AreNotSame(first.framework.list, entry.prototype.framework.list);
            Assert.AreNotSame(_children, entry.children);
            Assert.IsTrue(_child.TryMoveObserverToPending(B));

            var second = Capture(_root.transform, B, true);
            Assert.AreSame(entry.prototype.framework.list, second.framework.list);
            CollectionAssert.AreEqual(new[] { _root, _child }, _children);

            _cache.Clear();
            Assert.IsTrue(second.framework.isDisposed);
            Assert.IsFalse(first.framework.isDisposed);
            Assert.IsFalse(_cache.TryGetForGroup(_root.transform, out _));
            CollectionAssert.AreEqual(new[] { _root, _child }, _children);
        }

        [Test]
        public void DifferentVisibilityRecapturesWithoutOverwritingTheSharedEntry()
        {
            Capture(_root.transform, A, false);
            Assert.IsTrue(_cache.TryGetForGroup(_root.transform, out var entry));

            var partial = Capture(_root.transform, C, false);
            Assert.AreEqual(1, partial.framework.Count);
            CollectionAssert.AreEqual(new[] { _root }, _children);
            _children.Clear();
            Assert.IsFalse(_cache.TryGetOrCreate(_root.transform, Absent, _children, out _, out var borrowed));
            Assert.IsFalse(borrowed);

            var shared = Capture(_root.transform, B, true);
            Assert.AreEqual(2, shared.framework.Count);
            Assert.AreSame(entry.prototype.framework.list, shared.framework.list);
            _cache.Clear();
            Assert.IsFalse(partial.framework.isDisposed);
        }

        [Test]
        public void FailedInitialCaptureDoesNotReserveTheTransform()
        {
            Assert.IsFalse(_cache.TryGetOrCreate(_root.transform, Absent, _children, out _, out var borrowed));
            Assert.IsFalse(borrowed);
            Assert.IsFalse(_cache.TryGetForGroup(_root.transform, out _));

            Capture(_root.transform, A, false);
            Assert.IsTrue(_cache.TryGetForGroup(_root.transform, out var entry));
            Assert.AreEqual(A, entry.observer);
        }

        [Test]
        public void ScopeUsesTheTransformAndGroupingRequiresALiveNetworkId()
        {
            _child.SetID(_root.id.Value);
            Capture(_root.transform, A, false);
            Capture(_child.transform, B, false);
            Assert.IsTrue(_cache.TryGetForGroup(_root.transform, out var root));
            Assert.IsTrue(_cache.TryGetForGroup(_child.transform, out var child));
            Assert.AreNotSame(root.prototype.framework.list, child.prototype.framework.list);

            _child.ResetIdentity();
            Assert.IsFalse(_cache.TryGetForGroup(_child.transform, out _));
            Assert.IsTrue(_cache.TryGetForGroup(_root.transform, out _));
            Assert.IsFalse(child.prototype.framework.isDisposed);
            _cache.Clear();
            Assert.IsTrue(child.prototype.framework.isDisposed);
            Assert.IsTrue(root.prototype.framework.isDisposed);
        }

        [Test]
        public void TakenBatchReleasesOwnedPacketsAndFlushReleasesTheCache()
        {
            var batcher = new SpawnPacketBatcher(default, null, null, () => _cache.Clear(), null);
            var first = Capture(_root.transform, A, false);
            var shared = Capture(_root.transform, B, true);
            batcher.AddSpawn(PlayerID.hostView, new SpawnPacket { prototype = first });
            batcher.AddSpawn(PlayerID.hostView, new SpawnPacket { prototype = shared, borrowedPrototype = true });

            Assert.IsTrue(batcher.TryTakeHostView(out var batch));
            batch.Dispose();
            Assert.IsTrue(first.framework.isDisposed);
            Assert.IsFalse(shared.framework.isDisposed);

            batcher.Flush();
            Assert.IsTrue(shared.framework.isDisposed);
            Assert.IsFalse(_cache.TryGetForGroup(_root.transform, out _));
            batcher.Flush();
        }

        [Test]
        public void NullScopePreservesTheDictionaryKeyException()
        {
            Assert.Throws<ArgumentNullException>(() =>
                _cache.TryGetOrCreate(null, A, _children, out _, out _));
            Assert.Throws<ArgumentNullException>(() => _cache.TryGetForGroup(null, out _));
        }
    }
}
