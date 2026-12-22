using NUnit.Framework;
using PurrNet.Modules;

namespace PurrNet.Tests
{
    public sealed class NTPeerSlotIndexTests
    {
        [Test]
        public void DirectAndDictionarySlotsBelongOnlyToTheCurrentPass()
        {
            var slots = new NTPeerSlotIndex();
            var direct = new PlayerID(4095UL, false);
            var fallback = new PlayerID(4096UL, false);
            slots.BeginPass();
            slots.Add(direct);
            slots.Add(fallback);
            Assert.IsTrue(slots.TryGetSlot(direct, out var slot));
            Assert.AreEqual(0, slot);
            Assert.IsTrue(slots.TryGetSlot(fallback, out slot));
            Assert.AreEqual(1, slot);

            slots.BeginPass();
            Assert.IsFalse(slots.TryGetSlot(direct, out _));
            Assert.IsFalse(slots.TryGetSlot(fallback, out _));
            slots.Add(fallback);
            slots.Add(direct);
            Assert.AreEqual(0, slots[fallback]);
            Assert.IsTrue(slots.TryGetSlot(direct, out slot));
            Assert.AreEqual(1, slot);
        }
    }
}
