#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
using System.Collections;
using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class RollbackSamplingTests
    {
        private const int Layer = 29;
        private const int Mask = 1 << Layer;
        private const ulong High = 1UL << 32;
        private static readonly Vector3 Center = new(512f, 512f, 0f);
        private GameObject _box;
        private RollbackModule _rollback;

        [SetUp]
        public void SetUp()
        {
            _box = new GameObject("Moving rollback box") { layer = Layer };
            _rollback = new RollbackModule(new TickManager(20, null, null, true), _box.scene);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_box);

        [Test]
        public void TrimmedChunkDefersToNearestRetainedPose()
        {
            _box.transform.position = Center + Vector3.up * 8f;
#if UNITY_PHYSICS_3D
            var box = _box.AddComponent<BoxCollider>();
#else
            var box = _box.AddComponent<BoxCollider2D>();
#endif
            // With capacity one, sample 11 trims the first ten states.
            _rollback.Register(box, .05f);
            for (ulong tick = 0; tick < 10; ++tick)
                Assert.IsTrue(_rollback.Capture(tick, box));
            _box.transform.position = Center;
            Assert.IsTrue(_rollback.Capture(10, box));
            Assert.IsFalse(_rollback.TryGetColliderState(1, box, out _));
            Assert.IsTrue(_rollback.TryGetColliderState(2, box, out var nearest));
            Assert.AreEqual(Center.y, nearest.position.y);
#if UNITY_PHYSICS_3D
            var ray = new Ray(Center - Vector3.right * 5f, Vector3.right);
            Assert.IsTrue(_rollback.Raycast(2, ray, out var hit, 10f, Mask));
#else
            var ray = new Ray2D(Center - Vector3.right * 5f, Vector2.right);
            var filter = new ContactFilter2D();
            filter.SetLayerMask(Mask);
            Assert.IsTrue(_rollback.Raycast(2, ray, out var hit, 10f, filter));
#endif
            Assert.AreSame(box, hit.collider);
        }

#if UNITY_PHYSICS_3D
        [TestCase(QueryTriggerInteraction.Collide)]
        [TestCase(QueryTriggerInteraction.Ignore)]
        [TestCase(QueryTriggerInteraction.UseGlobal)]
        public void Historical3DQueriesFilterTriggersAndSelectTheClosestWorldHit(QueryTriggerInteraction triggers)
        {
            var tracked = _box.AddComponent<BoxCollider>();
            tracked.isTrigger = true;
            _rollback.Register(tracked, 2f);
            _box.transform.position = Center;
            Physics.SyncTransforms();
            Assert.IsTrue(_rollback.Capture(10, tracked));
            _box.transform.position = Center + Vector3.up * 20;

            var other = new GameObject("Live solid") { layer = Layer };
            try
            {
                var live = other.AddComponent<BoxCollider>();
                other.transform.position = Center + Vector3.right * 2;
                Physics.SyncTransforms();
                bool include = triggers == QueryTriggerInteraction.Collide ||
                               triggers == QueryTriggerInteraction.UseGlobal && Physics.queriesHitTriggers;
                var closest = include ? tracked : live;
                var ray = new Ray(Center - Vector3.right * 4, Vector3.right);
                var half = Vector3.one * .2f;
                var offset = Vector3.up * .2f;
                Assert.IsTrue(_rollback.Raycast(10, ray, out var hit, 10, Mask, triggers));
                Assert.AreSame(closest, hit.collider);
                Assert.IsTrue(_rollback.SphereCast(10, ray, .2f, out hit, 10, Mask, triggers));
                Assert.AreSame(closest, hit.collider);
                Assert.IsTrue(_rollback.BoxCast(10, ray, half, Quaternion.identity, out hit, 10, Mask, triggers));
                Assert.AreSame(closest, hit.collider);
                Assert.IsTrue(_rollback.CapsuleCast(10, ray.origin - offset, ray.origin + offset, ray.direction,
                    .2f, out hit, 10, Mask, triggers));
                Assert.AreSame(closest, hit.collider);
                Assert.AreEqual(1, _rollback.Raycast(10, ray, new RaycastHit[1], 10, Mask, triggers));
                Assert.IsFalse(_rollback.Raycast(10, ray, out hit, 10, 0, triggers));
                Assert.IsNull(hit.collider);
                Assert.AreEqual(include, _rollback.CheckSphere(10, Center, .2f, Mask, triggers));
                Assert.AreEqual(include, _rollback.CheckBox(10, Center, half, Quaternion.identity, Mask, triggers));
                Assert.AreEqual(include, _rollback.CheckCapsule(10, Center - offset, Center + offset, .2f, Mask, triggers));
            }
            finally
            {
                Object.DestroyImmediate(other);
            }
        }

        [Test]
        public void Historical3DRayUsesRecordedSizeAndWorldDistances()
        {
            var box = _box.AddComponent<BoxCollider>();
            _rollback.Register(box, 2f);
            _box.transform.position = Center;
            _box.transform.localScale = Vector3.one * 8f;
            Physics.SyncTransforms();
            Assert.IsTrue(_rollback.Capture(10, box));
            _box.transform.localScale = Vector3.one;
            Physics.SyncTransforms();
            Assert.IsTrue(_rollback.Capture(11, box));

            var origin = Center + new Vector3(-6f, 2f, 0f);
            var ray = new Ray(origin, Vector3.right);
            Assert.IsFalse(_rollback.Raycast(10, ray, out _, 1.5f, Mask));
            Assert.IsTrue(_rollback.Raycast(10, ray, out var hit, 2.5f, Mask));
            Assert.AreSame(box, hit.collider);
            Assert.AreEqual(2f, hit.distance, .001f);
            Assert.AreEqual(Center.x - 4f, hit.point.x, .001f);
            Assert.AreEqual(-1f, hit.normal.x, .001f);
            Assert.IsFalse(_rollback.Raycast(11, ray, out _, 10f, Mask));
            Assert.AreEqual(Vector3.one, _box.transform.localScale);
        }

        [TestCase(7, 8)]
        [TestCase(7, 11)]
        public void Historical3DPivotCrossesChunksAndLeavesLiveBodyUntouched(int first, int last)
        {
            var box = _box.AddComponent<BoxCollider>();
            _rollback.Register(box, 2f);
            void Capture(ulong tick, float y)
            {
                _box.transform.position = Center + Vector3.up * y;
                Physics.SyncTransforms();
                Assert.IsTrue(_rollback.Capture(tick, box));
            }

            // Deliberately reuse low tick bits and deliver the newest pose first.
            Capture((ulong)first, 25f);
            Capture((ulong)last, 30f);
            Capture(High + (ulong)last, 8f);
            Capture(High + (ulong)first, -8f);
            var live = _box.transform.position;
            double sample = High + (first + last) * .5;
            Assert.IsTrue(_rollback.TryGetColliderState(sample, box, out var state));
            Assert.AreEqual(Center, state.position);
            Assert.IsTrue(_rollback.TryGetColliderState(first, box, out var earlier));
            Assert.AreEqual(Center.y + 25f, earlier.position.y);
            var ray = new Ray(Center - Vector3.right * 5f, Vector3.right);
            Assert.IsTrue(_rollback.Raycast(sample, ray, out var hit, 10f, Mask));
            Assert.AreSame(box, hit.collider);
            Assert.AreEqual(4.5f, hit.distance, .001f);
            Assert.AreEqual(Center.y, hit.point.y, .001f);
            var hits = new Collider[4];
            Assert.AreEqual(1, _rollback.SphereOverlap(sample, Center, .1f, hits, Mask));
            Assert.AreSame(box, hits[0]);
            Assert.AreEqual(live, _box.transform.position);
            Assert.IsTrue(_rollback.TryGetColliderState(High + (ulong)last + 8, box, out _));
            Assert.IsFalse(_rollback.TryGetColliderState(High + (ulong)last + 9, box, out _));
        }
#endif

#if UNITY_PHYSICS_2D
        [Test]
        public void Historical2DRayUsesRecordedSizeAndWorldDistances()
        {
            var box = _box.AddComponent<BoxCollider2D>();
            _rollback.Register(box, 2f);
            _box.transform.position = Center;
            _box.transform.localScale = Vector3.one * 8f;
            Physics2D.SyncTransforms();
            Assert.IsTrue(_rollback.Capture(10, box));
            _box.transform.localScale = Vector3.one;
            Physics2D.SyncTransforms();
            Assert.IsTrue(_rollback.Capture(11, box));

            var origin = Center + new Vector3(-6f, 2f, 0f);
            var ray = new Ray2D(origin, Vector2.right);
            var filter = new ContactFilter2D();
            filter.SetLayerMask(Mask);
            Assert.IsFalse(_rollback.Raycast(10, ray, out _, 1.5f, filter));
            Assert.IsTrue(_rollback.Raycast(10, ray, out var hit, 2.5f, filter));
            Assert.AreSame(box, hit.collider);
            Assert.AreEqual(2f, hit.distance, .001f);
            Assert.AreEqual(Center.x - 4f, hit.point.x, .001f);
            Assert.AreEqual(-1f, hit.normal.x, .001f);
            Assert.IsFalse(_rollback.Raycast(11, ray, out _, 10f, filter));
            Assert.AreEqual(Vector3.one, _box.transform.localScale);
        }

        [TestCase(7, 8)]
        [TestCase(7, 11)]
        public void Historical2DPivotCrossesChunksAndLeavesLiveBodyUntouched(int first, int last)
        {
            var box = _box.AddComponent<BoxCollider2D>();
            _rollback.Register(box, 2f);
            void Capture(ulong tick, float y)
            {
                _box.transform.position = Center + Vector3.up * y;
                Physics2D.SyncTransforms();
                Assert.IsTrue(_rollback.Capture(tick, box));
            }

            Capture((ulong)first, 25f);
            Capture((ulong)last, 30f);
            Capture(High + (ulong)last, 8f);
            Capture(High + (ulong)first, -8f);
            var live = _box.transform.position;
            double sample = High + (first + last) * .5;
            Assert.IsTrue(_rollback.TryGetColliderState(sample, box, out var state));
            Assert.AreEqual((Vector2)Center, state.position);
            Assert.IsTrue(_rollback.TryGetColliderState(first, box, out var earlier));
            Assert.AreEqual(Center.y + 25f, earlier.position.y);
            var filter = new ContactFilter2D();
            filter.SetLayerMask(Mask);
            var ray = new Ray2D(Center - Vector3.right * 5f, Vector2.right);
            Assert.IsTrue(_rollback.Raycast(sample, ray, out var hit, 10f, filter));
            Assert.AreSame(box, hit.collider);
            Assert.AreEqual(4.5f, hit.distance, .001f);
            Assert.AreEqual(Center.y, hit.point.y, .001f);
            var hits = new Collider2D[4];
            Assert.AreEqual(1, _rollback.CircleOverlap(sample, Center, .1f, hits, filter));
            Assert.AreSame(box, hits[0]);
            Assert.AreEqual(live, _box.transform.position);
            Assert.IsTrue(_rollback.TryGetColliderState(High + (ulong)last + 8, box, out _));
            Assert.IsFalse(_rollback.TryGetColliderState(High + (ulong)last + 9, box, out _));
        }
#endif
    }

    public sealed partial class NetworkManagerHostSmokeTests
    {
        [UnityTest]
        public IEnumerator RollbackSharedHistorySurvivesEitherRoleAndClearsOnFinalDetach()
        {
            manager.StartHost();
            yield return WaitForHost("rollback roles");
            Assert.IsTrue(manager.TryGetSceneID(_host.scene, out var scene));
            Assert.IsTrue(manager.GetModule<ColliderRollbackFactory>(true).TryGetModule(scene, out var server));
            Assert.IsTrue(manager.GetModule<ColliderRollbackFactory>(false).TryGetModule(scene, out var client));
            Assert.AreSame(server, client);
            var go = new GameObject("Shared history");
            try
            {
#if UNITY_PHYSICS_3D
                var box3D = go.AddComponent<BoxCollider>();
#endif
#if UNITY_PHYSICS_2D
                var child = new GameObject("Shared history 2D");
                child.transform.SetParent(go.transform, false);
                var box2D = child.AddComponent<BoxCollider2D>();
#endif
                var component = go.AddComponent<ColliderRollback>();
                foreach (bool firstRole in new[] { false, true })
                {
                    component.Subscribe(manager, true);
                    component.Subscribe(manager, false);
#if UNITY_PHYSICS_3D
                    Assert.IsFalse(server.TryGetColliderState(99, box3D, out _));
                    Assert.IsTrue(server.Capture(99, box3D));
#endif
#if UNITY_PHYSICS_2D
                    Assert.IsFalse(server.TryGetColliderState(99, box2D, out _));
                    Assert.IsTrue(server.Capture(99, box2D));
#endif
                    component.Unsubscribe(manager, firstRole);
                    component.Unsubscribe(manager, firstRole);
#if UNITY_PHYSICS_3D
                    Assert.IsTrue(server.TryGetColliderState(99, box3D, out _));
#endif
#if UNITY_PHYSICS_2D
                    Assert.IsTrue(server.TryGetColliderState(99, box2D, out _));
#endif
                    component.Unsubscribe(manager, !firstRole);
#if UNITY_PHYSICS_3D
                    Assert.IsFalse(server.Capture(99, box3D));
#endif
#if UNITY_PHYSICS_2D
                    Assert.IsFalse(server.Capture(99, box2D));
#endif
                }
            }
            finally { Object.DestroyImmediate(go); }
        }
    }
}
#endif
