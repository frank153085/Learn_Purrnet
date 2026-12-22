using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class RigidbodySampleDiagnosticsTests
    {
        [Test]
        public void LabelsDistinguishRequestedOvershootFromAppliedPrediction()
        {
            var sample = RigidbodySampleDiagnostics.Empty;
            Assert.AreEqual(RigidbodyPositionFrame.World, sample.rawFrame);
            Assert.AreEqual("None", sample.FormatMode());
            sample.WaitForFrame();
            Assert.AreEqual("Waiting for valid position frame", sample.FormatMode());
            sample.UseSingle();
            Assert.AreEqual("Single", sample.FormatMode());
            sample.ClampToOldest();
            Assert.AreEqual("Clamp-Old", sample.FormatMode());

            sample.RecordExtrapolation(true, 0.375f, 0.1f);
            Assert.AreEqual($"Extrap-Clamped ({0.375f:F3}s)", sample.FormatMode());
            Assert.AreEqual(0.1f, sample.predictionOffset);
            sample.RecordInterpolation(false, 0.5f);
            Assert.AreEqual($"Interp-Reparent ({0.5f:F2})", sample.FormatMode());
            Assert.AreEqual(0f, sample.predictionOffset);
        }

        [Test]
        public void RejectRestoresBothDiagnosticPositionsAndTheSelectedFrame()
        {
            var sample = RigidbodySampleDiagnostics.Empty;
            sample.RecordExtrapolation(false, 1f, 1f);
            var position = new double3(1.5, 2, 3);
            sample.Reject(position, null, RigidbodyPositionFrame.Absolute);
            Assert.AreEqual(position, sample.rawPosition);
            Assert.AreEqual(position, sample.prePredictionTarget);
            Assert.AreEqual(RigidbodyPositionFrame.Absolute, sample.rawFrame);
            Assert.AreEqual(0f, sample.predictionOffset);
            Assert.AreEqual("Invalid state rejected", sample.FormatMode());
        }

        [Test]
        public void ASpawnedSoftParentOverridesBothSpacesUntilItLeaves()
        {
            var root = new GameObject("Parent");
            root.SetActive(false);
            var owner = new GameObject("Body").transform;
            owner.SetParent(root.transform);
            var soft = new GameObject("Soft parent");
            soft.SetActive(false);
            try
            {
                var binding = new RigidbodyParentBinding { soft = soft.AddComponent<NetworkIdentity>() };
                var actual = root.AddComponent<NetworkIdentity>();
                Assert.IsNull(binding.activeSoft);
                Assert.AreSame(actual, binding.Resolve(owner, RigidbodyTransformSpace.Local, out bool isSoft));
                Assert.IsFalse(isSoft);
                Assert.IsNull(binding.Resolve(owner, RigidbodyTransformSpace.World, out _));
                binding.soft.SetIsSpawned(true, false);
                Assert.AreSame(binding.soft, binding.activeSoft);
                Assert.AreSame(binding.soft, binding.Resolve(owner, RigidbodyTransformSpace.World, out isSoft));
                Assert.IsTrue(isSoft);
                binding.Invalidate();
                Assert.AreSame(binding.soft, binding.Resolve(owner, RigidbodyTransformSpace.Local, out _));
                binding.soft.SetIsSpawned(false, false);
                Assert.AreSame(actual, binding.Resolve(owner, RigidbodyTransformSpace.Local, out isSoft));
                Assert.IsFalse(isSoft);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(soft);
            }
        }

        [Test]
        public void AnAbsentParentIdentityIsCachedUntilInvalidation()
        {
            var root = new GameObject("Parent");
            root.SetActive(false);
            var child = new GameObject("Body").transform;
            child.SetParent(root.transform);
            try
            {
                var binding = new RigidbodyParentBinding();
                Assert.IsNull(binding.Resolve(child, RigidbodyTransformSpace.Local, out _));
                var identity = root.AddComponent<NetworkIdentity>();
                Assert.IsNull(binding.Resolve(child, RigidbodyTransformSpace.Local, out _));
                binding.Invalidate();
                Assert.AreSame(identity, binding.Resolve(child, RigidbodyTransformSpace.Local, out _));
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }
}
