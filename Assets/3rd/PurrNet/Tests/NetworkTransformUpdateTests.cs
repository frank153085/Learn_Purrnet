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
