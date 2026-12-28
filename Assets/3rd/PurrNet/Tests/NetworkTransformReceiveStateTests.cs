using NUnit.Framework;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformReceiveStateTests
    {
        [Test]
        public void RecoveredStreamResumesTheDisplayedPoseOnlyWhenItsTimelineWasDiscarded()
        {
            var receiver = new NetworkTransformReceiveState();
            Assert.AreEqual(NTPlaybackMode.Buffered, receiver.ChoosePlayback(false, true, false));
            Assert.AreEqual(NTPlaybackMode.Snap, receiver.ChoosePlayback(true, true, false));
            receiver.Commit(default, 1);
            Assert.AreEqual(NTPlaybackMode.Predict, receiver.ChoosePlayback(true, false, true));
            Assert.AreEqual(NTPlaybackMode.Blend, receiver.ChoosePlayback(true, true, true));
            receiver.ResetStream();
            Assert.AreEqual(NTPlaybackMode.Resume, receiver.ChoosePlayback(true, true, false));
        }

        [Test]
        public void OnlyAnAbsoluteSampleCanRecoverFromALargeBackwardJump()
        {
            var receiver = new NetworkTransformReceiveState();
            Assert.IsTrue(receiver.AcceptGeneration(20, false));
            receiver.Commit(default, 42);
            Assert.IsFalse(receiver.AcceptGeneration(12, true));
            Assert.IsFalse(receiver.AcceptGeneration(11, false));
            Assert.IsFalse(receiver.ShouldApply(41));
            Assert.IsTrue(receiver.AcceptGeneration(11, true));
            Assert.IsTrue(receiver.ShouldApply(1));
        }

        [Test]
        public void AuthoritativeGenerationPreventsRollbackEvenAfterForwardWrap()
        {
            var receiver = new NetworkTransformReceiveState();
            Assert.IsTrue(receiver.AdoptGeneration(255));
            receiver.Commit(default, 91);
            Assert.IsTrue(receiver.AcceptGeneration(0, false));
            Assert.IsTrue(receiver.ShouldApply(0));
            Assert.IsFalse(receiver.AcceptGeneration(240, true));
        }

        [Test]
        public void AuthoritativeReplayKeepsTheNewerPoseAndItsOrder()
        {
            var receiver = new NetworkTransformReceiveState();
            Assert.IsTrue(receiver.AcceptGeneration(7, true));
            receiver.Commit(default, 12);
            Assert.IsFalse(receiver.AdoptGeneration(7));
            Assert.IsFalse(receiver.ShouldApply(12));
            Assert.IsTrue(receiver.ShouldApply(13));
            Assert.IsTrue(receiver.AdoptGeneration(8));
            Assert.IsTrue(receiver.ShouldApply(1));
        }

        [Test]
        public void MissingParentLeavesOrderAvailableForRetry()
        {
            var receiver = new NetworkTransformReceiveState();
            Assert.IsTrue(receiver.AcceptGeneration(4, false));
            Assert.IsTrue(receiver.ShouldApply(7));
            Assert.IsTrue(receiver.AcceptGeneration(4, false));
            Assert.IsTrue(receiver.ShouldApply(7));
            receiver.Commit(default, 7);
            Assert.IsFalse(receiver.ShouldApply(7));
        }

        [Test]
        public void StreamResetKeepsTheLivePoseButDropsOrderingAndMotionHistory()
        {
            var receiver = new NetworkTransformReceiveState();
            receiver.AdoptGeneration(29);
            receiver.Commit(default, 115);
            receiver.DeriveVelocity(default, 1, ushort.MaxValue, out int gap);
            Assert.AreEqual(2, gap);
            receiver.ResetStream();
            Assert.IsTrue(receiver.hasLivePose);
            Assert.IsTrue(receiver.AcceptGeneration(2, false));
            Assert.IsTrue(receiver.ShouldApply(1));
            receiver.DeriveVelocity(default, 1, ushort.MaxValue, out gap);
            Assert.AreEqual(0, gap);
        }
    }
}
