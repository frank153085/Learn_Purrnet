using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Pooling;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class HierarchyPoolPieceTests
    {
        private readonly List<GameObject> _objects = new();
        private HierarchyPool _pool;
        private Transform _parent;

        [SetUp]
        public void SetUp()
        {
            _parent = new GameObject("Pool parent").transform;
            _pool = new HierarchyPool(_parent);
        }

        [TearDown]
        public void TearDown()
        {
            _pool.Dispose();
            foreach (var obj in _objects)
                if (obj)
                    Object.Destroy(obj);
            _objects.Clear();
        }

        private NetworkIdentity Piece(PrefabID id, int index = 0, bool pooled = true, Transform parent = null)
        {
            var go = new GameObject("Piece");
            _objects.Add(go);
            go.transform.SetParent(parent, false);
            var identity = go.AddComponent<NetworkIdentity>();
            identity.PreparePrefabInfo(id, index, pooled, !id.isValid);
            return identity;
        }

        private static GameObject Build(PoolPair pools, PrefabID id, int index = 0)
        {
            var local = new LocalTransform(Vector3.zero, Quaternion.identity, Vector3.one);
            using var prototype = new GameObjectPrototype
            {
                framework = DisposableList<GameObjectFrameworkPiece>.Create(1)
            };
            prototype.framework.Add(new GameObjectFrameworkPiece(local, new PrefabPieceID(id, index),
                new NetworkID(1), 0, false, null));
            Assert.IsTrue(HierarchyPool.TryBuildPrototype(pools, prototype, null, out var result, out _));
            return result;
        }

        [Test]
        public void ReentrantReturnPublishesPiecesInCompletionOrder()
        {
            var outer = Piece(11);
            var inner = Piece(11);
            var probe = outer.gameObject.AddComponent<PoolReturnProbe>();
            int visibleDuringDisable = -1;
            probe.disabled = () =>
            {
                visibleDuringDisable = _pool.GetPooledCount(11);
                _pool.PutBackInPool(inner.gameObject);
            };

            _pool.PutBackInPool(outer.gameObject);
            probe.disabled = null;

            Assert.AreEqual(0, visibleDuringDisable);
            Assert.AreEqual(2, _pool.GetPooledCount(11));
            var pair = new PoolPair(null, _pool);
            Assert.AreSame(inner.gameObject, Build(pair, 11));
            Assert.AreSame(outer.gameObject, Build(pair, 11));
        }

        [Test]
        public void DuplicateReturnsAndDestroyedEntriesPreserveFifo()
        {
            var stale = Piece(17);
            var first = Piece(17);
            var second = Piece(17);
            var pair = new PoolPair(null, _pool);
            _pool.PutBackInPool(stale.gameObject);
            _pool.PutBackInPool(first.gameObject);
            _pool.PutBackInPool(first.gameObject);
            _pool.PutBackInPool(second.gameObject);
            Object.DestroyImmediate(stale.gameObject);

            Assert.AreEqual(3, _pool.GetPooledCount(17));
            Assert.AreSame(first.gameObject, Build(pair, 17));
            Assert.AreEqual(1, _pool.GetPooledCount(17));
            HierarchyPool.PutBackInPool(pair, first.gameObject);
            Assert.AreSame(second.gameObject, Build(pair, 17));
            Assert.AreSame(first.gameObject, Build(pair, 17));
            Assert.AreEqual(0, _pool.GetPooledCount(17));
        }

        [Test]
        public void ActiveScenePieceWinsBeforeIdleAndIsNotReconciledTwice()
        {
            var waiting = Piece(-2);
            var active = Piece(-2);
            var sibling = active.gameObject.AddComponent<NetworkIdentity>();
            sibling.PreparePrefabInfo(-2, 1, true, true);
            _pool.PutBackInPool(waiting.gameObject);
            _pool.RegisterActiveScenePiece(sibling);
            _pool.RegisterActiveScenePiece(active);

            var pair = new PoolPair(_pool, null);
            Assert.AreSame(active.gameObject, Build(pair, -2));
            _pool.ReconcileActiveScenePieces();
            _pool.ReconcileActiveScenePieces();
            Assert.AreEqual(1, _pool.GetPooledCount(-2));
            Assert.AreSame(waiting.gameObject, Build(pair, -2));
            Assert.AreEqual(0, _pool.GetPooledCount(-2));
        }

        [Test]
        public void ReconciliationReturnsChildrenFirstAndDetachesClaimedChild()
        {
            var root = Piece(-3);
            var claimed = Piece(-3, 1, parent: root.transform);
            var unclaimed = Piece(-3, 2, parent: root.transform);
            _pool.RegisterActiveScenePiece(root);
            _pool.RegisterActiveScenePiece(claimed);
            _pool.RegisterActiveScenePiece(unclaimed);
            var pair = new PoolPair(_pool, null);
            Assert.AreSame(claimed.gameObject, Build(pair, -3, 1));
            _pool.ReconcileActiveScenePieces();

            Assert.IsNull(claimed.transform.parent);
            Assert.AreSame(_parent, root.transform.parent);
            Assert.AreSame(_parent, unclaimed.transform.parent);
            Assert.AreEqual(2, _pool.GetPooledCount(-3));
            Assert.AreSame(unclaimed.gameObject, Build(pair, -3, 2));
            Assert.AreSame(root.gameObject, Build(pair, -3));
        }

        [Test]
        public void NonPooledPieceSurvivesOnlyIfClaimedBeforeBuildCompletes()
        {
            var claimed = Piece(21, pooled: false);
            var discarded = Piece(22, pooled: false);
            _pool.PutBackInPool(claimed.gameObject);
            _pool.PutBackInPool(discarded.gameObject);
            Assert.IsTrue(claimed.gameObject.activeSelf);

            Assert.AreSame(claimed.gameObject, Build(new PoolPair(null, _pool), 21));
            Assert.IsTrue(claimed);
            Assert.IsFalse(discarded);
        }

        [Test]
        public void SceneScopedPrefabDoesNotConsumeGlobalCopyWithSameIndex()
        {
            var scope = new PrefabID(12, new SceneID(1));
            var local = Piece(scope);
            var global = Piece(12);
            var scoped = new HierarchyPool(new GameObject("Scoped parent").transform);
            try
            {
                var pair = new PoolPair(null, _pool, scoped);
                HierarchyPool.PutBackInPool(pair, local.gameObject);
                HierarchyPool.PutBackInPool(pair, global.gameObject);
                Assert.AreEqual(1, scoped.GetPooledCount(scope));
                Assert.AreEqual(1, _pool.GetPooledCount(12));
                Assert.AreSame(local.gameObject, Build(pair, scope));
                Assert.AreSame(global.gameObject, Build(pair, 12));
            }
            finally
            {
                scoped.Dispose();
            }
        }
    }
}
