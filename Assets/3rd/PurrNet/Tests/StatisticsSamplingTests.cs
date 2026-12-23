using NUnit.Framework;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class StatisticsSamplingTests
    {
        [TestCase(8, 5)]
        [TestCase(19, 9)]
        [TestCase(20, 20)]
        [TestCase(60, 20)]
        public void ClientProbesRespectTheTickRateAndInclusiveDeadline(int tickRate, int expectedRate)
        {
            var probes = ClientProbeSchedule.Create();
            probes.SetTickRate(tickRate);
            probes.Reset(0f);
            float interval = 1f / expectedRate;
            Assert.IsFalse(probes.IsPacketDue(interval - 0.00001f));
            Assert.IsTrue(probes.IsPacketDue(interval));
            Assert.AreEqual(0u, probes.RecordPacketSent(interval));
            Assert.IsFalse(probes.IsPacketDue(interval));
            Assert.IsTrue(probes.IsPacketDue(2 * interval));
        }

        [Test]
        public void ReconnectionRestartsLossWindowButAllowsImmediateProbes()
        {
            var probes = ClientProbeSchedule.Create();
            probes.Reset(0f);
            probes.RecordPacketSent(2f);
            probes.RecordPingSent(3f);
            Assert.AreEqual(100, probes.CalculateLoss(3f, 0f));
            Assert.IsFalse(probes.IsPingDue(3f, 0.5f));

            probes.Reset(3f);
            Assert.IsTrue(probes.IsPingDue(3f, 0.5f));
            Assert.IsTrue(probes.IsPacketDue(3f));
            Assert.AreEqual(0u, probes.RecordPacketSent(3f));
            probes.Acknowledge(0);
            Assert.AreEqual(0, probes.CalculateLoss(6f, 0f));
        }

        [Test]
        public void PingWarmupRequiresFiveSamplesAndUsesTheMostRecentMedian()
        {
            var estimate = PingEstimator.Create();
            var now = Time.unscaledTime;
            foreach (var sample in new[] { 1, 50, 2, 40 })
                Assert.IsFalse(estimate.TryWarmUp(sample, now - 2f));

            Assert.IsFalse(estimate.TryWarmUp(3, now));
            Assert.IsTrue(estimate.TryWarmUp(100, now - 2f));
            Assert.AreEqual(40f, estimate.smoothedPing);
            Assert.AreEqual(0f, estimate.smoothedJitter);

            estimate.Sample(140);
            Assert.AreEqual(55f, estimate.smoothedPing, 0.0001f);
            Assert.AreEqual(6.25f, estimate.smoothedJitter, 0.0001f);
            estimate.Sample(5);
            Assert.AreEqual(50f, estimate.smoothedPing, 0.0001f);
            Assert.AreEqual(14.296875f, estimate.smoothedJitter, 0.0001f);
        }

        [Test]
        public void PingResetForgetsSamplesButKeepsLocalFrameStalls()
        {
            var estimate = PingEstimator.Create();
            estimate.TrackFrame(1f);
            estimate.TrackFrame(1.125f);
            Assert.IsFalse(estimate.CrossedStall(1f));
            estimate.TrackFrame(1.375f);

            for (int i = 0; i < 5; i++)
                estimate.TryWarmUp(80, Time.unscaledTime - 2f);

            estimate.Sample(100);
            estimate.Reset();
            Assert.AreEqual(0f, estimate.smoothedPing);
            Assert.AreEqual(0f, estimate.smoothedJitter);
            Assert.IsFalse(estimate.TryWarmUp(20, Time.unscaledTime - 2f));
            Assert.IsTrue(estimate.CrossedStall(1.375f));
            Assert.IsFalse(estimate.CrossedStall(1.376f));
        }

        [Test]
        public void LossUsesInclusiveWindowAndGraceBoundaries()
        {
            var loss = PacketLossWindow.Create();
            loss.RecordSent(4.99f);
            loss.Acknowledge(loss.RecordSent(5f));
            loss.RecordSent(8f);
            loss.RecordSent(9.5f);
            loss.RecordSent(9.51f);

            Assert.AreEqual(0, loss.Calculate(10f, 7.01f, 0f));
            Assert.AreEqual(66, loss.Calculate(10f, 7f, 0f));
            Assert.AreEqual(50, loss.Calculate(10f, 7f, 500f));
            Assert.AreEqual(0, loss.Calculate(10f, 7f, 2000f));
        }

        [Test]
        public void OldAcknowledgementsCannotMarkReusedSlots()
        {
            var loss = PacketLossWindow.Create();
            var oldest = loss.RecordSent(1f);
            for (int i = 1; i < 256; i++)
                loss.RecordSent(1f);

            var latest = loss.RecordSent(8f);
            loss.Acknowledge(oldest);
            Assert.AreEqual(100, loss.Calculate(10f, 0f, 0f));
            loss.Acknowledge(latest);
            loss.Acknowledge(latest);
            Assert.AreEqual(0, loss.Calculate(10f, 0f, 0f));

            loss.Reset();
            Assert.AreEqual(0u, loss.RecordSent(8f));
            Assert.AreEqual(100, loss.Calculate(10f, 0f, 0f));
        }

        [Test]
        public void QualityRequiresConsecutiveTicksAndEnoughTimeInBothDirections()
        {
            var quality = NetworkQualityTransition.Create();
            Assert.IsFalse(quality.Update(100, 100, 60, 1f, 1f));
            Assert.IsFalse(quality.Update(100, 100, 60, 2f, 1f));
            Assert.IsFalse(quality.Update(99, 100, 60, 3f, 1f));
            Assert.IsFalse(quality.Update(110, 100, 60, 4f, 1f));
            Assert.IsFalse(quality.Update(100, 100, 60, 4.25f, 1f));
            Assert.IsFalse(quality.Update(100, 100, 60, 4.5f, 1f));
            Assert.IsTrue(quality.Update(100, 100, 60, 5f, 1f));
            Assert.IsTrue(quality.isActive);

            Assert.IsFalse(quality.Update(61, 100, 60, 6f, 1f));
            Assert.IsFalse(quality.Update(60, 100, 60, 7f, 1f));
            Assert.IsFalse(quality.Update(55, 100, 60, 7.5f, 1f));
            Assert.IsTrue(quality.Update(60, 100, 60, 8f, 1f));
            Assert.IsFalse(quality.isActive);
        }

        [Test]
        public void QualityResetCanCancelPendingTransitionsBeforeLoweringFlags()
        {
            var quality = NetworkQualityTransition.Create();
            Assert.IsTrue(quality.Update(100, 100, 60, 0f, 0f));
            Assert.IsFalse(quality.Update(60, 100, 60, 0f, 1f));
            Assert.IsFalse(quality.Update(60, 100, 60, 1f, 1f));
            quality.ResetTransition();
            Assert.IsFalse(quality.Update(60, 100, 60, 2f, 1f));
            Assert.IsTrue(quality.isActive);
            Assert.IsTrue(quality.Deactivate());
            Assert.IsFalse(quality.Deactivate());
            Assert.IsFalse(quality.isActive);
        }

        [Test]
        public void TrafficReportsAccumulatedKilobytesWithoutScalingByElapsedTime()
        {
            var traffic = new TrafficCounter();
            traffic.RecordReceived(1024);
            traffic.RecordReceived(512);
            traffic.RecordSent(256);
            Assert.IsFalse(traffic.IsDue(0.99f));
            Assert.IsTrue(traffic.IsDue(1f));
            traffic.Sample(2f, out var download, out var upload);
            Assert.AreEqual(1.5f, download);
            Assert.AreEqual(0.25f, upload);
            Assert.IsFalse(traffic.IsDue(2.5f));
            Assert.IsTrue(traffic.IsDue(3f));
            traffic.Sample(3f, out download, out upload);
            Assert.AreEqual(0f, download);
            Assert.AreEqual(0f, upload);
        }

        [Test]
        public void FrameRateUsesTheLastTwoAndAHalfSecondsAndKeepsSendTimeOnReset()
        {
            var fps = ServerFrameRateWindow.Create();
            Assert.IsFalse(fps.TrySample(0.25f, 120f, out _, out _, out _));
            Assert.IsFalse(fps.TrySample(0.5f, 30f, out _, out _, out _));
            Assert.IsTrue(fps.TrySample(3f, 60f, out var average, out var maximum, out var minimum));
            Assert.AreEqual((45, 60, 30), (average, maximum, minimum));

            fps.Reset();
            Assert.IsFalse(fps.TrySample(3.5f, 70f, out _, out _, out _));
            Assert.IsTrue(fps.TrySample(4f, 80f, out average, out maximum, out minimum));
            Assert.AreEqual((75, 80, 70), (average, maximum, minimum));
        }

        [Test]
        public void FrameRateDiscardsOverwrittenSamples()
        {
            var fps = ServerFrameRateWindow.Create();
            Assert.IsFalse(fps.TrySample(0.25f, 10f, out _, out _, out _));
            for (int i = 0; i < 255; i++)
                Assert.IsFalse(fps.TrySample(0.5f, 60f, out _, out _, out _));

            Assert.IsTrue(fps.TrySample(1f, 60f, out var average, out var maximum, out var minimum));
            Assert.AreEqual((60, 60, 60), (average, maximum, minimum));
        }
    }
}
