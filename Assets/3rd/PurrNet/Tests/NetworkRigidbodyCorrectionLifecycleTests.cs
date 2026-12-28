#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class RigidbodyRotationDecisionTests
    {
        [TestCase(false, false, 1f, 30f, 1f, false, false)]
        [TestCase(false, false, 30f, 30f, 1f, false, true)]
        [TestCase(false, false, 31f, 30f, 1f, true, false)]
        [TestCase(false, false, 31f, -1f, 1f, false, true)]
        [TestCase(false, false, 31f, 30f, -1f, false, false)]
        [TestCase(true, false, 31f, 30f, -1f, false, true)]
        [TestCase(true, true, 31f, 30f, 1f, false, false)]
        [TestCase(false, true, 31f, 30f, 1f, false, false)]
        public void RecoveryTakesPriorityAndSnapsExcludeSpringCorrection(bool kinematic, bool recovering,
            float error, float snapAngle, float tolerance, bool snap, bool correct)
        {
            var context = new RigidbodyCorrectionData
            {
                useKinematicRotation = kinematic,
                rotationError = error,
                hardSnapAngle = snapAngle,
                acceptableRotationError = tolerance
            };
            var decision = context.SelectDefaultRotation(recovering);
            Assert.AreEqual(snap, decision.snap);
            Assert.AreEqual(correct, decision.correct);
        }
    }

#if UNITY_PHYSICS_3D
    [TestFixture(typeof(Rigidbody), typeof(NetworkRigidbody))]
#endif
#if UNITY_PHYSICS_2D
    [TestFixture(typeof(Rigidbody2D), typeof(NetworkRigidbody2D))]
#endif
    public sealed class NetworkRigidbodyCorrectionLifecycleTests
    {
        private delegate bool Check(in RigidbodyCorrectionData context);
        private delegate void ApplyOverride(in RigidbodyCorrectionData context, bool recovering);

        private sealed class RecordingCorrection : IRigidbodyCorrectionInstance
        {
            public readonly List<string> calls = new();
            public bool snap;
            private bool _rotated;

            public bool ShouldTeleport(in RigidbodyCorrectionData data) => false;
            public bool ShouldSnapRotation(in RigidbodyCorrectionData data)
            {
                calls.Add("check snap");
                return snap;
            }

            public bool ShouldCorrectRotation(in RigidbodyCorrectionData data)
            {
                calls.Add(_rotated ? "check after" : "check before");
                return !_rotated;
            }

            public void ApplyRotationCorrection(in RigidbodyCorrectionData data)
            {
                calls.Add("rotate");
                _rotated = true;
            }

            public void ApplyPositionCorrection(in RigidbodyCorrectionData data) => calls.Add("position");
            public void ApplyHardCorrection(in RigidbodyCorrectionData data) => calls.Add("hard");
            public void OnReset(in RigidbodyCorrectionData data) => calls.Add("reset");
            public void OnDespawned() { }
        }

        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly Type _bodyType;
        private readonly Type _syncType;
        private GameObject _root;
        private NetworkRigidbodyBase _receiver;
        private RigidbodyCorrectionData _data;
        private int _teleports;
        private float _positionAtTeleport;
        private RecordingCorrection _override;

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
            _override = null;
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
            _override?.calls.Add("notify");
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

        private static readonly FieldInfo Correction = typeof(NetworkRigidbodyBase).GetField("_correction", Flags);

        private void InstallOverride()
        {
            // Inject the same recorder into both physics adapters without creating a settings asset.
            _override = new RecordingCorrection();
            var state = Correction.GetValue(_receiver);
            typeof(RigidbodyCorrectionState).GetProperty(nameof(RigidbodyCorrectionState.settingsInstance))
                .SetValue(state, _override);
            Correction.SetValue(_receiver, state);
        }

        [TestCase(false, false, "Position (Override)", "check snap,position,check before,rotate,check after")]
        [TestCase(true, false, "Hard (Rotation) + Position", "check snap,reset,position")]
        [TestCase(true, true, "Rotation (Stall Recovery)", "position")]
        public void OverrideRechecksRotationOnlyAfterApplyingIt(bool snap, bool recovering, string reason, string order)
        {
            InstallOverride();
            _override.snap = snap;
            _data.positionError = 1f;
            var apply = (ApplyOverride)Delegate.CreateDelegate(typeof(ApplyOverride), _receiver,
                typeof(NetworkRigidbodyBase).GetMethod("ApplyOverrideCorrection", Flags));
            apply(in _data, recovering);

            CollectionAssert.AreEqual(order.Split(','), _override.calls);
            Assert.AreEqual(reason, ((RigidbodyCorrectionState)Correction.GetValue(_receiver)).lastReason);
            Assert.Zero(_teleports);
        }

        [Test]
        public void SettledStallResetsTheOverrideBeforeNotifyingTeleportListeners()
        {
            InstallOverride();
            var snap = Bind("TryStallSnapRecovery");
            _data.positionError = 0.25f;
            _data.targetPosition = Vector3.right * _data.positionError;
            Assert.IsFalse(snap(in _data));
            Assert.IsEmpty(_override.calls);
            Assert.IsTrue(snap(in _data));
            CollectionAssert.AreEqual(new[] { "hard", "reset", "notify" }, _override.calls);
            Assert.AreEqual(1, _teleports);
        }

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
