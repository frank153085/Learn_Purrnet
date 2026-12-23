#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
using System;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
#if UNITY_PHYSICS_3D
    [TestFixture(typeof(Rigidbody), typeof(NetworkRigidbody))]
#endif
#if UNITY_PHYSICS_2D
    [TestFixture(typeof(Rigidbody2D), typeof(NetworkRigidbody2D))]
#endif
    public sealed class RigidbodyPlaybackTests
    {
        private readonly Type _bodyType;
        private readonly Type _syncType;
        private NetworkRigidbodyBase _receiver;
        private Action<RigidbodyStateData, bool> _receive;
        private Func<RigidbodyStateData> _capture;
        private double _originalSkew;
        private GameObject _parent;

        public RigidbodyPlaybackTests(Type bodyType, Type syncType)
        {
            _bodyType = bodyType;
            _syncType = syncType;
        }

        [SetUp]
        public void SetUp()
        {
            _originalSkew = NetworkRigidbodyBase.clockSkewForTests;
            var go = new GameObject("Snapshot playback");
            go.AddComponent(_bodyType);
            _receiver = (NetworkRigidbodyBase)go.AddComponent(_syncType);
            // Exercise the same receive and sample paths on both versions without an RPC transport.
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(NetworkRigidbodyBase);
            _receive = (Action<RigidbodyStateData, bool>)Delegate.CreateDelegate(
                typeof(Action<RigidbodyStateData, bool>), _receiver, type.GetMethod("PushSnapshot", flags));
            _capture = (Func<RigidbodyStateData>)Delegate.CreateDelegate(
                typeof(Func<RigidbodyStateData>), _receiver, type.GetMethod("CaptureTargetState", flags));
        }

        [TearDown]
        public void TearDown()
        {
            NetworkRigidbodyBase.clockSkewForTests = _originalSkew;
            if (_receiver)
                Object.DestroyImmediate(_receiver.gameObject);
            if (_parent)
                Object.DestroyImmediate(_parent);
        }

        private static void At(double time) =>
            NetworkRigidbodyBase.clockSkewForTests = 1000.0 + time - Time.unscaledTimeAsDouble;

        private void Receive(double time, uint seq, float x, float speed = 0, float angle = 0,
            NetworkIdentity parent = null, uint epoch = 1, bool stamped = true)
        {
            At(time);
            _receive(new RigidbodyStateData
            {
                time = stamped ? 10.0 + time : 0.0,
                sequence = seq,
                authorityEpoch = epoch,
                position = Vector3.right * x,
                rotation = Quaternion.AngleAxis(angle, Vector3.forward),
                linearVelocity = Vector3.right * speed,
                positionFrame = parent ? RigidbodyPositionFrame.ParentLocal : RigidbodyPositionFrame.World,
                parent = parent
            }, false);
        }

        private RigidbodyStateData Sample(double time)
        {
            // The default interpolation delay is 50 ms without a network clock.
            At(time + 0.05);
            _receiver.OnTick(0.02f);
            return _capture();
        }

        private static void AssertPosition(float expected, in RigidbodyStateData state) =>
            Assert.AreEqual(expected, ((Vector3)state.position).x, 0.002f);

        [Test]
        public void SamplesHermiteTangentsAndDerivesAngularVelocityFromRotation()
        {
            Receive(0, 1, 2, speed: 4);
            Receive(.25, 2, 6, angle: 45);
            AssertPosition(2, Sample(-.01));
            var sample = Sample(.125);
            AssertPosition(4.125f, sample);
            Assert.AreEqual(2f, ((Vector3)sample.linearVelocity).x, .01f);
            Assert.AreEqual(Mathf.PI, ((Vector3)sample.angularVelocity).z, .03f);
            Assert.Less(Quaternion.Angle(Quaternion.AngleAxis(22.5f, Vector3.forward), sample.rotation), .1f);
        }

        [Test]
        public void ExtrapolationStopsAtItsLimitAndKeepsTheLastPose()
        {
            Receive(0, 1, 0);
            Receive(.25, 2, 2, speed: 2, angle: 45);
            var moving = Sample(.375);
            AssertPosition(2.25f, moving);
            Assert.AreEqual(2f, ((Vector3)moving.linearVelocity).x);
            var stopped = Sample(1);
            AssertPosition(2.5f, stopped);
            Assert.AreEqual(Vector3.zero, (Vector3)stopped.linearVelocity);
            Assert.Less(Quaternion.Angle(Quaternion.AngleAxis(90, Vector3.forward), stopped.rotation), .15f);
        }

        [Test]
        public void ChangingEpochDropsOldHistoryAndRejectsStaleUpdates()
        {
            Receive(0, 1, 1);
            Receive(.1, 2, 4);
            Receive(.2, 1, 10, epoch: 2);
            Receive(.3, 99, -1, epoch: 1);
            AssertPosition(10, Sample(.05));
            AssertPosition(10, Sample(.5));
        }

        [Test]
        public void SwitchingTimeSourceAndLongGapsStartNewTimelines()
        {
            Receive(0, 1, 2);
            Receive(.1, 2, 9, stamped: false);
            AssertPosition(9, Sample(.025));
            Receive(1, 3, 20, stamped: false);
            AssertPosition(20, Sample(.7));
        }

        [Test]
        public void ParentChangeUsesWorldSpaceThenDropsOnlyTheDestroyedFrame()
        {
            _parent = new GameObject("Remote frame");
            _parent.transform.position = Vector3.right * 10;
            var frame = _parent.AddComponent<NetworkIdentity>();
            Receive(0, 1, 2, parent: frame);
            Receive(.2, 2, 20);
            var mixed = Sample(.1);
            AssertPosition(16, mixed);
            Assert.AreEqual(RigidbodyPositionFrame.World, mixed.positionFrame);
            Object.DestroyImmediate(_parent);
            AssertPosition(20, Sample(.1));
        }
    }
}
#endif
