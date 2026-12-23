#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
using NUnit.Framework;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class RigidbodyCorrectionSettingsTests
    {
#if UNITY_PHYSICS_3D
        private sealed class Body3D : NetworkRigidbody
        {
            public void Ensure() => EnsureSettingsInstance();
            public void InvokeDespawn() => OnDespawned();
        }

        private sealed class Settings3D : NetworkRigidbodySettings
        {
            public int creations;

            public override NetworkRigidbodySettingsInstance Create(NetworkRigidbody body)
            {
                creations++;
                return new Instance3D();
            }
        }

        private sealed class Instance3D : NetworkRigidbodySettingsInstance
        {
            public int releases;
            public override void OnDespawned() => releases++;
        }

        [Test]
        public void SharedAssetKeepsSeparateInstancesAcrossOwnerChangesAndDespawn()
        {
            var first = new GameObject("First body");
            var second = new GameObject("Second body");
            var asset = ScriptableObject.CreateInstance<Settings3D>();
            try
            {
                first.SetActive(false);
                second.SetActive(false);
                first.AddComponent<Rigidbody>();
                second.AddComponent<Rigidbody>();
                var body = first.AddComponent<Body3D>();
                var other = second.AddComponent<NetworkRigidbody>();
                body.settingsOverride = other.settingsOverride = asset;
                var initial = (Instance3D)body.settingsInstance;
                var independent = (Instance3D)other.settingsInstance;
                Assert.AreNotSame(initial, independent);
                body.settingsOverride = asset;
                body.Ensure();
                Assert.AreEqual(2, asset.creations);

                body.TriggerOnOwnerChanged(null, new PlayerID(1, false), true, false);
                var replacement = (Instance3D)body.settingsInstance;
                Assert.AreNotSame(initial, replacement);
                Assert.AreEqual(1, initial.releases);
                Assert.AreEqual(3, asset.creations);

                body.InvokeDespawn();
                body.InvokeDespawn();
                Assert.AreEqual(1, replacement.releases);
                Assert.IsNull(body.settingsInstance);
                Assert.AreSame(asset, body.settingsOverride);
                body.Ensure();
                Assert.AreEqual(4, asset.creations);
                Assert.AreNotSame(replacement, body.settingsInstance);
                Assert.AreSame(independent, other.settingsInstance);
                Assert.AreEqual(0, independent.releases);

                body.settingsOverride = other.settingsOverride = null;
                Assert.AreEqual(1, independent.releases);
            }
            finally
            {
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
                Object.DestroyImmediate(asset);
            }
        }
#endif

#if UNITY_PHYSICS_2D
        private sealed class Settings2D : NetworkRigidbody2DSettings
        {
            public override NetworkRigidbody2DSettingsInstance Create(NetworkRigidbody2D body) =>
                new Instance2D { body = body };
        }

        private sealed class Instance2D : NetworkRigidbody2DSettingsInstance
        {
            public NetworkRigidbody2D body;
            public int releases;
            public NetworkRigidbody2DSettings assetAtRelease;
            public NetworkRigidbody2DSettingsInstance instanceAtRelease;

            public override void OnDespawned()
            {
                releases++;
                assetAtRelease = body.settingsOverride;
                instanceAtRelease = body.settingsInstance;
            }
        }

        [Test]
        public void Replacing2DOverrideExposesNewAssetAndOldInstanceDuringRelease()
        {
            var go = new GameObject("2D body");
            var original = ScriptableObject.CreateInstance<Settings2D>();
            var next = ScriptableObject.CreateInstance<Settings2D>();
            try
            {
                go.SetActive(false);
                go.AddComponent<Rigidbody2D>();
                var body = go.AddComponent<NetworkRigidbody2D>();
                body.settingsOverride = original;
                var first = (Instance2D)body.settingsInstance;
                body.settingsOverride = next;
                var second = (Instance2D)body.settingsInstance;
                Assert.AreEqual(1, first.releases);
                Assert.AreSame(next, first.assetAtRelease);
                Assert.AreSame(first, first.instanceAtRelease);
                Assert.AreNotSame(first, second);

                body.settingsOverride = null;
                Assert.AreEqual(1, second.releases);
                Assert.IsNull(second.assetAtRelease);
                Assert.AreSame(second, second.instanceAtRelease);
                Assert.IsNull(body.settingsInstance);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(original);
                Object.DestroyImmediate(next);
            }
        }
#endif
    }
}
#endif
