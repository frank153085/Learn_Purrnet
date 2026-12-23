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
        public void IdleFrameRechecksTheSameParentsSpawnStateAndId()
        {
            var parent = new GameObject("Cached parent");
            parent.SetActive(false);
            var identity = parent.AddComponent<NetworkIdentity>();
            var sender = new NetworkTransformSendState();
            try
            {
                sender.GatherForCapture();
                sender.RefreshLatestFrame(null, true);
                Assert.IsTrue(sender.canReuseCapture);
                sender.RefreshLatestFrame(parent.transform, true);
                Assert.IsFalse(sender.canReuseCapture);
                Assert.AreEqual(NetworkTransformFrame.LocalStatic, sender.latest.frame);
                Assert.AreEqual(NetworkTransformFrame.World, sender.current.frame);

                sender.GatherForCapture();
                identity.SetIsSpawned(true, true);
                sender.RefreshLatestFrame(parent.transform, true);
                Assert.IsTrue(sender.canReuseCapture, "A spawned identity still needs an ID");
                identity.SetID(new NetworkID(10));
                sender.RefreshLatestFrame(parent.transform, true);
                Assert.IsFalse(sender.canReuseCapture);
                Assert.AreEqual(NetworkTransformFrame.LocalIdentity, sender.latest.frame);
                Assert.AreEqual(NetworkTransformFrame.LocalStatic, sender.current.frame);

                sender.GatherForCapture();
                sender.RefreshLatestFrame(parent.transform, true);
                Assert.IsTrue(sender.canReuseCapture);
                identity.SetID(new NetworkID(11));
                sender.RefreshLatestFrame(parent.transform, true);
                Assert.IsFalse(sender.canReuseCapture);
                Assert.AreEqual(new NetworkID(11), sender.latest.parentId);
                Assert.AreEqual(new NetworkID(10), sender.current.parentId);

                sender.GatherForCapture();
                identity.SetIsSpawned(false, true);
                sender.RefreshLatestFrame(parent.transform, true);
                Assert.IsFalse(sender.canReuseCapture);
                Assert.AreEqual(NetworkTransformFrame.LocalStatic, sender.latest.frame);
                Assert.AreEqual(default(NetworkID), sender.latest.parentId);
            }
            finally
            {
                identity.SetIsSpawned(false, true);
                Object.DestroyImmediate(parent);
            }
        }

        [Test]
        public void RefreshCurrentFrameCopiesOnlyFrameAndHonorsParentSync()
        {
            var parent = new GameObject("Network parent");
            parent.SetActive(false);
            var identity = parent.AddComponent<NetworkIdentity>();
            var sender = new NetworkTransformSendState { current = At(1), latest = At(2) };
            try
            {
                identity.SetID(new NetworkID(7));
                identity.SetIsSpawned(true, true);
                sender.RefreshCurrentFrame(parent.transform, false);
                Assert.AreEqual(NetworkTransformFrame.LocalStatic, sender.current.frame);
                Assert.AreEqual(default(NetworkID), sender.current.parentId);

                sender.RefreshLatestFrame(parent.transform, true);
                sender.RefreshCurrentFrame(parent.transform, true);
                Assert.AreEqual(NetworkTransformFrame.LocalIdentity, sender.current.frame);
                Assert.AreEqual(new NetworkID(7), sender.current.parentId);
                Assert.AreEqual(At(1).data, sender.current.data);
                Assert.AreEqual(At(2).data, sender.latest.data);

                sender.RefreshCurrentFrame(null, true);
                Assert.AreEqual(NetworkTransformFrame.World, sender.current.frame);
                Assert.AreEqual(default(NetworkID), sender.current.parentId);
            }
            finally
            {
                identity.SetIsSpawned(false, true);
                Object.DestroyImmediate(parent);
            }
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
