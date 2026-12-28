#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
using System;
using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class RollbackHistoryIndexTests
    {
        private const int Layer = 29;
        private const int Mask = 1 << Layer;
        private static readonly Vector3 Origin = new Vector3(512f, 512f, 0f);
        private GameObject _root;
        private RollbackModule _rollback;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Rollback history");
            _rollback = new RollbackModule(new TickManager(20, null, null, true), _root.scene);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_root);

        private T Box<T>(float distance) where T : Component
        {
            var go = new GameObject(typeof(T).Name) { layer = Layer };
            go.transform.SetParent(_root.transform, false);
            go.transform.position = Origin + Vector3.right * distance;
            return go.AddComponent<T>();
        }

        private void CheckHistory<T>(bool destroyMiddle, Action<T, float> register, Action<T> unregister,
            Func<ulong, T, bool> capture, Func<double, T, float?> sampleX) where T : Component
        {
            var first = Box<T>(8f);
            var middle = Box<T>(6f);
            var last = Box<T>(3f);
            register(first, 2f);
            register(middle, 2f);
            register(last, 2f);
            register(first, 2f);
            Assert.IsTrue(capture(0, middle));
            if (destroyMiddle)
                Object.DestroyImmediate(middle.gameObject);
            else
            {
                unregister(middle);
                unregister(middle);
            }

            _rollback.OnPostTick();
            Assert.IsNull(sampleX(0, middle));
            Assert.IsFalse(capture(1, middle));
            Assert.AreEqual(Origin.x + 8f, sampleX(0, first));
            Assert.AreEqual(Origin.x + 3f, sampleX(0, last));

            // A second Host callback on the same tick must preserve the first sample.
            last.transform.position += Vector3.right * 2f;
            _rollback.OnPostTick();
            Assert.AreEqual(Origin.x + 3f, sampleX(0, last));
            Assert.IsTrue(capture(2, last));
            Assert.AreEqual(Origin.x + 4f, sampleX(1, last));
            last.transform.position += Vector3.right * 2f;
            Assert.IsTrue(capture(2, last));
            Assert.AreEqual(Origin.x + 5f, sampleX(1, last));
            Assert.IsNull(sampleX(1000, last));

            unregister(last);
            Assert.IsFalse(capture(2, last));
            register(last, 2f);
            Assert.IsNull(sampleX(2, last));
            Assert.IsTrue(capture(2, last));
            Assert.AreEqual(Origin.x + 7f, sampleX(2, last));
            Assert.AreEqual(Origin.x + 8f, sampleX(0, first));
        }

#if UNITY_PHYSICS_3D
        [TestCase(false)]
        [TestCase(true)]
        public void History3D_MiddleRemovalPreservesNeighboursAndReRegistrationStartsEmpty(bool destroyMiddle)
        {
            CheckHistory<BoxCollider>(destroyMiddle, _rollback.Register, _rollback.Unregister, _rollback.Capture,
                (tick, col) => _rollback.TryGetColliderState(tick, col, out var state) ? state.position.x : (float?)null);
        }

        [Test]
        public void Box3D_CapsHistoricalHitsInRegistrationOrderAndFiltersLayers()
        {
            var far = Box<BoxCollider>(8f);
            var excluded = Box<BoxCollider>(5f);
            var near = Box<BoxCollider>(3f);
            excluded.gameObject.layer = Layer - 1;
            _rollback.Register(far, 2f);
            _rollback.Register(excluded, 2f);
            _rollback.Register(near, 2f);
            Physics.SyncTransforms();
            _rollback.OnPostTick();
            _root.transform.position += Vector3.up * 10f;

            var ray = new Ray(Origin, Vector3.right);
            var hits = new RaycastHit[3];
            Assert.AreEqual(2, _rollback.BoxCast(0, ray, Vector3.one * 0.125f, Quaternion.identity, hits, 12f, Mask));
            Assert.AreSame(far, hits[0].collider);
            Assert.AreSame(near, hits[1].collider);
            Assert.AreEqual(7.375f, hits[0].distance, 0.04f);
            Assert.AreEqual(2.375f, hits[1].distance, 0.04f);
            var one = new RaycastHit[1];
            Assert.AreEqual(1, _rollback.BoxCast(0, ray, Vector3.one * 0.125f, Quaternion.identity, one, 12f, Mask));
            Assert.AreSame(far, one[0].collider);
            var overlaps = new Collider[1];
            Assert.AreEqual(1, _rollback.BoxOverlap(0, Origin + Vector3.right * 5f,
                new Vector3(5f, 1f, 1f), Quaternion.identity, overlaps, Mask));
            Assert.AreSame(far, overlaps[0]);
        }

        [Test]
        public void Raycast3D_ReplacesLiveTrackedHitsInRegistrationOrderAndSelectsNearestHistoricalHit()
        {
            var far = Box<BoxCollider>(8f);
            var middle = Box<BoxCollider>(6f);
            var near = Box<BoxCollider>(3f);
            var live = Box<BoxCollider>(15f);
            _rollback.Register(far, 2f);
            _rollback.Register(middle, 2f);
            _rollback.Register(near, 2f);
            _rollback.Register(far, 2f);
            Object.DestroyImmediate(middle.gameObject);
            Physics.SyncTransforms();
            _rollback.OnPostTick();
            near.transform.position += Vector3.up * 10f;
            Physics.SyncTransforms();

            var ray = new Ray(Origin, Vector3.right);
            var hits = new RaycastHit[8];
            Assert.AreEqual(3, _rollback.Raycast(0, ray, hits, 20f, Mask));
            Assert.AreSame(live, hits[0].collider);
            Assert.AreSame(far, hits[1].collider);
            Assert.AreSame(near, hits[2].collider);
            Assert.IsTrue(_rollback.Raycast(0, ray, out var nearest, 20f, Mask));
            Assert.AreSame(near, nearest.collider);
            Assert.AreEqual(2.5f, nearest.distance, 0.001f);
            Assert.AreEqual(Origin.y, nearest.point.y, 0.001f);
        }
#endif

#if UNITY_PHYSICS_2D
        [TestCase(false)]
        [TestCase(true)]
        public void History2D_MiddleRemovalPreservesNeighboursAndReRegistrationStartsEmpty(bool destroyMiddle)
        {
            CheckHistory<BoxCollider2D>(destroyMiddle, _rollback.Register, _rollback.Unregister, _rollback.Capture,
                (tick, col) => _rollback.TryGetColliderState(tick, col, out var state) ? state.position.x : (float?)null);
        }

        [Test]
        public void Box2D_CapsHistoricalHitsInRegistrationOrderAndFiltersLayers()
        {
            var far = Box<BoxCollider2D>(8f);
            var excluded = Box<BoxCollider2D>(5f);
            var near = Box<BoxCollider2D>(3f);
            excluded.gameObject.layer = Layer - 1;
            _rollback.Register(far, 2f);
            _rollback.Register(excluded, 2f);
            _rollback.Register(near, 2f);
            Physics2D.SyncTransforms();
            _rollback.OnPostTick();
            _root.transform.position += Vector3.up * 10f;
            var filter = new ContactFilter2D();
            filter.SetLayerMask(Mask);

            var ray = new Ray2D(Origin, Vector2.right);
            var hits = new RaycastHit2D[3];
            Assert.AreEqual(2, _rollback.BoxCast(0, ray, Vector2.one * 0.25f, 0f, hits, 12f, filter));
            Assert.AreSame(far, hits[0].collider);
            Assert.AreSame(near, hits[1].collider);
            Assert.AreEqual(7.375f, hits[0].distance, 0.04f);
            Assert.AreEqual(2.375f, hits[1].distance, 0.04f);
            var one = new RaycastHit2D[1];
            Assert.AreEqual(1, _rollback.BoxCast(0, ray, Vector2.one * 0.25f, 0f, one, 12f, filter));
            Assert.AreSame(far, one[0].collider);
            var overlaps = new Collider2D[1];
            Assert.AreEqual(1, _rollback.BoxOverlap(0, Origin + Vector3.right * 5f,
                new Vector2(10f, 2f), 0f, overlaps, filter));
            Assert.AreSame(far, overlaps[0]);
        }

        [Test]
        public void Raycast2D_ReplacesLiveTrackedHitsInRegistrationOrderAndSelectsNearestHistoricalHit()
        {
            var far = Box<BoxCollider2D>(8f);
            var middle = Box<BoxCollider2D>(6f);
            var near = Box<BoxCollider2D>(3f);
            var live = Box<BoxCollider2D>(15f);
            _rollback.Register(far, 2f);
            _rollback.Register(middle, 2f);
            _rollback.Register(near, 2f);
            _rollback.Register(far, 2f);
            Object.DestroyImmediate(middle.gameObject);
            Physics2D.SyncTransforms();
            _rollback.OnPostTick();
            near.transform.position += Vector3.up * 10f;
            Physics2D.SyncTransforms();

            var ray = new Ray2D(Origin, Vector2.right);
            var hits = new RaycastHit2D[8];
            var filter = new ContactFilter2D();
            filter.SetLayerMask(Mask);
            Assert.AreEqual(3, _rollback.Raycast(0, ray, hits, 20f, filter));
            Assert.AreSame(live, hits[0].collider);
            Assert.AreSame(far, hits[1].collider);
            Assert.AreSame(near, hits[2].collider);
            Assert.IsTrue(_rollback.Raycast(0, ray, out var nearest, 20f, filter));
            Assert.AreSame(near, nearest.collider);
            Assert.AreEqual(2.5f, nearest.distance, 0.001f);
            Assert.AreEqual(Origin.y, nearest.point.y, 0.001f);
        }
#endif
    }
}
#endif
