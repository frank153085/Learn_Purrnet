using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using Half = PurrNet.Packing.Half;

namespace PurrNet.Tests
{
    public sealed class RigidbodySyncStateTests
    {
        [Test]
        public void AdoptingSnapshotPreservesFrameAndLeavesSendBaselineAlone()
        {
            var target = RigidbodySyncTarget.Create();
            Assert.AreEqual(RigidbodyPositionFrame.World, target.positionFrame);
            Assert.AreEqual(Quaternion.identity, target.rotation);

            var send = RigidbodySendState.Create();
            send.wasSettled = true;
            send.SetBaseline(new double3(1, 2, 3), Quaternion.identity, Vector3.right, Vector3.zero, null);
            Assert.IsTrue(send.wasSettled);

            var snapshot = new TimestampedSnapshot
            {
                position = new double3(1000000000.125, 4, 7),
                positionFrame = RigidbodyPositionFrame.Absolute,
                rotation = new Quaternion(0, 1, 0, 0),
                linearVelocity = Vector3.up,
                angularVelocity = Vector3.forward
            };
            target.Adopt(in snapshot);

            Assert.AreEqual(snapshot.position, target.position);
            Assert.AreEqual(snapshot.positionFrame, target.positionFrame);
            Assert.AreEqual(snapshot.rotation, target.rotation);
            Assert.AreEqual(snapshot.linearVelocity, target.linearVelocity);
            Assert.AreEqual(snapshot.angularVelocity, target.angularVelocity);
            Assert.AreEqual(new double3(1, 2, 3), send.position);
            Assert.AreEqual(Vector3.right, send.linearVelocity);
        }

        [Test]
        public void SettingsUseWireBitsAndBroadcastAgainAfterDespawn()
        {
            var send = RigidbodySendState.Create();
            var settings = new RigidbodySettingsData();
            Assert.IsTrue(send.TryRecordSettings(in settings));
            Assert.IsFalse(send.TryRecordSettings(in settings));

            // The wire representation distinguishes negative zero from positive zero.
            settings.gravityScale = Half.FromRawValue(0x8000);
            Assert.IsTrue(send.TryRecordSettings(in settings));
            Assert.IsFalse(send.TryRecordSettings(in settings));
            settings.isKinematic = true;
            Assert.IsTrue(send.TryRecordSettings(in settings));

            send.ForgetSettings();
            Assert.IsTrue(send.TryRecordSettings(in settings));
        }

        [Test]
        public void ForceSyncWindowOnlyExtendsUntilOwnershipReset()
        {
            var send = RigidbodySendState.Create();
            Assert.AreEqual(double.NegativeInfinity, send.forceSyncWindowEndTime);
            send.ExtendForceSyncWindow(10);
            send.ExtendForceSyncWindow(5);
            Assert.AreEqual(10, send.forceSyncWindowEndTime);
            send.ExtendForceSyncWindow(11);
            Assert.AreEqual(11, send.forceSyncWindowEndTime);

            send.forceSyncOneShot = true;
            send.wasInForceSyncWindow = true;
            send.ResetForceSyncWindow();
            Assert.IsFalse(send.forceSyncOneShot);
            Assert.IsFalse(send.wasInForceSyncWindow);
            Assert.AreEqual(double.NegativeInfinity, send.forceSyncWindowEndTime);
        }

        [Test]
        public void SettledStallResetsAllTimersWithoutClearingTeleportGuard()
        {
            var correction = RigidbodyCorrectionState.Create();
            Assert.AreEqual("No", correction.lastReason);
            correction.hasPendingTeleport = true;
            correction.lastReason = "Teleport";
            correction.settleServoActive = true;
            correction.rotationStallTimer = 0.125f;
            correction.rotationRecoveryRemaining = 0.5f;

            Assert.IsFalse(correction.TickSettledStall(0.125f, 0.25f));
            Assert.IsTrue(correction.TickSettledStall(0.125f, 0.25f));
            Assert.AreEqual(0f, correction.stallSettledTimer);
            Assert.AreEqual(0f, correction.rotationStallTimer);
            Assert.AreEqual(0f, correction.rotationRecoveryRemaining);
            Assert.IsFalse(correction.settleServoActive);
            Assert.AreEqual("Teleport", correction.lastReason);
            Assert.IsTrue(correction.hasPendingTeleport);
        }

        [Test]
        public void RotationRecoverySpendsFirstStepAndStopsAtToleranceOrTimeout()
        {
            var correction = RigidbodyCorrectionState.Create();
            Assert.IsFalse(correction.TickRotationStall(0.125f, 0.25f));
            Assert.IsTrue(correction.TickRotationStall(0.125f, 0.25f));
            Assert.IsTrue(correction.TickRotationRecovery(0.125f, 45f, 0.5f));
            Assert.AreEqual(1.875f, correction.rotationRecoveryRemaining);
            Assert.IsFalse(correction.TickRotationRecovery(0.125f, 1f, 0.5f));
            Assert.AreEqual(0f, correction.rotationRecoveryRemaining);

            Assert.IsTrue(correction.TickRotationStall(0.125f, 0f));
            Assert.IsFalse(correction.TickRotationRecovery(2f, 45f, 5f));
            Assert.AreEqual(0f, correction.rotationRecoveryRemaining);
        }
    }
}
