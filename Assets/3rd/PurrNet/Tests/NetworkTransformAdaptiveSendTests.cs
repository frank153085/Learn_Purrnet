using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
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

        private bool Advance(ushort tick, bool force = false)
        {
            var result = _stream.slots.Schedule(_transform, 0, tick, false, force);
            _lastWrite = _stream.GetAdaptive(_transform);
            return result == NTWriteResult.Written;
        }

        [Test]
        public void MtuUsesThePacketDistanceChainAndAllowsAnExactFit()
        {
            NetworkManager.CallAllRegisters();
            using var body = BitPackerPool.Get();
            body.WriteBits(3, 2);
            var writer = new NTPacketWriter();
            var plan = new NTEntryPlan { distance = 3, body = body };
            try
            {
                Assert.IsFalse(writer.WouldOverflow(0, plan.distance, plan.bodyBits));
                writer.Append(_transform, 1, plan);
                var exact = writer.packet.positionInBits + 128 + 2 + plan.bodyBits;
                Assert.IsFalse(writer.WouldOverflow(exact, 3, plan.bodyBits));
                Assert.IsTrue(writer.WouldOverflow(exact - 1, 3, plan.bodyBits));
                Assert.IsTrue(writer.WouldOverflow(exact, 4, plan.bodyBits));

                plan.distance = 0;
                writer.Append(_transform, 1, plan);
                plan.distance = 3;
                writer.Append(_transform, 1, plan);
                writer.Finish();

                var end = writer.packet.positionInBits;
                writer.packet.ResetPositionAndMode(true);
                var reader = new NetworkTransformModule.DeltaReader(writer.packet, end);
                Assert.IsTrue(reader.TryReadCount(out int count));
                Assert.AreEqual(3, count);
                foreach (int distance in new[] { 3, 0, 3 })
                {
                    Assert.IsTrue(reader.TryReadHeader(out _, out int next, out bool absolute, out _, out int dist));
                    Assert.AreEqual(distance == 0, absolute);
                    if (!absolute) Assert.AreEqual(distance, dist);
                    Assert.AreEqual(3UL, writer.packet.ReadBits(2));
                    Assert.AreEqual(next, writer.packet.positionInBits);
                }
                Assert.AreEqual(end, writer.packet.positionInBits);
            }
            finally
            {
                writer.packet?.Dispose();
                NTSharedEntries.Release(writer.entries);
            }
        }

        [Test]
        public void ResetFloorRejectsTheOldTickAndLossReturnsThePreviousAnchor()
        {
            var slots = _stream.slots;
            slots.TrackPrevious();
            slots.baselines[0].hasFloor = true;
            slots.baselines[0].floorTick = ushort.MaxValue;
            var entry = new NTUnreliableEntry { tick = ushort.MaxValue };
            Assert.IsFalse(slots.TryAdopt(0, entry, 1, true));
            entry.tick = 0;
            Assert.IsTrue(slots.TryAdopt(0, entry, 2, false));
            Assert.IsFalse(slots.TryAdopt(0, entry, 2, true));
            entry.tick = 1;
            Assert.IsFalse(slots.TryAdopt(0, entry, 3, false));
            Assert.IsTrue(slots.TryAdopt(0, entry, 3, true));
            var previous = slots.BeforeLoss(0, entry.tick);
            Assert.IsTrue(previous.has);
            Assert.AreEqual(0, previous.tick);
        }

        [Test]
        public void RedundancyWaitsForItsIntervalUnlessForcedOrAnchored()
        {
            var history = new NTLastAdaptiveWrite { redundancy = 2 };
            Assert.IsTrue(history.CanHold(false, false, NTUnreliable.REDUNDANCY_INTERVAL - 1));
            Assert.IsFalse(history.CanHold(false, false, NTUnreliable.REDUNDANCY_INTERVAL));
            Assert.IsFalse(history.CanHold(true, false, 0));
            Assert.IsFalse(history.CanHold(false, true, 0));
            history.redundancy = 0;
            Assert.IsTrue(history.CanHold(false, false, NTUnreliable.REDUNDANCY_INTERVAL));
        }

        [Test]
        public void AnAcknowledgedStationaryRevisionStaysAsleepUntilForced()
        {
            _stream.slots.baselines[0].revision = _transform.capturedRevision;
            Assert.AreEqual(NTWriteResult.SkipAcked, _stream.slots.Schedule(_transform, 0, 1000, true, false));
            Assert.IsNull(_stream.GetAdaptive(_transform));
            Assert.AreEqual(NTWriteResult.Written, _stream.slots.Schedule(_transform, 0, 1000, true, true));
            Assert.IsNotNull(_stream.GetAdaptive(_transform));
        }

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

            _stream.slots.ResetAbsolute(_transform, 0, 10);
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
