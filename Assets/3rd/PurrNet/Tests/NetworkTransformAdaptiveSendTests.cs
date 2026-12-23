using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformAdaptiveSendTests
    {
        private NetworkTransform _transform;
        private NTUnreliableSendStream _stream;
        private NTUnreliableSendStream _peer;
        private NTLastAdaptiveWrite _lastWrite;

        [SetUp]
        public void SetUp()
        {
            var go = new GameObject("Adaptive sender");
            go.SetActive(false);
            _transform = go.AddComponent<NetworkTransform>();
            _transform.registration.Register(null, false, 0, new NetworkID(41));
            _transform.SetSyncStrategy(new NetworkTransformSyncStrategy { breakRedundancy = 3 });
            _stream = new NTUnreliableSendStream();
            _peer = new NTUnreliableSendStream();
            _stream.slots.EnsureCapacity(1);
            _peer.slots.EnsureCapacity(1);
            _lastWrite = null;
        }

        [TearDown]
        public void TearDown()
        {
            _stream.slots.ReleaseAdaptive();
            _peer.slots.ReleaseAdaptive();
            Object.DestroyImmediate(_transform.gameObject);
        }

        private bool Advance(ushort tick, bool force = false) =>
            NetworkTransformModule.TryAdvanceAdaptive(_transform, _stream, tick, default, false, force, ref _lastWrite);

        [Test]
        public void SameTickRetryDoesNotAdvanceOrDetachHistory()
        {
            Assert.IsTrue(Advance(8));
            _peer.SetAdaptive(_transform, _lastWrite);
            Assert.IsTrue(Advance(8, true));
            Assert.AreSame(_lastWrite, _peer.GetAdaptive(_transform));
            Assert.AreEqual(2, _lastWrite.refs);
            Assert.IsFalse(_lastWrite.hasPrev);
        }

        [Test]
        public void ConfirmingRestAdvancesHistoryAcrossTickWrapAndSchedulesRedundancy()
        {
            Assert.IsTrue(Advance(ushort.MaxValue));
            Assert.IsTrue(Advance(0));
            Assert.IsTrue(_lastWrite.restConfirmed);
            Assert.AreEqual(ushort.MaxValue, _lastWrite.prevTick);
            Assert.AreEqual(3, _lastWrite.redundancy);

            Assert.IsTrue(Advance(1, true));
            Assert.IsTrue(_lastWrite.hasPrevPrev);
            Assert.AreEqual(ushort.MaxValue, _lastWrite.prevPrevTick);
            Assert.AreEqual(0, _lastWrite.prevTick);
            Assert.AreEqual(2, _lastWrite.redundancy);
        }

        [Test]
        public void HoldingAReconstructibleEntryLeavesBothPeersOnTheSameHistory()
        {
            // Choose a non-anchor tick outside this object's staggered refresh slot.
            ushort tick = (ushort)((_transform.registration.id.GetHashCode() & 1) == 0 ? 1 : 2);
            Assert.IsTrue(Advance((ushort)(tick - 1)));
            _lastWrite.restConfirmed = true;
            _peer.SetAdaptive(_transform, _lastWrite);

            Assert.IsFalse(Advance(tick));
            Assert.AreSame(_lastWrite, _peer.GetAdaptive(_transform));
            Assert.AreEqual(tick - 1, _lastWrite.tick);
            Assert.IsTrue(Advance(tick, true));
            Assert.AreNotSame(_lastWrite, _peer.GetAdaptive(_transform));
            Assert.AreEqual(tick, _lastWrite.tick);
            Assert.AreEqual(tick - 1, _peer.GetAdaptive(_transform).tick);
        }

        [Test]
        public void AbsoluteEntryResetsPredictionOnlyForItsOwnStream()
        {
            Assert.IsTrue(Advance(9));
            Assert.IsTrue(Advance(10));
            _lastWrite.refreshInterval = 2;
            _peer.SetAdaptive(_transform, _lastWrite);

            NetworkTransformModule.ResetAdaptiveAfterAbsolute(_transform, _stream, 10, _lastWrite);
            var reset = _stream.GetAdaptive(_transform);
            Assert.AreNotSame(_lastWrite, reset);
            Assert.IsTrue(reset.restConfirmed);
            Assert.IsFalse(reset.hasPrev);
            Assert.IsFalse(reset.hasPrevPrev);
            Assert.AreEqual(0, reset.refreshInterval);
            Assert.AreEqual(0, reset.redundancy);
            Assert.IsTrue(_lastWrite.hasPrev);
            Assert.AreEqual(2, _lastWrite.refreshInterval);
            Assert.AreEqual(3, _lastWrite.redundancy);
        }
    }
}
