using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class HierarchyScenePrototypeTests
    {
        private Scene _scene;
        private SceneID _id;
        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private HierarchyV2 _hierarchy;
        private bool _runInBackground;

        [UnitySetUp]
        public IEnumerator CreateScene()
        {
            _hierarchy = null;
            ushort id = 60000;
            while (NetworkPoolManager.TryGetScenePool(new SceneID(id), out _))
                id--;
            _id = new SceneID(id);
            _runInBackground = Application.runInBackground;

            var host = new GameObject("Scene test manager");
            host.SetActive(false);
            var transport = host.AddComponent<LocalTransport>();
            _manager = host.AddComponent<NetworkManager>();
            _manager.startServerFlags = _manager.startClientFlags = StartFlags.None;
            _manager.transport = transport;
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;
            _manager.SetNetworkRules(_rules);
            _manager.SetPrefabProvider(_prefabs);
            host.SetActive(true);
            _manager.StartServer();
            yield return null;
            Assert.IsTrue(_manager.isServer);
            _scene = SceneManager.CreateScene("Hierarchy scene prototypes " + _id);
        }

        [UnityTearDown]
        public IEnumerator UnloadScene()
        {
            try
            {
                _hierarchy?.Cleanup();
                if (_manager && _manager.isServer)
                    _manager.StopServer();
                yield return null;
            }
            finally
            {
                // The scene and the test's prefab provider own separate entries in the static pool manager.
                NetworkPoolManager.RemovePool(_id);
                if (_prefabs)
                    NetworkPoolManager.RemovePool(_prefabs);
                if (_manager)
                    Object.Destroy(_manager.gameObject);
                Object.Destroy(_rules);
                Object.Destroy(_prefabs);
                Application.runInBackground = _runInBackground;
            }

            if (_scene.IsValid() && _scene.isLoaded)
                yield return SceneManager.UnloadSceneAsync(_scene);
            yield return null;
        }

        private GameObject Place(string name, Transform parent = null)
        {
            var go = new GameObject(name);
            SceneManager.MoveGameObjectToScene(go, _scene);
            go.transform.SetParent(parent, false);
            return go;
        }

        private void CreateHierarchy(bool asServer)
        {
            _hierarchy = new HierarchyV2(_manager, _id, _scene, _manager.scenePlayersModule,
                _manager.playerModule, asServer);
        }

        [UnityTest]
        public IEnumerator ServerRegistersChildrenOnceAndSkipsOptedOutRoots()
        {
            var root = Place("Root").AddComponent<NetworkIdentity>();
            var child = Place("Child", root.transform).AddComponent<NetworkIdentity>();
            var skipped = Place("Skipped").AddComponent<NetworkIdentity>();
            skipped.skipSceneAutoSpawning = true;
            var calls = new List<GameObject>();
            void Capture(GameObject instance, bool isSceneObject)
            {
                if (isSceneObject && instance.scene == _scene)
                    calls.Add(instance);
            }

            HierarchyV2.onPreSpawn += Capture;
            try
            {
                CreateHierarchy(true);
            }
            finally
            {
                HierarchyV2.onPreSpawn -= Capture;
            }

            CollectionAssert.AreEqual(new[] { root.gameObject }, calls);
            CollectionAssert.AreEqual(new[] { root, child }, _hierarchy.spawnedIdentities);
            Assert.IsTrue(root.isSceneObject && child.isSceneObject);
            Assert.AreNotEqual(root.id, child.id);
            Assert.IsTrue(_hierarchy.TryGetIdentity(child.id.Value, out var registered));
            Assert.AreSame(child, registered);
            Assert.IsFalse(skipped.isSpawned);
            Assert.IsFalse(skipped.isSetup);
            yield break;
        }

        [UnityTest]
        public IEnumerator CleanupRestoresOriginalParentAndPoseOnlyOnce()
        {
            var parent = Place("Non-networked parent").transform;
            Place("Before", parent);
            var root = Place("Root", parent).AddComponent<NetworkIdentity>();
            var tr = root.transform;
            var position = new Vector3(3f, 2f, 1f);
            tr.localPosition = position;
            tr.localScale = Vector3.one * 2f;
            CreateHierarchy(true);

            tr.localPosition = Vector3.zero;
            tr.localScale = Vector3.one;
            Assert.IsTrue(_hierarchy.Cleanup());
            Assert.IsFalse(root.isSpawned);
            Assert.AreSame(parent, tr.parent);
            Assert.AreEqual(1, tr.GetSiblingIndex());
            Assert.AreEqual(position, tr.localPosition);
            Assert.AreEqual(Vector3.one * 2f, tr.localScale);
            Assert.IsTrue(root.gameObject.activeSelf);

            tr.localPosition = Vector3.up;
            Assert.IsTrue(_hierarchy.Cleanup());
            Assert.AreEqual(Vector3.up, tr.localPosition);
            yield break;
        }

        [UnityTest]
        public IEnumerator ReparentedChildRetiresWithNewParentAndReturnsToOriginalSlotOnCleanup()
        {
            var original = Place("Original").AddComponent<NetworkIdentity>();
            var slot = Place("Slot", original.transform).transform;
            var child = Place("Child", slot).AddComponent<NetworkIdentity>();
            var target = Place("Target").AddComponent<NetworkIdentity>();
            CreateHierarchy(true);
            var childId = child.id.Value;
            var removed = new List<NetworkIdentity>();
            _hierarchy.onIdentityRemoved += identity => removed.Add(identity);

            child.transform.SetParent(target.transform, false);
            _hierarchy.OnParentChanged(child, target.transform, false);
            _hierarchy.Despawn(original.gameObject, true, true);

            CollectionAssert.AreEqual(new[] { original }, removed);
            Assert.IsTrue(_hierarchy.TryGetIdentity(childId, out var stillLive));
            Assert.AreSame(child, stillLive);
            Assert.AreSame(target, child.parent);
            Assert.IsFalse(child.isInPool);

            _hierarchy.Despawn(target.gameObject, true, true);
            CollectionAssert.AreEqual(new[] { original, target, child }, removed);
            Assert.IsFalse(_hierarchy.TryGetIdentity(childId, out _));
            Assert.IsTrue(NetworkPoolManager.TryGetScenePool(_id, out var pool));
            Assert.AreEqual(2, pool.GetPooledCount(original.scopedPrefabId));
            Assert.AreEqual(1, pool.GetPooledCount(target.scopedPrefabId));

            Assert.IsTrue(_hierarchy.Cleanup());
            Assert.AreSame(slot, child.transform.parent);
            Assert.AreSame(original, child.parent);
            CollectionAssert.AreEqual(new[] { child }, original.directChildren);
            Assert.IsEmpty(target.directChildren);
            Assert.AreEqual(0, pool.GetPooledCount(original.scopedPrefabId));
            Assert.AreEqual(0, pool.GetPooledCount(target.scopedPrefabId));
            CollectionAssert.AreEqual(new[] { original, target, child }, removed);
            yield break;
        }

        [UnityTest]
        public IEnumerator SceneShutdownEvictsScopedPrototypeAndPreservesSameIndexGlobalPiece()
        {
            CreateHierarchy(true);
            var scopedId = new PrefabID(73, _id);
            var global = NetworkPoolManager.GetPool(_manager);
            var prefab = Place("Pool template");
            prefab.SetActive(false);
            prefab.AddComponent<NetworkIdentity>();
            Assert.IsTrue(NetworkPoolManager.TryGetScenePool(_id, out var scoped));
            scoped.Warmup(new PrefabData { prefab = prefab, prefabId = scopedId, pooled = true });
            NetworkManager.SetupPrefabInfo(prefab, 73, true);
            global.PutBackInPool(prefab);
            Assert.AreEqual(1, scoped.GetPooledCount(scopedId));
            Assert.IsTrue(HierarchyPool.HasPrototype(scopedId));
            Assert.AreEqual(1, global.GetPooledCount(73));

            // The factory disables the hierarchy as part of unloading a tracked scene.
            _hierarchy.Enable();
            _hierarchy.Disable();
            Assert.IsFalse(NetworkPoolManager.TryGetScenePool(_id, out _));
            Assert.IsFalse(HierarchyPool.HasPrototype(scopedId));
            Assert.AreEqual(0, scoped.GetPooledCount(scopedId));
            yield return SceneManager.UnloadSceneAsync(_scene);

            Assert.IsFalse(_scene.isLoaded);
            Assert.AreEqual(1, global.GetPooledCount(73));
            using var prototype = HierarchyPool.GetFullPrototype(prefab.transform, null, true);
            Assert.IsTrue(HierarchyPool.TryBuildPrototype(new PoolPair(null, global), prototype, null,
                out var reused, out _));
            Assert.AreSame(prefab, reused);
            Assert.AreEqual(0, global.GetPooledCount(73));
        }

        [UnityTest]
        public IEnumerator ClientRestoresUnclaimedScenePiecesAfterReconciliation()
        {
            var root = Place("Client scene object").AddComponent<NetworkIdentity>();
            root.transform.position = Vector3.right;
            CreateHierarchy(false);

            Assert.IsFalse(root.isSpawned);
            Assert.IsTrue(root.isSceneObject);
            Assert.IsTrue(root.gameObject.activeSelf);
            var reconcile = (Action<PlayerID, SceneSpawnReconcilePacket, bool>)Delegate.CreateDelegate(
                typeof(Action<PlayerID, SceneSpawnReconcilePacket, bool>), _hierarchy, "OnSceneSpawnReconcilePacket");
            reconcile(default, new SceneSpawnReconcilePacket { sceneId = default }, false);
            Assert.IsTrue(root.gameObject.activeSelf);
            reconcile(default, new SceneSpawnReconcilePacket { sceneId = _id }, false);
            Assert.IsFalse(root.gameObject.activeSelf);

            Assert.IsTrue(_hierarchy.Cleanup());
            Assert.IsTrue(root.gameObject.activeSelf);
            Assert.IsNull(root.transform.parent);
            Assert.AreEqual(_scene, root.gameObject.scene);
            Assert.AreEqual(Vector3.right, root.transform.position);
            yield break;
        }
    }
}
