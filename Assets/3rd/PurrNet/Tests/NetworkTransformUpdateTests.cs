using NUnit.Framework;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformUpdateTests
    {
        private GameObject _object;
        private int _update, _late, _latest, _fixed;

        [SetUp]
        public void SetUp()
        {
            _object = new GameObject("Update subscriptions");
            _update = UnityUpdate.update.count;
            _late = UnityUpdate.lateUpdate.count;
            _latest = UnityLatestUpdate.latestUpdate.count;
            _fixed = UnityLatestUpdate.fixedUpdate.count;
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_object);

        private void AssertSubscriptions(int update = 0, int late = 0, int latest = 0, int physics = 0)
        {
            Assert.AreEqual(_update + update, UnityUpdate.update.count);
            Assert.AreEqual(_late + late, UnityUpdate.lateUpdate.count);
            Assert.AreEqual(_latest + latest, UnityLatestUpdate.latestUpdate.count);
            Assert.AreEqual(_fixed + physics, UnityLatestUpdate.fixedUpdate.count);
        }

        [TestCase(30, 11, 16, 11, 16)]
        [TestCase(30, 1, 2, 1, 10)]
        [TestCase(60, 11, 16, 11, 18)]
        [TestCase(30, 9, 16, 9, 10)]
        [TestCase(30, 10, 16, 10, 10)]
        [TestCase(30, 11, 2, 11, 11)]
        [TestCase(0, 0, 0, 1, 1)]
        public void NonAdaptiveLimitsKeepTheAutomaticCapUnlessItConflictsWithTheMinimum(
            int rate, int minimum, int maximum, int expectedMin, int expectedMax)
        {
            var strategy = NetworkTransformStrategyState.Create();
            strategy.Select(AdaptiveSyncLevel.Off);
            strategy.ResolveBufferSizes(rate, minimum, out int floor, out int cap, maximum);
            Assert.AreEqual(expectedMin, floor);
            Assert.AreEqual(expectedMax, cap);

            float delta = 1f / Mathf.Max(1, rate);
            var channel = new Interpolated<float>(Mathf.Lerp, delta, 0, cap, floor);
            for (int i = 1; i <= 32; i++)
            {
                channel.Add(i);
                Assert.LessOrEqual(channel.bufferSize, cap);
                Assert.AreEqual(Mathf.Max(0, i - floor + 1), channel.Advance(delta));
            }

            channel.Reset(Mathf.Lerp, delta, 0, cap, floor);
            for (int i = 1; i <= 32; i++)
            {
                channel.Add(i);
                Assert.LessOrEqual(channel.bufferSize, cap, $"burst sample {i}");
            }
            Assert.AreEqual(32f, channel.Advance(33 * delta));

            strategy.Select(AdaptiveSyncLevel.Balanced);
            strategy.ResolveBufferSizes(rate, minimum, out floor, out cap, maximum);
            Assert.AreEqual(1, floor);
            Assert.AreEqual(2, cap);
        }

        [TestCase(1, 1)]
        [TestCase(3, 3)]
        [TestCase(5, 3)]
        public void FullBufferLeavesRoomForTheNewestSampleWithoutRewinding(int min, int max)
        {
            var channel = new Interpolated<float>(Mathf.Lerp, 1f, 0, max, min);
            for (int i = 1; i <= max; i++)
                channel.Add(i);
            Assert.AreEqual(0.5f, channel.Advance(0.5f));
            for (int i = max + 1; i <= 32; i++)
            {
                channel.Add(i);
                Assert.AreEqual(max, channel.bufferSize);
                Assert.AreEqual(0.5f, channel.Advance(0f));
            }
            channel.maxBufferSize = 1;
            Assert.AreEqual(1, channel.bufferSize);
            Assert.AreEqual(0.5f, channel.Advance(0f));
            Assert.AreEqual(32f, channel.Advance(1f));
        }

        [Test]
        public void CustomStrategySurvivesTurningAdaptiveSyncOffAndOn()
        {
            var nt = _object.AddComponent<NetworkTransform>();
            var custom = new NetworkTransformSyncStrategy();
            nt.SetSyncStrategy(custom);
            Assert.AreSame(custom, nt.activeStrategy);
            Assert.IsTrue(nt.hasSyncStrategy);

            nt.adaptiveSync = false;
            Assert.IsNull(nt.activeStrategy);
            Assert.IsFalse(nt.hasSyncStrategy);
            nt.adaptiveSyncLevel = AdaptiveSyncLevel.Aggressive;
            Assert.AreSame(custom, nt.activeStrategy);

            nt.SetSyncStrategy(null);
            var standard = nt.activeStrategy;
            Assert.IsInstanceOf<NetworkTransformDefaultStrategy>(standard);
            nt.adaptiveSyncLevel = AdaptiveSyncLevel.Conservative;
            Assert.AreNotSame(standard, nt.activeStrategy);
            nt.adaptiveSyncLevel = AdaptiveSyncLevel.Aggressive;
            Assert.AreSame(standard, nt.activeStrategy);
            Assert.AreEqual(2, nt.adaptiveSendSpacing, "unspawned transforms have no tick source");
        }

        [Test]
        public void PoolingAPlainTransformKeepsOnlyOneFrameCallback()
        {
            var nt = _object.AddComponent<NetworkTransform>();
            for (int i = 0; i < 12; i++)
            {
                AssertSubscriptions(update: 1);
                nt.enabled = false;
                AssertSubscriptions();
                nt.enabled = true;
            }

            Object.DestroyImmediate(nt);
            AssertSubscriptions();
        }

#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
        [Test]
        public void APhysicsObserverUnsubscribesBothCallbacksWhenDisabled()
        {
#if UNITY_PHYSICS_3D
            _object.AddComponent<Rigidbody>();
#else
            _object.AddComponent<Rigidbody2D>();
#endif
            _object.AddComponent<NetworkTransform>();
            AssertSubscriptions(update: 1, physics: 1);
            _object.SetActive(false);
            AssertSubscriptions();
            _object.SetActive(true);
            AssertSubscriptions(update: 1, physics: 1);
        }
#endif

#if UNITY_EDITOR
        [Test]
        public void ExistingPrefabPropertiesOverrideTheTransformDefaults()
        {
            var nt = _object.AddComponent<NetworkTransform>();
            Assert.IsTrue(nt.syncScale && nt.syncParent);
            var serialized = new UnityEditor.SerializedObject(nt);
            serialized.FindProperty("_channels.syncScale").boolValue = false;
            serialized.FindProperty("_channels.syncParent").boolValue = false;
            serialized.FindProperty("_buffer.interpolateSettings").intValue = 255;
            serialized.FindProperty("_authority.ownerAuth").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.IsFalse(nt.syncScale);
            Assert.IsFalse(nt.syncParent);
            Assert.IsFalse(nt.ownerAuth);
            serialized.Update();
            Assert.AreEqual(255, serialized.FindProperty("_buffer.interpolateSettings").intValue);
        }

        [Test]
        public void EditingTimingOnlyMovesAnActiveSubscription()
        {
            var nt = _object.AddComponent<NetworkTransform>();
            var serialized = new UnityEditor.SerializedObject(nt);
            var timing = serialized.FindProperty("_authority.interpolationTiming");
            timing.intValue = (int)InterpolationTiming.LateUpdate;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssertSubscriptions(late: 1);

            nt.enabled = false;
            serialized.Update();
            timing.intValue = (int)InterpolationTiming.LateLateUpdate;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssertSubscriptions();
            nt.enabled = true;
            AssertSubscriptions(latest: 1);
        }
#endif
    }
}
