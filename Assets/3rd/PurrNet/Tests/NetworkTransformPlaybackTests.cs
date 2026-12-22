using NUnit.Framework;
using PurrNet.Packing;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformPlaybackTests
    {
        private static NetworkTransformState Sample(float x)
        {
            return new NetworkTransformState
            {
                data = new NetworkTransformData((CompressedVector3)new Vector3(x, 0, 0), null,
                    Quaternion.identity, Vector3.one)
            };
        }

        private static float X(NetworkTransformState state) => state.data.position.Value.x.value;

        [Test]
        public void HistoryInterpolatesAcrossWrapAndLimitsExtrapolationDuringGaps()
        {
            var history = new NetworkTransformReceiveHistory();
            try
            {
                history.Push(65534, Sample(0));
                history.Push(2, Sample(4));
                Assert.AreEqual(2, X(history.Sample(0, 4, null, default)), 0.001f);

                history.Push(12, Sample(100));
                Assert.AreEqual(8, X(history.Sample(10, 4, null, default)), 0.001f);

                history.Clear();
                var parented = Sample(100);
                parented.frame = NetworkTransformFrame.LocalIdentity;
                parented.parentId = new NetworkID(1);
                history.Push(20, Sample(7));
                history.Push(22, parented);
                Assert.AreEqual(7, X(history.Sample(21, 4, null, default)), 0.001f);
                Assert.AreEqual(parented, history.Sample(22, 4, null, default));
            }
            finally
            {
                history.Release();
            }
        }

        [Test]
        public void OverwrittenAndReleasedSamplesCannotLeakIntoTheNextStream()
        {
            var history = new NetworkTransformReceiveHistory();
            try
            {
                for (ushort i = 0; i < 40; i++)
                    history.Push(i, Sample(i));

                Assert.AreEqual(32, history.count);
                Assert.AreEqual(8, X(history.Sample(0, 2, null, default)), 0.001f);
                history.Release();
                history.Release();
                Assert.AreEqual(0, history.count);
                Assert.AreEqual(42, X(history.Sample(0, 2, null, Sample(42))), 0.001f);
                history.Push(11, Sample(5));
                Assert.AreEqual(5, X(history.Sample(2, 2, null, default)), 0.001f);
            }
            finally
            {
                history.Release();
            }
        }

        [Test]
        public void PlaybackRendersOncePerTickThenRestsUntilWoken()
        {
            var go = new GameObject("Transform playback");
            go.SetActive(false);
            var playback = new NetworkTransformPlayback();
            try
            {
                var source = go.AddComponent<NetworkTransform>();
                source.SetSyncStrategy(new NetworkTransformSyncStrategy());
                var sample = Sample(3);
                playback.AdvanceSenderTick(10);
                playback.SetAnchor(sample, default, 1);
                playback.RecordSample(10, sample);
                Assert.IsTrue(playback.TryRender(source, 1, 13, true, out var first));
                Assert.AreEqual(sample, first);
                Assert.IsFalse(playback.TryRender(source, 1, 13, true, out _));
                Assert.IsTrue(playback.needsRender);
                Assert.IsFalse(playback.TryRender(source, 2, 14, true, out _));
                Assert.IsFalse(playback.needsRender);

                playback.Wake();
                Assert.IsTrue(playback.TryRender(source, 3, 15, true, out _));
                playback.Reset();
                playback.Wake();
                Assert.IsFalse(playback.hasAnchor);
                Assert.IsFalse(playback.needsRender);
            }
            finally
            {
                playback.ReleaseHistory();
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ParentChangeBlendsInWorldSpaceUntilSmoothingIsCleared()
        {
            var playback = new NetworkTransformPlayback();
            var sample = Sample(0);
            sample.frame = NetworkTransformFrame.LocalIdentity;
            sample.parentId = new NetworkID(1);
            var world = Vector3.right * 10;
            Assert.IsFalse(playback.BlendFrameChange(sample, ref world));

            sample.parentId = new NetworkID(2);
            world = Vector3.zero;
            Assert.IsTrue(playback.BlendFrameChange(sample, ref world));
            Assert.AreEqual(8f, world.x, 0.001f);
            playback.ClearSmoothing();
            world = Vector3.zero;
            Assert.IsFalse(playback.BlendFrameChange(sample, ref world));
        }

        [Test]
        public void CorrectionStopsOnTeleportOrFrameChange()
        {
            var correction = new NetworkTransformCorrection();
            var target = Sample(0);
            correction.Capture(Sample(11), target);
            Assert.IsFalse(correction.active);

            correction.Capture(Sample(10), target);
            Assert.IsTrue(correction.active);
            correction.Tick(ref target, 1f / 30f);
            Assert.That(X(target), Is.InRange(9.98f, 10f));
            target.frame = NetworkTransformFrame.LocalStatic;
            correction.Tick(ref target, 1f / 30f);
            Assert.IsFalse(correction.active);
        }
    }
}
