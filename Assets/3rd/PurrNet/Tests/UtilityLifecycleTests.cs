using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Utils;
using UnityEngine;

namespace PurrNet.Tests
{
    public struct UtilityMathSample : IMath<UtilityMathSample>
    {
        public float scalar;
        public Vector3 point;
        public int tag;
    }

    public sealed class UtilityLifecycleTests
    {
        [Test]
        public void NestedDispatchUsesIndependentSnapshotsAndSurvivesCompaction()
        {
            var calls = new List<int>();
            var action = new PurrAction<Action>(listener => listener(), 1);
            int first = -1;
            void Reenter()
            {
                calls.Add(1);
                action.RemoveAt(first, Reenter);
                action.Add(() => calls.Add(3));
                action.Invoke();
            }
            first = action.Add(Reenter);
            action.Add(() => calls.Add(2));
            action.Invoke();
            action.CompactNow();
            action.RemoveAt(first, Reenter);
            Assert.AreEqual(2, action.count);
            action.Invoke();
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 2, 2, 3 }, calls);
        }

        [Test]
        public void ThrowingListenerCanClearAndResubscribeDuringDispatch()
        {
            var action = new PurrAction<Action>(listener => listener());
            int calls = 0;
            action.Add(() =>
            {
                action.Clear();
                action.Add(() => ++calls);
                throw new InvalidOperationException();
            });
            action.Add(() => calls += 10);
            Assert.Throws<InvalidOperationException>(() => action.Invoke());
            action.CompactNow();
            action.Invoke();
            Assert.AreEqual(1, calls);
            Assert.AreEqual(1, action.count);
        }

        [Test]
        public void ReentrantNextUpdateDoesNotStealTheRemainingCallbacks()
        {
            var calls = new List<int>();
            UnityLatestUpdate.NextUpdate().OnCompleted(() =>
            {
                calls.Add(1);
                UnityLatestUpdate.NextUpdate().OnCompleted(() => calls.Add(3));
                UnityLatestUpdate.RunNextUpdate();
            });
            UnityLatestUpdate.NextUpdate().OnCompleted(() => calls.Add(2));
            UnityLatestUpdate.RunNextUpdate();
            CollectionAssert.AreEqual(new[] { 1, 2 }, calls);
            UnityLatestUpdate.RunNextUpdate();
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, calls);
        }

        [Test]
        public void PriorityOrderIsStableAtBothIntegerLimits()
        {
            var calls = new List<int>();
            UnityLatestUpdate.ExecuteAsap(() => calls.Add(3), int.MaxValue, int.MaxValue);
            UnityLatestUpdate.ExecuteAsap(() => calls.Add(1), int.MinValue, 1);
            UnityLatestUpdate.ExecuteAsap(() => calls.Add(2), int.MinValue, 1);
            UnityLatestUpdate.ExecuteAsap(() => calls.Add(0), int.MinValue, -1);
            UnityLatestUpdate.TriggerPendingAsaps();
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3 }, calls);
        }

        [Test]
        public void HierarchyAndUtf16HashMatchKnownIdentifiers()
        {
            Assert.AreEqual(2166136261u, Hasher.Hash(string.Empty));
            Assert.AreEqual(1718488108u, Hasher.Hash("PurrNet.\u96ea\ud83d\udc3e"));
            var root = new GameObject("Root");
            try
            {
                new GameObject("B").transform.SetParent(root.transform);
                new GameObject("A").transform.SetParent(root.transform);
                const string expected = "Root1UnityEngine.Transform2B1UnityEngine.Transform0A1UnityEngine.Transform0";
                Assert.AreEqual(expected, GameObjectHasher.ComputeStringRecursive(root).ToString());
                Assert.AreEqual(2116018928u, GameObjectHasher.ComputeHashRecursive(root));
            }
            finally { UnityProxy.DestroyImmediateDirectly(root); }
        }

        private sealed class Dependency : Assembly
        {
            private readonly string _name;
            private readonly string[] _dependencies;
            public Dependency(string name, params string[] dependencies)
            {
                _name = name;
                _dependencies = dependencies;
            }
            public override AssemblyName GetName() => new AssemblyName(_name);
            public override AssemblyName[] GetReferencedAssemblies() =>
                Array.ConvertAll(_dependencies, name => new AssemblyName(name));
        }

        [Test]
        public void DependencyClosureKeepsUnresolvedNamesAndOnlyRelevantCycles()
        {
            var target = new Dependency("Target");
            var a = new Dependency("A", "B");
            var b = new Dependency("B", "A", "Target");
            var c = new Dependency("C", "D");
            var d = new Dependency("D", "C");
            var missing = new Dependency("Missing", "Absent");
            var upstream = new Dependency("Upstream", "Missing");
            var ambiguous = new Dependency("Ambiguous");
            var other = new Dependency("Ambiguous");
            var resolved = AssemblyDependencyScope.Find(
                new Assembly[] { a, b, c, d, c, missing, upstream, ambiguous, other, target }, target);
            CollectionAssert.AreEquivalent(new[] { target, a, b, missing, upstream, ambiguous, other }, resolved);
        }

        [Test]
        public void MissingOrUnmarkedIndexAllowsReflectionFallback()
        {
            var type = typeof(UtilityLifecycleTests);
            Assert.IsNull(DerivedTypeDiscovery.ReadIndex(type.Assembly, "Missing.Index"));
            Assert.IsNull(DerivedTypeDiscovery.ReadIndex(type.Assembly, type.FullName));
        }

        [Test]
        public void UnspawnedReferenceKeepsTheValueForFutureObservers()
        {
            var go = new GameObject("Link");
            try
            {
                var link = new Reference<Transform>();
                link.SetReference(go.transform);
                Assert.AreSame(go.transform, link.value);
                link.SetReference(null);
                Assert.IsNull(link.value);
#if !UNITY_6000_0_OR_NEWER
                // Unity 2022.3 already exposes instance methods that shadow the fallback.
                Assert.AreEqual(0, global::ComponentExtensions.GetComponentIndex(go.transform));
                Assert.AreSame(go.transform, global::ComponentExtensions.GetComponentAtIndex<Transform>(go, 0));
                Assert.IsNull(global::ComponentExtensions.GetComponentAtIndex<Transform>(go, -1));
                Assert.IsNull(global::ComponentExtensions.GetComponentAtIndex<Transform>(go, int.MaxValue));
#endif
            }
            finally { UnityProxy.DestroyImmediateDirectly(go); }
        }

        [Test]
        public void InjectedMathScalesVectorsAndPreservesSkippedIntegers()
        {
            IMath<UtilityMathSample> math = default(UtilityMathSample);
            var a = new UtilityMathSample { scalar = 2f, point = Vector3.right, tag = int.MinValue };
            var b = new UtilityMathSample { scalar = -1f, point = Vector3.up, tag = int.MaxValue };
            var sum = math.Add(a, b);
            Assert.AreEqual(1f, sum.scalar);
            Assert.AreEqual(new Vector3(1f, 1f, 0f), sum.point);
            Assert.AreEqual(int.MinValue, sum.tag);
            Assert.AreEqual(-Vector3.right, math.Negate(a).point);
            Assert.AreEqual(Vector3.zero, math.Scale(a, 0f).point);
            Assert.AreEqual(-4f, math.Scale(a, -2f).scalar);
            a.scalar = float.MaxValue;
            Assert.IsTrue(float.IsPositiveInfinity(math.Scale(a, 2f).scalar));
            Assert.IsTrue(float.IsNaN(math.Scale(a, float.NaN).scalar));
        }
    }
}
