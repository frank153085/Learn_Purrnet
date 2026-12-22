using NUnit.Framework;
using Unity.Mathematics;

namespace PurrNet.Tests
{
    public sealed class RigidbodySnapshotBufferTests
    {
        private static void Push(ref RigidbodySnapshotBuffer buffer, double senderTime, double now, int id = 0)
        {
            buffer.Push(new TimestampedSnapshot
            {
                time = buffer.MapToLocalTimeline(senderTime, now),
                position = new double3(id, 0, 0)
            });
        }

        [Test]
        public void ClockAdoptsEarlierArrivalButDriftsTowardLaterArrival()
        {
            var clock = new RigidbodySnapshotClock();
            Assert.AreEqual(8, clock.MapToLocalTimeline(0, 8, out _));
            Assert.IsFalse(clock.hasOffset);
            Assert.AreEqual(12, clock.MapToLocalTimeline(10, 12, out var first));
            Assert.AreEqual(0, first);

            // A half-second increase still uses drift. A larger jump resets the estimate.
            Assert.AreEqual(13.01, clock.MapToLocalTimeline(11, 13.5, out var drift), 1e-12);
            Assert.AreEqual(0.01, drift, 1e-12);
            Assert.AreEqual(14, clock.MapToLocalTimeline(12, 14, out var early));
            Assert.AreEqual(-0.01, early, 1e-12);
            Assert.AreEqual(16, clock.MapToLocalTimeline(13, 16, out var jump));
            Assert.AreEqual(1, jump);
        }

        [Test]
        public void BatchRebasesTheWholeWrappedRingWithoutCollapsingIntervals()
        {
            var buffer = RigidbodySnapshotBuffer.Create();
            for (int i = 0; i < 70; i++)
                Push(ref buffer, 1 + i / 64.0, 10, i);

            Assert.AreEqual(32, buffer.count);
            for (int i = 0; i < buffer.count; i++)
            {
                Assert.AreEqual(38 + i, buffer[i].position.x);
                Assert.AreEqual(10 - (31 - i) / 64.0, buffer[i].time);
            }
        }

        [Test]
        public void OnlyNonIncreasingTimesAreClamped()
        {
            var buffer = RigidbodySnapshotBuffer.Create();
            Push(ref buffer, 0, 2);
            Push(ref buffer, 0, 2);
            Push(ref buffer, 0, 1.9);
            Push(ref buffer, 0, 2.00021);
            Assert.AreEqual(2.0001, buffer[1].time, 1e-12);
            Assert.AreEqual(2.0002, buffer[2].time, 1e-12);
            Assert.AreEqual(2.00021, buffer[3].time);
        }

        [Test]
        public void TimingConventionAndLongGapsStartANewTimeline()
        {
            var buffer = RigidbodySnapshotBuffer.Create();
            Push(ref buffer, 1, 8);
            Assert.IsTrue(buffer.StartsNewTimeline(0, 8, 0f));
            Assert.IsFalse(buffer.StartsNewTimeline(2, 8.5, 0f));
            Assert.IsTrue(buffer.StartsNewTimeline(2, 8.51, 0f));
            Assert.IsFalse(buffer.StartsNewTimeline(2, 9, 0.25f));
            Assert.IsTrue(buffer.StartsNewTimeline(2, 9.01, 0.25f));

            buffer.Clear();
            Push(ref buffer, 0, 10);
            Assert.IsFalse(buffer.StartsNewTimeline(0, 10, 0f));
            Assert.IsTrue(buffer.StartsNewTimeline(2, 10, 0f));
        }

        [Test]
        public void DiscardKeepsTheValidSuffixAndResetsTheClockWhenEmpty()
        {
            var buffer = RigidbodySnapshotBuffer.Create();
            for (int i = 0; i < 40; i++)
                Push(ref buffer, 1 + i / 64.0, 10, i);
            buffer.DiscardThrough(29);
            Assert.AreEqual(2, buffer.count);
            Assert.AreEqual(38, buffer[0].position.x);
            Push(ref buffer, 1 + 40 / 64.0, 10, 40);
            Assert.AreEqual(10 - 2 / 64.0, buffer[0].time);
            Assert.AreEqual(40, buffer[2].position.x);

            buffer.DiscardThrough(2);
            Assert.AreEqual(0, buffer.count);
            Push(ref buffer, 1 + 41 / 64.0, 10.25);
            Assert.AreEqual(10.25, buffer[0].time);
        }
    }
}
