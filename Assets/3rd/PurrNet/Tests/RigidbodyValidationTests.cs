#if UNITY_PHYSICS_3D
using System.Text.RegularExpressions;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed class RigidbodyValidationTests
    {
        private NetworkRigidbody _body;
        private RigidbodyStateValidator _validator;

        [SetUp]
        public void SetUp()
        {
            var go = new GameObject("Validation");
            go.AddComponent<Rigidbody>().useGravity = false;
            _body = go.AddComponent<NetworkRigidbody>();
            _validator = default;
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_body.gameObject);

        private static RigidbodyStateData Sample() => new()
        {
            positionFrame = RigidbodyPositionFrame.World,
            rotation = Quaternion.identity,
            time = 1
        };

        [Test]
        public void InvalidFramesAreReportedOnceUntilTheSameDirectionRecovers()
        {
            var bad = Sample();
            bad.positionFrame = (RigidbodyPositionFrame)255;
            var valid = Sample();

            LogAssert.Expect(LogType.Error, new Regex(@"^\[NetworkRigidbodyBase\.Validation\] Rejected incoming NetworkRigidbody state"));
            Assert.IsFalse(_validator.ValidateSnapshot(_body, bad, "test", incoming: true));
            Assert.IsTrue(_validator.ValidateSnapshot(_body, valid, "test", incoming: false));
            Assert.IsFalse(_validator.ValidateSnapshot(_body, bad, "test", incoming: true));
            LogAssert.Expect(LogType.Error, new Regex("Rejected outgoing NetworkRigidbody state"));
            Assert.IsFalse(_validator.ValidateSnapshot(_body, bad, "test", incoming: false));

            Assert.IsTrue(_validator.ValidateSnapshot(_body, valid, "test", incoming: true));
            LogAssert.Expect(LogType.Error, new Regex("Rejected incoming NetworkRigidbody state"));
            Assert.IsFalse(_validator.ValidateSnapshot(_body, bad, "test", incoming: true));
        }

        [Test]
        public void ExcessiveSpeedIsRejectedOnlyForIncomingSnapshots()
        {
            var data = Sample();
            data.linearVelocity = Vector3.right * 16384f;
            Assert.IsTrue(_validator.ValidateSnapshot(_body, data, "test", incoming: false));
            LogAssert.Expect(LogType.Error, new Regex("implausible velocities"));
            Assert.IsFalse(_validator.ValidateSnapshot(_body, data, "test", incoming: true));
        }

        [Test]
        public void InvalidAbsoluteCoordinatesAreCheckedOnlyForAnAbsoluteFrame()
        {
            var data = Sample();
            data.absolutePosition = new double3(0, double.NaN, 0);
            Assert.IsTrue(_validator.ValidateSnapshot(_body, data, "test", incoming: false));
            data.positionFrame = RigidbodyPositionFrame.Absolute;
            LogAssert.Expect(LogType.Error, new Regex("Rejected outgoing NetworkRigidbody state"));
            Assert.IsFalse(_validator.ValidateSnapshot(_body, data, "test", incoming: false));
        }

        [Test]
        public void AValidLocalSampleRearmsOutboundErrors()
        {
            var data = Sample();
            data.time = double.PositiveInfinity;
            LogAssert.Expect(LogType.Error, new Regex("Rejected outgoing NetworkRigidbody state"));
            Assert.IsFalse(_validator.ValidateSnapshot(_body, data, "test", incoming: false));
            Assert.IsFalse(_validator.BeginValidLocalSample(default, default, out bool large));
            _validator.RememberLocal(default, default, default, default, large);
            LogAssert.Expect(LogType.Error, new Regex("Rejected outgoing NetworkRigidbody state"));
            Assert.IsFalse(_validator.ValidateSnapshot(_body, data, "test", incoming: false));
        }

        [Test]
        public void LargeVelocitiesWarnOnceUntilALowerSampleAndRespectHalfRange()
        {
            var threshold = Vector3.right * 32752f;
            var large = Vector3.up * 65504f;
            Assert.IsTrue(RigidbodyStateValidator.IsHalfPackable(large));
            Assert.IsFalse(RigidbodyStateValidator.IsHalfPackable(Vector3.up * 65505f));
            Assert.IsFalse(_validator.BeginValidLocalSample(threshold, default, out _));
            Assert.IsTrue(_validator.BeginValidLocalSample(default, large, out bool high));
            _validator.RememberLocal(default, default, default, large, high);
            Assert.IsFalse(_validator.BeginValidLocalSample(large, default, out _));
            Assert.IsFalse(_validator.BeginValidLocalSample(default, default, out high));
            _validator.RememberLocal(default, default, default, default, high);
            Assert.IsTrue(_validator.BeginValidLocalSample(large, default, out _));
        }

        [Test]
        public void AnInvalidCorrectionDoesNotPermanentlyDisableCorrections()
        {
            LogAssert.Expect(LogType.Error, new Regex("Rejected NetworkRigidbody correction"));
            Assert.IsFalse(_body.TryGetCorrectionErrors(Vector3.positiveInfinity, Quaternion.identity,
                default, default, out _, out _));
            Assert.IsFalse(_body.TryGetCorrectionErrors(Vector3.right, new Quaternion(0, 0, 0, float.NaN),
                default, default, out _, out _));
            Assert.IsFalse(_body.TryGetCorrectionErrors(Vector3.right, Quaternion.identity,
                Vector3.negativeInfinity, default, out _, out _));
            Assert.IsFalse(_body.TryGetCorrectionErrors(Vector3.right, Quaternion.identity,
                default, Vector3.positiveInfinity, out _, out _));
            Assert.IsTrue(_body.TryGetCorrectionErrors(Vector3.right, Quaternion.identity,
                default, default, out float positionError, out float rotationError));
            Assert.AreEqual(1, positionError, 0.001);
            Assert.AreEqual(0, rotationError, 0.001);
        }
    }
}
#endif
