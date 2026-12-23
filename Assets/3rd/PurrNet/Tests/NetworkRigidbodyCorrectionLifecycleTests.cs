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
    public sealed class NetworkRigidbodyCorrectionLifecycleTests
    {
        private delegate bool Check(in RigidbodyCorrectionData context);

        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly Type _bodyType;
        private readonly Type _syncType;
        private GameObject _root;
        private NetworkRigidbodyBase _receiver;
        private RigidbodyCorrectionData _data;
        private int _teleports;
        private float _positionAtTeleport;

        public NetworkRigidbodyCorrectionLifecycleTests(Type bodyType, Type syncType)
        {
            _bodyType = bodyType;
            _syncType = syncType;
        }

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Correction receiver");
            _data = new RigidbodyCorrectionData
            {
                body = _root.AddComponent(_bodyType),
                previousRotation = Quaternion.identity,
                targetRotation = Quaternion.identity
            };
            _receiver = (NetworkRigidbodyBase)_root.AddComponent(_syncType);
            _teleports = 0;
#if UNITY_PHYSICS_3D
            if (_receiver is NetworkRigidbody sync3D)
                sync3D.onTeleportCorrection += _ => RecordTeleport(((Rigidbody)_data.body).position.x);
#endif
#if UNITY_PHYSICS_2D
            if (_receiver is NetworkRigidbody2D sync2D)
                sync2D.onTeleportCorrection += _ => RecordTeleport(((Rigidbody2D)_data.body).position.x);
#endif
            Configure("_recovery.stallRecoveryDelay", 2f * Time.fixedDeltaTime);
            Configure("_recovery.hardSnapOnStall", true);
            Configure("_recovery.settledSnapPositionError", 0.125f);
            Configure("_snap.acceptableRotationError", 1f);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_root);

        private void RecordTeleport(float x)
        {
            ++_teleports;
            _positionAtTeleport = x;
        }

        private void Configure(string path, object value)
        {
            int separator = path.IndexOf('.');
            var field = typeof(NetworkRigidbodyBase).GetField(path.Substring(0, separator), Flags);
            var group = field.GetValue(_receiver);
            group.GetType().GetField(path.Substring(separator + 1)).SetValue(group, value);
            field.SetValue(_receiver, group);
        }

        // Exercise the receiver with a fixed sequence of samples, without advancing the physics world.
        private Check Bind(string method) => (Check)Delegate.CreateDelegate(
            typeof(Check), _receiver, typeof(NetworkRigidbodyBase).GetMethod(method, Flags));

        [Test]
        public void Resting_RequiresPositionRotationAndVelocityWithinTolerance()
        {
            var resting = Bind("IsRestingAtSettledTarget");
            _data.positionError = 0.125f * 0.25f;
            _data.rotationError = 0.25f;
            Assert.IsTrue(resting(in _data));
            _data.positionError += 0.001f;
            Assert.IsFalse(resting(in _data));
            _data.positionError = 0f;
            _data.rotationError += 0.001f;
            Assert.IsFalse(resting(in _data));
            Configure("_snap.acceptableRotationError", -1f);
            Assert.IsTrue(resting(in _data));
            _data.useKinematicRotation = true;
            Assert.IsFalse(resting(in _data));
            _data.rotationError = 0f;
            _data.targetLinearVelocity = Vector3.right * 0.021f;
            Assert.IsFalse(resting(in _data));
        }

        [Test]
        public void HardSnap_RequiresConsecutiveSettledStepsAndNotifiesAfterMoving()
        {
            var snap = Bind("TryStallSnapRecovery");
            _data.positionError = 0.125f;
            _data.targetPosition = Vector3.right * _data.positionError;
            Assert.IsFalse(snap(in _data));
            Assert.IsFalse(snap(in _data));

            _data.positionError = 0.25f;
            _data.targetPosition = Vector3.right * _data.positionError;
            Assert.IsFalse(snap(in _data));
            _data.targetLinearVelocity = Vector3.right;
            Assert.IsFalse(snap(in _data));
            _data.targetLinearVelocity = Vector3.zero;
            Assert.IsFalse(snap(in _data));
            _receiver.TeleportLocal(Vector3.zero);
            Assert.IsFalse(snap(in _data));
            Assert.AreEqual(0, _teleports);
            Assert.IsTrue(snap(in _data));
            Assert.AreEqual(1, _teleports);
            Assert.AreEqual(_data.targetPosition.x, _positionAtTeleport, 0.0001f);
        }

        [Test]
        public void RotationRecovery_EntersAboveThresholdAndResetsOnConvergenceAndTeleport()
        {
            var recover = Bind("UpdateRotationStallRecovery");
            _data.rotationError = 20f;
            _data.targetRotation = Quaternion.Euler(0f, 0f, 20f);
            Assert.IsFalse(recover(in _data));
            Assert.IsFalse(recover(in _data));
            _data.rotationError = 30f;
            _data.targetRotation = Quaternion.Euler(0f, 0f, 30f);
            Assert.IsFalse(recover(in _data));
            Assert.IsTrue(recover(in _data));
            _data.rotationError = 2f;
            Assert.IsTrue(recover(in _data));
            _data.rotationError = 1f;
            Assert.IsFalse(recover(in _data));

            _data.rotationError = 30f;
            Assert.IsFalse(recover(in _data));
            Assert.IsTrue(recover(in _data));
            _receiver.TeleportLocal(Vector3.zero, Quaternion.identity);
            Assert.IsFalse(recover(in _data));
            _data.useKinematicRotation = true;
            Assert.IsFalse(recover(in _data));
            _data.useKinematicRotation = false;
            Assert.IsFalse(recover(in _data));
            Assert.IsTrue(recover(in _data));
            Assert.AreEqual(0, _teleports);
        }
    }
}
#endif
