using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed class AssetRegistryLifecycleTests
    {
        private readonly List<Object> _owned = new();
        private Scene _temporary;

        private T Track<T>(T value) where T : Object
        {
            _owned.Add(value);
            return value;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            for (int i = _owned.Count - 1; i >= 0; --i)
                if (_owned[i]) Object.DestroyImmediate(_owned[i]);
            _owned.Clear();
            if (_temporary.IsValid() && _temporary.isLoaded)
                yield return SceneManager.UnloadSceneAsync(_temporary);
        }

        private static List<T> Baked<T>(NetworkAssets registry, string field) =>
            (List<T>)typeof(NetworkAssets).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(registry);

        [Test]
        public void LegacyGuidsFollowTheObjectWithoutRenumberingSparseSlots()
        {
            var registry = Track(ScriptableObject.CreateInstance<NetworkAssets>());
            var linked = Track(ScriptableObject.CreateInstance<NetworkAssets>());
            registry.linkedNetworkAssets.Add(linked);
            linked.linkedNetworkAssets.Add(registry);
            var first = Track(new TextAsset("first") { name = "First" });
            var second = Track(new TextAsset("second") { name = "Second" });
            registry.assets.Add(first);
            linked.assets.Add(second);
            Baked<string>(registry, "_assetGuids").Add("a");
            Baked<string>(linked, "_assetGuids").Add("b");
            Baked<int>(registry, "_bakedIds").AddRange(new[] { 7, 9, 12 });
            Baked<Object>(registry, "_bakedAssets").AddRange(new Object[] { second, null, first });

            var restored = Track(Object.Instantiate(registry));
            Assert.AreEqual(13, restored.count);
            Assert.AreSame(second, restored.GetAsset(7));
            Assert.IsFalse(restored.TryGetAsset(9, out _));
            Assert.AreSame(first, restored.GetAsset(12));
            Assert.AreEqual(7, restored.GetIndex(second));
            Assert.IsTrue(restored.TryGetIdByPersistentId("a", out int id));
            Assert.AreEqual(12, id);
            Assert.AreSame(second, restored.GetAssetByPersistentId("b"));
        }

        [Test]
        public void TruncatedBakeRebuildsFromSourceWithoutPartialReverseMappings()
        {
            var registry = Track(ScriptableObject.CreateInstance<NetworkAssets>());
            var first = Track(new TextAsset("first") { name = "First" });
            var second = Track(new TextAsset("second") { name = "Second" });
            registry.assets.AddRange(new Object[] { first, second });
            Baked<string>(registry, "_assetGuids").AddRange(new[] { "first", "second" });
            Baked<int>(registry, "_bakedIds").Add(6);
            Baked<Object>(registry, "_bakedAssets").AddRange(new Object[] { first, second });
            var restored = Track(Object.Instantiate(registry));
            Assert.AreSame(first, restored.GetAsset(0));
            Assert.AreSame(second, restored.GetAssetByPersistentId("second"));
            Assert.AreEqual(1, restored.GetIndex(second));
            Assert.IsNull(restored.GetAsset(6));
        }

        [Test]
        public void PrefabAliasesKeepBothForwardIdsAndOneCanonicalReverseId()
        {
            var registry = Track(ScriptableObject.CreateInstance<NetworkPrefabs>());
            registry.autoGenerate = false;
            var prefab = Track(new GameObject("Player"));
            registry.prefabs.Add(default);
            registry.AddRuntimePrefab("player", prefab, true, 8);
            registry.AddRuntimePrefab("alias", prefab);
            Assert.IsTrue(registry.TryGetPrefabData(prefab, out var data));
            Assert.AreEqual(0, (int)data.prefabId);
            Assert.IsTrue(data.pooled);
            Assert.AreEqual(8, data.warmupCount);
            Assert.IsTrue(registry.TryGetPersistentId(prefab, out var canonical));
            Assert.AreEqual("player", canonical);
            Assert.IsTrue(registry.TryGetPrefabDataByPersistentId("alias", out var other));
            Assert.AreEqual(1, (int)other.prefabId);
            Assert.AreSame(prefab, other.prefab);
        }

        private GameObject RegisterAssets(NetworkAssets assets, Scene scene)
        {
            var root = Track(new GameObject("Movable registry"));
            root.SetActive(false);
            if (root.scene != scene)
                SceneManager.MoveGameObjectToScene(root, scene);
            var component = root.AddComponent<NetworkSceneAssets>();
            typeof(NetworkSceneAssets).GetField("_networkAssets", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(component, assets);
            root.SetActive(true);
            return root;
        }

        [Test]
        public void SceneRegistryDetachesFromOriginalHandleAfterTheRootMoves()
        {
            var assets = Track(ScriptableObject.CreateInstance<NetworkAssets>());
            var original = SceneManager.GetActiveScene();
            var root = RegisterAssets(assets, original);
            Assert.IsTrue(NetworkSceneAssets.TryGetEntries(original.handle, out var entries));
            Assert.Contains(assets, entries);
            _temporary = SceneManager.CreateScene("PurrNet moved asset registry");
            SceneManager.MoveGameObjectToScene(root, _temporary);
            root.SetActive(false);
            Assert.IsFalse(entries.Contains(assets));
            root.SetActive(true);
            Assert.IsTrue(NetworkSceneAssets.TryGetEntries(_temporary.handle, out var moved));
            Assert.AreEqual(1, moved.Count);
            Assert.AreSame(assets, moved[0]);
            root.SetActive(false);
            Assert.IsFalse(NetworkSceneAssets.TryGetEntries(_temporary.handle, out _));
        }

        [Test]
        public void RemovingADuplicateRegistrationPreservesTheOtherOwnersOrder()
        {
            var a = Track(ScriptableObject.CreateInstance<NetworkAssets>());
            var b = Track(ScriptableObject.CreateInstance<NetworkAssets>());
            var destination = SceneManager.GetActiveScene();
            _temporary = SceneManager.CreateScene("PurrNet duplicate asset registry");
            var first = RegisterAssets(a, _temporary);
            RegisterAssets(b, _temporary);
            var last = RegisterAssets(a, _temporary);
            Assert.IsTrue(NetworkSceneAssets.TryGetEntries(_temporary.handle, out var entries));
            CollectionAssert.AreEqual(new[] { a, b, a }, entries);

            SceneManager.MoveGameObjectToScene(last, destination);
            last.SetActive(false);
            CollectionAssert.AreEqual(new[] { a, b }, entries);

            SceneManager.MoveGameObjectToScene(last, _temporary);
            last.SetActive(true);
            first.SetActive(false);
            CollectionAssert.AreEqual(new[] { b, a }, entries);
        }

        private sealed class SparseProvider : IAsyncPrefabProvider
        {
            public PrefabData entry;
            public bool loadable;
            public readonly TaskCompletionSource<PrefabData> pending = new();
            public IEnumerable<PrefabData> allPrefabs { get { yield return entry; } }
            public bool TryGetPrefabData(int id, out PrefabData data)
            {
                data = entry;
                return (int)entry.prefabId == id;
            }
            public bool TryGetPrefabData(GameObject prefab, out PrefabData data)
            {
                data = entry;
                return entry.prefab == prefab;
            }
            public bool NeedsLoad(int id) => loadable && (int)entry.prefabId == id && !entry.prefab;
            public Task<PrefabData> LoadPrefabAsync(int id) => pending.Task;
            public void AddRuntimePrefab(string uniqueName, GameObject prefab, bool pooled = false, int warmup = 5)
                => throw new System.NotSupportedException();
            public void Refresh() { }
        }

        [UnityTest]
        public IEnumerator InFlightLoadCannotMoveToAnotherUnifiedPrefabId()
        {
            var first = new SparseProvider { entry = new PrefabData { prefabId = 3 } };
            var last = new SparseProvider { entry = new PrefabData { prefabId = 1 }, loadable = true };
            var provider = new CompositePrefabProvider();
            provider.AddProvider(first);
            provider.AddProvider(last);
            provider.Refresh();
            Assert.IsFalse(provider.TryGetPrefabData(4, out _));
            Assert.IsTrue(provider.NeedsLoad(5));
            var request = provider.LoadPrefabAsync(5);
            first.entry.prefabId = 5;
            provider.Refresh();
            last.entry.prefab = Track(new GameObject("Loaded Player"));
            last.pending.SetResult(last.entry);
            yield return null;
            Assert.IsTrue(request.IsCompleted);
            Assert.IsNull(request.GetAwaiter().GetResult().prefab);
            Assert.IsTrue(provider.TryGetPrefabData(last.entry.prefab, out var fresh));
            Assert.AreEqual(7, (int)fresh.prefabId);
            Assert.AreSame(last.entry.prefab, provider.LoadPrefabAsync(7).GetAwaiter().GetResult().prefab);
        }

        [Test]
        public void InvalidIdCannotOverwriteAPrecedingProvidersLastPrefab()
        {
            var player = Track(new GameObject("Player"));
            var invalid = Track(new GameObject("Invalid"));
            var composite = new CompositePrefabProvider();
            composite.AddProvider(new SparseProvider { entry = new PrefabData { prefabId = 4, prefab = player } });
            composite.AddProvider(new SparseProvider { entry = new PrefabData { prefabId = PrefabID.invalid, prefab = invalid } });
            composite.Refresh();
            Assert.IsTrue(composite.TryGetPrefabData(4, out var original));
            Assert.AreSame(player, original.prefab);
            Assert.IsFalse(composite.TryGetPrefabData(invalid, out _));
        }

        [Test]
        public void EmptySlotWithoutALoadRequestDoesNotStartAsyncSpawn()
        {
            var sparse = new SparseProvider { entry = new PrefabData { prefabId = 4 } };
            var composite = new CompositePrefabProvider();
            composite.AddProvider(sparse);
            composite.Refresh();
            Assert.IsFalse(composite.NeedsLoad(4));
            sparse.loadable = true;
            Assert.IsTrue(composite.NeedsLoad(4));
        }
    }
}
