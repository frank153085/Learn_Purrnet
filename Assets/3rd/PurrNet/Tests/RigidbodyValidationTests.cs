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

        private sealed class CountingOrigin : INetworkRigidbodyPositionTransform
        {
            public int captures;

            public double3 ToAbsolute(NetworkRigidbodyBase self, Vector3 localWorldPos) =>
                new double3(++captures + 0.125, 0, 0);

            public Vector3 ToLocal(NetworkRigidbodyBase self, double3 absolutePosition) => Vector3.zero;
        }

        [Test]
        public void ChangeDetectionValidationAndEncodingUseTheSameAbsoluteSample()
        {
            var origin = new CountingOrigin();
            _body.SetPositionTransform(origin);
            var sample = new NetworkRigidbodyBase.ControllerSample(_body);
            var send = RigidbodySendState.Create();
            Assert.IsTrue(send.HasChanged(in sample.sync, RigidbodySyncThresholds.Default));
            Assert.IsTrue(_validator.ValidateLocal(_body, in sample, "test", out bool zero));
            Assert.IsFalse(zero);
            var wire = sample.sync.Encode(sample.identity, sample.soft, 1, 7);
            Assert.AreEqual(1, origin.captures);
            Assert.AreEqual(RigidbodyPositionFrame.Absolute, wire.positionFrame);
            Assert.AreEqual(1.125, wire.absolutePosition.x);
            Assert.AreEqual(7u, wire.sequence);
        }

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
            var ctx = new RigidbodyCorrectionData
            {
                targetPosition = Vector3.positiveInfinity,
                targetRotation = Quaternion.identity
            };
            Assert.IsFalse(_body.TryGetCorrectionErrors(ref ctx));
            ctx.targetPosition = Vector3.right;
            ctx.targetRotation = new Quaternion(0, 0, 0, float.NaN);
            Assert.IsFalse(_body.TryGetCorrectionErrors(ref ctx));
            ctx.targetRotation = Quaternion.identity;
            ctx.targetLinearVelocity = Vector3.negativeInfinity;
            Assert.IsFalse(_body.TryGetCorrectionErrors(ref ctx));
            ctx.targetLinearVelocity = default;
            ctx.targetAngularVelocity = Vector3.positiveInfinity;
            Assert.IsFalse(_body.TryGetCorrectionErrors(ref ctx));
            ctx.targetAngularVelocity = default;
            Assert.IsTrue(_body.TryGetCorrectionErrors(ref ctx));
            Assert.AreEqual(1, ctx.positionError, 0.001);
            Assert.AreEqual(0, ctx.rotationError, 0.001);
        }
    }
}
#endif
