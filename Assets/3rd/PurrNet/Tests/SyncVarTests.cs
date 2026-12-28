using System.Collections.Generic;
using NUnit.Framework;

namespace PurrNet.Tests
{
    public sealed class SyncVarTests
    {
        [Test]
        public void NestedWriteFinishesFirstAndPreservesTheOuterValuePair()
        {
            var variable = new SyncVar<int>();
            var changed = new List<int>();
            var transitions = new List<(int before, int after, int current)>();
            variable.onChanged += next =>
            {
                changed.Add(next);
                if (next == 1)
                    variable.value = 2;
            };
            variable.onChangedWithOld += (before, after) =>
                transitions.Add((before, after, variable.value));

            variable.value = 1;

            Assert.AreEqual(2, variable.value);
            CollectionAssert.AreEqual(new[] { 1, 2 }, changed);
            CollectionAssert.AreEqual(new[] { (1, 2, 2), (0, 1, 2) }, transitions);
        }

        [Test]
        public void SequentialWritesReportEachDistinctTransitionInOrder()
        {
            var variable = new SyncVar<int>(3);
            var transitions = new List<(int before, int after)>();
            variable.onChangedWithOld += (before, after) => transitions.Add((before, after));

            variable.value = 4;
            variable.value = 4;
            variable.value = 3;

            CollectionAssert.AreEqual(new[] { (3, 4), (4, 3) }, transitions);
        }
    }
}
