using NUnit.Framework;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformObserverPoseTests
    {
        private GameObject _root;
        private GameObject _child;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Parent");
            _child = new GameObject("Observer");
            _child.transform.SetParent(_root.transform, false);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_child);
            Object.DestroyImmediate(_root);
        }

        [Test]
        public void APlainTransformHasNoDynamicBody()
        {
            var pose = new NetworkTransform.ObserverPose();
            pose.Bind(_child.AddComponent<NetworkTransform>());
            Assert.IsFalse(pose.IsDynamicBody());
        }

#if UNITY_PHYSICS_3D
        [Test]
        public void MovingParentPreservesTheLocalAnchorUntilReparenting()
        {
            var body = _child.AddComponent<Rigidbody>();
            var nt = _child.AddComponent<NetworkTransform>();
            var pose = new NetworkTransform.ObserverPose();
            pose.Bind(nt);
            pose.CapturePosition(nt, Vector3.right);
            pose.CaptureRotation(nt, Quaternion.identity);
            Assert.IsTrue(pose.IsDynamicBody());
            _root.transform.SetPositionAndRotation(Vector3.up, Quaternion.Euler(0, 90, 0));
            pose.Stabilize(nt);
            Assert.Less(Vector3.Distance(body.position, _root.transform.TransformPoint(Vector3.right)), 0.001f);
            Assert.Less(Quaternion.Angle(body.rotation, _root.transform.rotation), 0.1f);

            _child.transform.SetParent(null);
            pose.Stabilize(nt);
            Assert.Less(Vector3.Distance(body.position, nt.position), 0.001f);
            Assert.Less(Quaternion.Angle(body.rotation, nt.rotation), 0.1f);
            body.isKinematic = true;
            Assert.IsFalse(pose.IsDynamicBody());
        }

        [Test]
        public void ARemovedBodyIsNoLongerAStabilizationTarget()
        {
            var body = _child.AddComponent<Rigidbody>();
            var nt = _child.AddComponent<NetworkTransform>();
            var pose = new NetworkTransform.ObserverPose();
            pose.Bind(nt);
            Object.DestroyImmediate(body);
            Assert.IsFalse(pose.IsDynamicBody());
            pose.Stabilize(nt);
        }
#endif

#if UNITY_PHYSICS_2D
        [Test]
        public void APlanarObserverUsesOnlyXYAndRotationAroundZ()
        {
            var body = _child.AddComponent<Rigidbody2D>();
            var nt = _child.AddComponent<NetworkTransform>();
            var pose = new NetworkTransform.ObserverPose();
            pose.Bind(nt);
            pose.CapturePosition(nt, new Vector3(10, -3, 7));
            pose.CaptureRotation(nt, Quaternion.Euler(0, 0, 45));
            pose.Stabilize(nt);
            Assert.AreEqual(new Vector2(10, -3), body.position);
            Assert.AreEqual(45f, body.rotation, 0.01f);
            Assert.IsTrue(pose.IsDynamicBody());
            body.bodyType = RigidbodyType2D.Kinematic;
            Assert.IsFalse(pose.IsDynamicBody());
        }
#endif
    }
}
