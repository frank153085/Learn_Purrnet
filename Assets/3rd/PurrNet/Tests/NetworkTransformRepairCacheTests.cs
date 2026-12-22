using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformRepairCacheTests
    {
        [Test]
        public void PoolReuseCannotResendAnOldPacket()
        {
            var cache = new NTRepairCache();
            var anchor = new NTDeferredAnchor { tick = 12, entries = new List<NTUnreliableEntry>() };
            var source = new byte[] { 1, 2 };
            cache.Store(anchor.entries, anchor.tick, source);
            source[0] = 42;
            Assert.IsTrue(cache.TryGet(anchor, out var first));
            Assert.AreEqual(1, first.data[0]);

            cache.Store(anchor.entries, 13, source);
            Assert.IsFalse(cache.TryGet(anchor, out _));
            anchor.tick++;
            Assert.IsTrue(cache.TryGet(anchor, out var second));
            Assert.AreSame(first.data, second.data);
            CollectionAssert.AreEqual(source, second.segment);
        }

        [Test]
        public void ExpiryUsesSignedTickDistanceAndRecyclesOnlyExpiredBytes()
        {
            var cache = new NTRepairCache();
            var anchor = new NTDeferredAnchor { tick = 65534, entries = new List<NTUnreliableEntry>() };
            cache.Store(anchor.entries, anchor.tick, new byte[] { 1 });
            ushort limit = (ushort)(anchor.tick + NTUnreliable.MAX_BASELINE_AGE);
            cache.Expire((ushort)(limit - 1));
            Assert.IsTrue(cache.TryGet(anchor, out var first));
            cache.Expire(limit);
            Assert.IsFalse(cache.TryGet(anchor, out _));
            Assert.AreSame(first.data, cache.Copy(new byte[] { 2 }));
        }

        [Test]
        public void PrivateCopyWinsOverSharedDataAndARepairCannotBeRepeated()
        {
            var cache = new NTRepairCache();
            var anchor = new NTDeferredAnchor { tick = 2, entries = new List<NTUnreliableEntry>() };
            cache.Store(anchor.entries, anchor.tick, new byte[] { 1 });
            anchor.bytes = new byte[] { 2, 3, 0 };
            anchor.length = 2;
            Assert.IsTrue(cache.TryGet(anchor, out var packet));
            CollectionAssert.AreEqual(new byte[] { 2, 3 }, packet.segment);
            anchor.repaired = true;
            Assert.IsFalse(cache.TryGet(anchor, out _));
            cache.Clear();
            anchor.bytes = null;
            anchor.repaired = false;
            Assert.IsFalse(cache.TryGet(anchor, out _));
        }
    }
}
