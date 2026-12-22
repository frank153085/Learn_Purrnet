using NUnit.Framework;
using PurrNet.Packing;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformCaptureTests
    {
        private NetworkTransformCaptureHistory _history;

        [TearDown]
        public void Release() => _history.Release();

        private static NetworkTransformState At(float x) => new()
        {
            data = new NetworkTransformData((CompressedVector3)(Vector3.right * x), null,
                Quaternion.identity, Vector3.one)
        };

        [Test]
        public void OnlyTheMostRecentTickInEachSlotCanBeRead()
        {
            Assert.IsFalse(_history.TryGet(0, out _));
            _history.Record(0, At(3));
            _history.Record(0, At(5));
            Assert.IsTrue(_history.TryGet(0, out var updated));
            Assert.AreEqual(At(5), updated);

            _history.Record(32, At(7));
            Assert.IsFalse(_history.TryGet(0, out _));
            Assert.IsTrue(_history.TryGet(32, out var latest));
            Assert.AreEqual(At(7), latest);

            _history.Release();
            _history.Release();
            _history.Record(33, At(11));
            Assert.IsFalse(_history.TryGet(32, out _));
        }

        [Test]
        public void IdleTicksReuseTheCaptureUntilPoseOrFrameChanges()
        {
            var sender = new NetworkTransformSendState();
            sender.RememberRawPose(Vector3.zero, Quaternion.identity, Vector3.one);
            sender.latest = At(1);
            sender.GatherForCapture();
            sender.Capture(sender.current);
            sender.Capture(sender.current);
            Assert.IsTrue(sender.canReuseCapture);
            Assert.AreEqual(1u, sender.revision);

            sender.ChangeFrame(NetworkTransformFrame.LocalIdentity, new NetworkID(10));
            Assert.IsFalse(sender.canReuseCapture);
            Assert.AreEqual(NetworkTransformFrame.World, sender.current.frame);
            sender.GatherForCapture();
            sender.Capture(sender.current);
            Assert.AreEqual(2u, sender.revision);
            Assert.AreEqual(new NetworkID(10), sender.captured.parentId);

            sender.Invalidate();
            Assert.IsFalse(sender.canReuseCapture);
            Assert.IsFalse(sender.hasRawPose);
            Assert.AreEqual(2u, sender.revision);
        }

        [Test]
        public void GenerationWrapsWhileTheEpochKeepsAdvancing()
        {
            var sender = new NetworkTransformSendState();
            for (int i = 0; i < 256; i++)
                sender.BumpGeneration();

            Assert.AreEqual(0, sender.generation);
            Assert.AreEqual(256u, sender.epoch);
        }

        [Test]
        public void ChordAcrossWrapRequiresEveryIntermediateTickInTheSameFrame()
        {
            var start = At(0);
            var end = At(3);
            _history.Record(65535, At(1));
            Assert.IsFalse(_history.IsChordInterpolable(start, 65534, 1, end, null));
            _history.Record(0, At(2));
            Assert.IsTrue(_history.IsChordInterpolable(start, 65534, 1, end, null));

            var changed = At(2);
            changed.frame = NetworkTransformFrame.LocalStatic;
            _history.Record(0, changed);
            Assert.IsFalse(_history.IsChordInterpolable(start, 65534, 1, end, null));
            _history.Record(0, At(80));
            Assert.IsFalse(_history.IsChordInterpolable(start, 65534, 1, end, null));
        }
    }
}
