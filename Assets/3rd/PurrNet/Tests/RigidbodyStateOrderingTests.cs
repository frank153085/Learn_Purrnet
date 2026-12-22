using NUnit.Framework;

namespace PurrNet.Tests
{
    public sealed class RigidbodyStateOrderingTests
    {
        [Test]
        public void AuthorityTracksConnectedPlayerIdAndPreservesSourceOrder()
        {
            var order = new RigidbodyStateOrdering();
            order.InitializeServer(null);
            Assert.IsFalse(order.TryBeginAuthority(null));

            var first = new RigidbodyStateData { sequence = order.NextSourceSequence() };
            Assert.IsTrue(order.TryRelay(ref first));
            Assert.AreEqual(1u, first.authorityEpoch);
            Assert.AreEqual(1u, first.sequence);

            Assert.IsTrue(order.TryBeginAuthority(new PlayerID(2, false)));
            Assert.IsFalse(order.TryGetLatest(out _));
            Assert.IsFalse(order.TryBeginAuthority(new PlayerID(2, true)));
            var next = new RigidbodyStateData { sequence = order.NextSourceSequence() };
            Assert.AreEqual(2u, next.sequence);
            Assert.IsTrue(order.TryRelay(ref next));
            Assert.AreEqual(2u, next.authorityEpoch);
            Assert.AreEqual(1u, next.sequence);

            Assert.IsTrue(order.TryBeginAuthority(new PlayerID(3, false)));
            Assert.IsTrue(order.TryBeginAuthority(null));
            Assert.IsFalse(order.TryBeginAuthority(null));
            order.StampAnchor(ref next);
            Assert.AreEqual(4u, next.authorityEpoch);
            Assert.AreEqual(0u, next.sequence);
        }

        [Test]
        public void StaleTeleportStillRelaysWithoutReplacingLatestMotion()
        {
            var order = new RigidbodyStateOrdering();
            var first = new RigidbodyStateData { sequence = 12, time = 10 };
            Assert.IsTrue(order.TryRelay(ref first));

            var stale = new RigidbodyStateData { sequence = 11, time = 9 };
            Assert.IsFalse(order.TryRelay(ref stale));
            var teleport = new RigidbodyTeleportData { sequence = 11 };
            order.StampTeleport(ref teleport);
            Assert.AreEqual(1u, teleport.authorityEpoch);
            Assert.AreEqual(2u, teleport.sequence);
            Assert.IsTrue(order.TryGetLatest(out var latest));
            Assert.AreEqual(10, latest.time);
            Assert.AreEqual(1u, latest.sequence);

            var duplicate = new RigidbodyStateData { sequence = 12 };
            Assert.IsFalse(order.TryRelay(ref duplicate));
            var next = new RigidbodyStateData { sequence = 13 };
            Assert.IsTrue(order.TryRelay(ref next));
            Assert.AreEqual(3u, next.sequence);
        }

        [Test]
        public void ZeroIsReservedForAnchorsAndSequenceWrapMaintainsOrder()
        {
            var order = new RigidbodyStateOrdering();
            var data = new RigidbodyStateData();
            Assert.IsFalse(order.TryRelay(ref data));
            data.sequence = uint.MaxValue;
            Assert.IsTrue(order.TryRelay(ref data));
            data.sequence = 1;
            Assert.IsTrue(order.TryRelay(ref data));

            Assert.IsFalse(order.TryAccept(0, 1, out _));
            Assert.IsTrue(order.TryAccept(uint.MaxValue, uint.MaxValue, out var changed));
            Assert.IsFalse(changed);
            Assert.IsTrue(order.TryAccept(uint.MaxValue, 1, out changed));
            Assert.IsFalse(changed);
            Assert.IsFalse(order.TryAccept(uint.MaxValue, 0, out _));
            Assert.IsTrue(order.TryAccept(1, 0, out changed));
            Assert.IsTrue(changed);
            Assert.IsFalse(order.TryAccept(uint.MaxValue, 2, out _));
        }

        [Test]
        public void PeerInitializationKeepsServerCacheWhileDespawnClearsIt()
        {
            var order = new RigidbodyStateOrdering();
            order.InitializeServer(null);
            Assert.IsTrue(order.TryBeginAuthority(new PlayerID(7, false)));
            var anchor = new RigidbodyStateData { time = 15 };
            order.StampAnchor(ref anchor);
            Assert.IsFalse(order.TryGetLatest(out _));
            order.CacheLatest(in anchor);

            Assert.IsTrue(order.TryAccept(2, 4, out _));
            order.ResetPeer();
            Assert.IsTrue(order.TryGetLatest(out var latest));
            Assert.AreEqual(15, latest.time);
            Assert.AreEqual(2u, latest.authorityEpoch);
            Assert.IsTrue(order.TryAccept(1, 2, out _));

            order.InitializeServer(null);
            Assert.IsFalse(order.TryGetLatest(out _));
            order.StampAnchor(ref anchor);
            Assert.AreEqual(2u, anchor.authorityEpoch);

            order.CacheLatest(in anchor);
            order.Reset();
            Assert.IsFalse(order.TryGetLatest(out _));
            order.StampAnchor(ref anchor);
            Assert.AreEqual(1u, anchor.authorityEpoch);
        }

        [Test]
        public void SenderClockRejectsLateOutliersAndResetsOnSenderChange()
        {
            var order = new RigidbodyStateOrdering();
            var sender = new PlayerID(4, false);
            Assert.AreEqual(20, order.ToServerClock(sender, 10, 20));
            Assert.AreEqual(21.01, order.ToServerClock(sender, 11, 21.5), 1e-12);
            Assert.AreEqual(22.01, order.ToServerClock(sender, 12, 24), 1e-12);
            Assert.AreEqual(22, order.ToServerClock(sender, 13, 22));
            Assert.AreEqual(30, order.ToServerClock(new PlayerID(5, false), 14, 30));
            order.ResetPeer();
            Assert.AreEqual(40, order.ToServerClock(new PlayerID(5, false), 15, 40));
        }
    }
}
