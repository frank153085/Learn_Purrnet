using NUnit.Framework;
using PurrNet.Packing;
using Unity.Mathematics;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformConvergenceTests
    {
        private static NetworkTransformState Pose(float x, bool absolute = false)
        {
            var data = absolute
                ? new NetworkTransformData(null, new double3(1e10 + x, 0, 0), Quaternion.identity, Vector3.one)
                : new NetworkTransformData((CompressedVector3)(Vector3.right * x), null, Quaternion.identity, Vector3.one);
            return new NetworkTransformState { data = data };
        }

        private static double X(NetworkTransformState state) => state.data.absolutePosition.HasValue
            ? state.data.absolutePosition.Value.x - 1e10
            : state.data.position.Value.x.value;

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void StationaryTargetSettlesWithinOneSecondAtTwentyHz(bool absolute, bool refresh)
        {
            var correction = new NetworkTransformCorrection();
            var sample = Pose(7, absolute);
            correction.Capture(Pose(0, absolute), sample);
            double last = 0;
            for (int i = 0; i < 20; ++i)
            {
                if (i > 0 && refresh && i % 2 == 0)
                    correction.Capture(sample, sample);
                var display = sample;
                if (correction.active)
                    correction.Tick(ref display, .05f);
                double x = X(display);
                Assert.That(x, Is.InRange(last, 7.001));
                if (i == 0) Assert.Less(x, .02);
                last = x;
            }
            Assert.AreEqual(7, last, .02);
        }

        [Test]
        public void MovingTargetDoesNotReverseWhenAnAheadPredictionIsCorrected()
        {
            var correction = new NetworkTransformCorrection();
            correction.Seed(Pose(0), Vector3.right * 4, Quaternion.identity);
            double previous = 0;
            for (int i = 0; i < 10; i++)
            {
                var display = Pose(i * .125f);
                correction.Tick(ref display, .05f);
                Assert.GreaterOrEqual(X(display), previous - .001);
                previous = X(display);
            }
        }

        [Test]
        public void ASecondReparentUsesTheLastDisplayedWorldPositionOnce()
        {
            var playback = new NetworkTransformPlayback();
            var state = Pose(0);
            state.frame = NetworkTransformFrame.LocalIdentity;
            state.parentId = new NetworkID(1);
            var world = Vector3.right * 10;
            playback.BlendFrameChange(state, ref world);
            state.parentId = new NetworkID(2);
            world = Vector3.zero;
            playback.BlendFrameChange(state, ref world);
            Assert.AreEqual(8f, world.x, .001f);
            state.parentId = new NetworkID(3);
            world = Vector3.right * 3;
            playback.BlendFrameChange(state, ref world);
            Assert.AreEqual(7f, world.x, .001f);
        }

        [Test]
        public void ANewStreamCanRenderAtTickZeroAndAtTheSameTickAsTheOldOwner()
        {
            var go = new GameObject("New playback stream");
            go.SetActive(false);
            var playback = new NetworkTransformPlayback();
            try
            {
                var nt = go.AddComponent<NetworkTransform>();
                nt.SetSyncStrategy(new NetworkTransformSyncStrategy());
                for (int i = 1; i <= 2; i++)
                {
                    playback.Reset();
                    playback.AdvanceSenderTick(12);
                    playback.SetAnchor(Pose(i), default, 0);
                    playback.RecordSample(12, Pose(i));
                    Assert.IsTrue(playback.TryRender(nt, 0, 13, true, out var output));
                    Assert.AreEqual(i, X(output), .001);
                    Assert.IsFalse(playback.TryRender(nt, 0, 13, true, out _));
                }
            }
            finally
            {
                playback.ReleaseHistory();
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void GenerationChangeInvalidatesVelocityButKeepsTheDisplayedPose()
        {
            var receiver = new NetworkTransformReceiveState();
            Assert.IsTrue(receiver.AcceptGeneration(255, true));
            receiver.Commit(Pose(3), 123);
            Assert.IsFalse(receiver.AcceptGeneration(254, false));
            receiver.DeriveVelocity(Pose(5), 11, 10, out int gap);
            Assert.AreEqual(1, gap);
            Assert.IsTrue(receiver.AcceptGeneration(0, true));
            Assert.IsTrue(receiver.ShouldApply(1));
            Assert.IsTrue(receiver.hasLivePose);
            Assert.AreEqual(3, receiver.latest.position.Value.x.value, .001);
            receiver.DeriveVelocity(Pose(5), 11, 10, out gap);
            Assert.AreEqual(0, gap);
        }

        [Test]
        public void LocalTickWrapKeepsTheSamePlaybackAge()
        {
            var go = new GameObject("Playback clock");
            go.SetActive(false);
            var playback = new NetworkTransformPlayback();
            try
            {
                var nt = go.AddComponent<NetworkTransform>();
                nt.SetSyncStrategy(new NetworkTransformSyncStrategy());
                var speed = NetworkTransformVelocity.Derive(Pose(0), Pose(1), 1);
                playback.AdvanceSenderTick(10);
                playback.SetAnchor(Pose(1), speed, uint.MaxValue - 1);
                Assert.IsTrue(playback.TryRender(nt, 2, 0, false, out var output));
                Assert.AreEqual(3, X(output), .001);
            }
            finally
            {
                playback.ReleaseHistory();
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ChangingParentDiscardsTheOldCorrectionBeforeRecapture()
        {
            var correction = new NetworkTransformCorrection();
            correction.Seed(Pose(1), Vector3.right * 5, Quaternion.identity);
            var next = Pose(3);
            next.frame = NetworkTransformFrame.LocalIdentity;
            next.parentId = new NetworkID(2);
            correction.Capture(next, next);
            correction.Tick(ref next, .05f);
            Assert.AreEqual(3, X(next), .001);
        }

        private sealed class Frame : System.IDisposable
        {
            public int releases;
            public void Dispose() => releases++;
        }

        [Test]
        public void ReducingTheDisposableBufferLimitReleasesRetiredFramesExactlyOnce()
        {
            var first = new Frame();
            var second = new Frame();
            var third = new Frame();
            var fourth = new Frame();
            var channel = new InterpolatedWithDispose<Frame>((a, b, t) => null, 1f, first, 3, 2);
            channel.Add(second);
            channel.Add(third);
            channel.maxBufferSize = 1;
            Assert.AreEqual(1, channel.bufferSize);
            Assert.AreEqual(1, first.releases);
            Assert.AreEqual(0, second.releases);
            channel.Add(fourth);
            Assert.AreEqual(1, channel.bufferSize);
            Assert.AreEqual(1, second.releases);
            channel.Teleport(null);
            foreach (var item in new[] { first, second, third, fourth })
                Assert.AreEqual(1, item.releases);
        }

        [Test]
        public void TeleportRestoresStartupBufferingWhileAChannelIsPlaying()
        {
            var channel = new Interpolated<float>(Mathf.Lerp, 1f, 0, 3, 2);
            channel.Add(1f);
            channel.Add(2f);
            Assert.AreEqual(.5f, channel.Advance(.5f));
            channel.Teleport(10f);
            channel.Add(12f);
            Assert.AreEqual(10f, channel.Advance(.5f));
            channel.Add(14f);
            Assert.AreEqual(11f, channel.Advance(.5f));
        }
    }
}
