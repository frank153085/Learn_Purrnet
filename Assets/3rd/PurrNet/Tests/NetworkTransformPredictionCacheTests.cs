using NUnit.Framework;
using PurrNet.Modules;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformPredictionCacheTests
    {
        [Test]
        public void ExtendingAnIntervalReusesOnlyVerifiedStepsAndAlwaysChecksTheEndpoint()
        {
            var cache = new NetworkTransformPredictionCache();
            var history = new NTLastAdaptiveWrite { prevTick = 5, prevPrevTick = 2 };
            Assert.AreEqual(1, cache.FirstStep(8, history, 3, 6));

            cache.Record(8, history, 3, 12);
            Assert.AreEqual(5, cache.FirstStep(8, history, 3, 6));
            Assert.AreEqual(4, cache.FirstStep(8, history, 3, 4));
            Assert.AreEqual(2, cache.FirstStep(8, history, 3, 2));
        }

        [Test]
        public void AnyChangeToThePredictionChainRestartsVerification()
        {
            var cache = new NetworkTransformPredictionCache();
            var history = new NTLastAdaptiveWrite { prevTick = 5, prevPrevTick = 2 };
            cache.Record(8, history, 3, 12);
            Assert.AreEqual(1, cache.FirstStep(9, history, 3, 6));
            Assert.AreEqual(1, cache.FirstStep(8, history, 1, 6));
            history.prevTick++;
            Assert.AreEqual(1, cache.FirstStep(8, history, 3, 6));
            history.prevTick--;
            history.prevPrevTick++;
            Assert.AreEqual(1, cache.FirstStep(8, history, 3, 6));
        }

        [Test]
        public void TickWrapPreservesProgressButAnOlderEndpointDoesNot()
        {
            var cache = new NetworkTransformPredictionCache();
            var history = new NTLastAdaptiveWrite();
            cache.Record(65534, history, 0, 1);
            Assert.AreEqual(4, cache.FirstStep(65534, history, 0, 7));
            cache.Record(5, history, 0, 4);
            Assert.AreEqual(1, cache.FirstStep(5, history, 0, 7));
        }
    }
}
