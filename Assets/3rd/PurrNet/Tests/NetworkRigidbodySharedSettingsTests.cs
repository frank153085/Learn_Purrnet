#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
using System;
using System.Collections;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class NetworkRigidbodySharedSettingsTests
    {
        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private HierarchyV2 _hierarchy;
        private SceneID _scene;
        private PlayerID _player;
        private bool _background;

        [UnitySetUp]
        public IEnumerator StartServer()
        {
            _background = Application.runInBackground;
            var server = new GameObject("Rigidbody settings server");
            server.SetActive(false);
            var transport = server.AddComponent<LocalTransport>();
            _manager = server.AddComponent<NetworkManager>();
            _manager.startServerFlags = _manager.startClientFlags = StartFlags.None;
            _manager.transport = transport;
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;
            _manager.SetNetworkRules(_rules);
            _manager.SetPrefabProvider(_prefabs);
            server.SetActive(true);
            _manager.StartServer();
            yield return null;

            Assert.IsTrue(_manager.TryGetSceneID(server.scene, out _scene));
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(_scene, out _hierarchy));
            _player = _manager.GetModule<PlayersManager>(true).CreateBot();
            var scenes = _manager.GetModule<ScenePlayersModule>(true);
            scenes.AddPlayerToScene(_player, _scene);
            Assert.IsTrue(scenes.IsPlayerLoadedInScene(_player, _scene));
        }

        [UnityTearDown]
        public IEnumerator StopServer()
        {
            try
            {
                if (_manager && _manager.isServer)
                    _manager.StopServer();
                yield return null;
            }
            finally
            {
                if (_prefabs) NetworkPoolManager.RemovePool(_prefabs);
                if (_manager) Object.Destroy(_manager.gameObject);
                Object.Destroy(_rules);
                Object.Destroy(_prefabs);
                Application.runInBackground = _background;
            }
            yield return null;
        }

        private T Spawn<T>(GameObject go, Type physicsBody, ulong id) where T : NetworkRigidbodyBase
        {
            go.SetActive(false);
            go.AddComponent(physicsBody);
            var body = go.AddComponent<T>();
            body.SetID(new NetworkID(id));
            body.SetIdentity(_manager, _hierarchy, _scene, true, false);
            body.TriggerEarlySpawnEvent(true);
            body.TriggerSpawnEvent(true);
            Assert.IsTrue(body.isController);
            return body;
        }

        private static void Despawn(GameObject go)
        {
            if (go.TryGetComponent<NetworkRigidbodyBase>(out var body) && body.isSpawned)
            {
                body.TriggerDespawnEvent(true);
                body.ResetIdentity();
            }
            Object.DestroyImmediate(go);
        }

        private interface IReleaseCounter
        {
            int releases { get; }
        }

        private void VerifyIsolation<T, TSettings>(Type physicsBody, Action<T, TSettings> assign,
            Func<T, Object> asset, Func<T, IReleaseCounter> instance)
            where T : NetworkRigidbodyBase where TSettings : ScriptableObject
        {
            var first = new GameObject("Changing controller");
            var second = new GameObject("Unchanged controller");
            var shared = ScriptableObject.CreateInstance<TSettings>();
            var replacement = ScriptableObject.CreateInstance<TSettings>();
            try
            {
                var changing = Spawn<T>(first, physicsBody, 7401);
                var stable = Spawn<T>(second, physicsBody, 7402);
                assign(changing, shared);
                assign(stable, shared);
                var original = instance(changing);
                var independent = instance(stable);
                Assert.AreNotSame(original, independent);
                stable.rotationCorrection = RigidbodyRotationCorrection.Torque;
                stable.useParentFramePositionError = false;
                stable.ForceSyncFor();

                void CheckPeer()
                {
                    Assert.AreSame(shared, asset(stable));
                    Assert.AreSame(independent, instance(stable));
                    Assert.AreEqual(0, independent.releases);
                    Assert.IsTrue(stable.isController);
                    Assert.IsNull(stable.owner);
                    Assert.IsTrue(stable.isInForceSyncWindow);
                    Assert.AreEqual(RigidbodyRotationCorrection.Torque, stable.rotationCorrection);
                    Assert.IsFalse(stable.useParentFramePositionError);
                }

                changing.GiveOwnership(_player, propagateToChildren: false);
                Assert.AreEqual(_player, changing.owner);
                Assert.IsFalse(changing.isController);
                var afterHandoff = instance(changing);
                Assert.AreNotSame(original, afterHandoff);
                Assert.AreEqual(1, original.releases);
                CheckPeer();

                changing.rotationCorrection = RigidbodyRotationCorrection.Kinematic;
                changing.useParentFramePositionError = true;
                assign(changing, replacement);
                var switched = instance(changing);
                Assert.AreEqual(1, afterHandoff.releases);
                Assert.AreNotSame(afterHandoff, switched);
                CheckPeer();

                changing.RemoveOwnership(false);
                Assert.IsTrue(changing.isController);
                Assert.AreSame(replacement, asset(changing));
                Assert.AreNotSame(switched, instance(changing));
                Assert.AreEqual(1, switched.releases);
                CheckPeer();
            }
            finally
            {
                Despawn(first);
                Despawn(second);
                Object.DestroyImmediate(shared);
                Object.DestroyImmediate(replacement);
            }
        }

#if UNITY_PHYSICS_3D
        private sealed class Settings3D : NetworkRigidbodySettings
        {
            public override NetworkRigidbodySettingsInstance Create(NetworkRigidbody body) => new Instance3D();
        }

        private sealed class Instance3D : NetworkRigidbodySettingsInstance, IReleaseCounter
        {
            public int releases { get; private set; }
            public override void OnDespawned() => ++releases;
        }

        [Test]
        public void Shared3DSettings_ChangingOwnershipAndStrategyLeavesPeerUntouched() =>
            VerifyIsolation<NetworkRigidbody, Settings3D>(typeof(Rigidbody),
                (body, settings) => body.settingsOverride = settings,
                body => body.settingsOverride, body => (Instance3D)body.settingsInstance);
#endif

#if UNITY_PHYSICS_2D
        private sealed class Settings2D : NetworkRigidbody2DSettings
        {
            public override NetworkRigidbody2DSettingsInstance Create(NetworkRigidbody2D body) => new Instance2D();
        }

        private sealed class Instance2D : NetworkRigidbody2DSettingsInstance, IReleaseCounter
        {
            public int releases { get; private set; }
            public override void OnDespawned() => ++releases;
        }

        [Test]
        public void Shared2DSettings_ChangingOwnershipAndStrategyLeavesPeerUntouched() =>
            VerifyIsolation<NetworkRigidbody2D, Settings2D>(typeof(Rigidbody2D),
                (body, settings) => body.settingsOverride = settings,
                body => body.settingsOverride, body => (Instance2D)body.settingsInstance);
#endif
    }
}
#endif
