using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class NetworkAssetsIndexTests
    {
        private readonly List<Object> _created = new();
        private NetworkAssets _registry;

        [SetUp]
        public void SetUp() => _registry = Track(ScriptableObject.CreateInstance<NetworkAssets>());

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
                Object.DestroyImmediate(_created[i]);
            _created.Clear();
        }

        private T Track<T>(T obj) where T : Object
        {
            _created.Add(obj);
            return obj;
        }

        private TextAsset Asset(string name) => Track(new TextAsset(name) { name = name });

        // Seed only serialized input that would normally come from the editor's asset bake.
        private static List<T> SerializedList<T>(NetworkAssets registry, string name)
        {
            var field = typeof(NetworkAssets).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
            return (List<T>)field.GetValue(registry);
        }

        private static void Register(NetworkAssets registry, Object asset, string guid)
        {
            registry.assets.Add(asset);
            SerializedList<string>(registry, "_assetGuids").Add(guid);
        }

        [Test]
        public void RefreshFollowsLinksOnceAndUpdatesPreviouslyObtainedViews()
        {
            var linked = Track(ScriptableObject.CreateInstance<NetworkAssets>());
            _registry.linkedNetworkAssets.Add(linked);
            linked.linkedNetworkAssets.Add(_registry);
            var first = Asset("First");
            var shared = Asset("Shared");
            var last = Asset("Last");
            Register(_registry, first, "first");
            Register(_registry, shared, "shared");
            Register(linked, shared, "other");
            Register(linked, last, "last");

            var byIndex = _registry.IndexToAsset;
            var byGuid = _registry.PersistentIdToAsset;
            _registry.Refresh();
            Assert.AreEqual(3, _registry.count);
            Assert.AreSame(first, byIndex[0]);
            Assert.AreSame(shared, byIndex[1]);
            Assert.AreSame(last, byIndex[2]);
            Assert.IsFalse(byGuid.ContainsKey("other"));
            Assert.AreSame(last, byGuid["last"]);

            _registry.linkedNetworkAssets.Clear();
            _registry.Refresh();
            Assert.AreEqual(2, byIndex.Count);
            Assert.IsFalse(byIndex.ContainsKey(2));
            Assert.IsFalse(byGuid.ContainsKey("last"));
            Assert.IsFalse(_registry.TryGetIndex(last, out _));
            Assert.IsFalse(_registry.TryGetPersistentId(last, out _));
            Assert.IsFalse(_registry.TryGetPersistentId(2, out _));
            Assert.IsFalse(_registry.TryGetIdByPersistentId("last", out _));
        }

        [Test]
        public void DuplicatePersistentIdKeepsFirstAssetAndBothReverseMappings()
        {
            var first = Asset("First");
            var second = Asset("Second");
            Register(_registry, first, "same");
            Register(_registry, second, "same");
            _registry.Refresh();

            Check(_registry);
            Check(Track(Object.Instantiate(_registry)));

            void Check(NetworkAssets registry)
            {
                Assert.AreEqual(2, registry.count);
                Assert.AreSame(first, registry.GetAssetByPersistentId("same"));
                Assert.IsTrue(registry.TryGetIdByPersistentId("same", out int id));
                Assert.AreEqual(0, id);
                Assert.AreEqual(1, registry.GetIndex(second));
                Assert.IsTrue(registry.TryGetPersistentId(second, out string byObject));
                Assert.AreEqual("same", byObject);
                Assert.IsTrue(registry.TryGetPersistentId(1, out string byIndex));
                Assert.AreEqual("same", byIndex);
            }
        }

        [Test]
        public void OnEnablePreservesSparseBakedIdsAndCountsThroughTheHighestId()
        {
            var asset = Asset("Sparse");
            Register(_registry, asset, "sparse");
            _registry.Refresh();
            SerializedList<int>(_registry, "_bakedIds")[0] = 7;

            var loaded = Track(Object.Instantiate(_registry));
            Assert.AreEqual(8, loaded.count);
            Assert.AreEqual(1, loaded.IndexToAsset.Count);
            Assert.IsNull(loaded.GetAsset(0));
            Assert.AreSame(asset, loaded.GetAsset(7));
            Assert.AreEqual(7, loaded.GetIndex(asset));
            Assert.IsTrue(loaded.TryGetIdByPersistentId("sparse", out int id));
            Assert.AreEqual(7, id);
        }

        [Test]
        public void OnEnableRebuildsWhenTheBakeLacksPersistentIds()
        {
            var asset = Asset("Legacy");
            Register(_registry, asset, "legacy");
            _registry.Refresh();
            SerializedList<string>(_registry, "_bakedPersistentIds").Clear();

            var loaded = Track(Object.Instantiate(_registry));
            Assert.IsTrue(loaded.TryGetAssetByPersistentId("legacy", out var resolved));
            Assert.AreSame(asset, resolved);
        }

        [Test]
        public void RefreshInvalidatesCachedAliasesAndRearmsTheAmbiguousNameWarning()
        {
            var first = Asset("Shared");
            var alias = Asset("Shared");
            var second = Asset("Shared");
            Register(_registry, first, "first");
            _registry.Refresh();
            Assert.IsTrue(_registry.TryGetCanonical(alias, out var canonical));
            Assert.AreSame(first, canonical);
            Assert.IsTrue(_registry.TryGetPersistentId(alias, out string guid));
            Assert.AreEqual("first", guid);

            Register(_registry, second, "second");
            var warning = new Regex("^NetworkAssets: cannot resolve duplicate managed instance of 'Shared'");
            for (int pass = 0; pass < 2; pass++)
            {
                _registry.Refresh();
                Assert.AreEqual(0, _registry.GetIndex(first));
                Assert.AreEqual(1, _registry.GetIndex(second));
                LogAssert.Expect(LogType.Warning, warning);
                Assert.IsFalse(_registry.TryGetIndex(alias, out int id));
                Assert.AreEqual(-1, id);
                Assert.IsFalse(_registry.TryGetPersistentId(alias, out _));
                Assert.IsFalse(_registry.TryGetIndex(Asset("Shared"), out _));
                LogAssert.NoUnexpectedReceived();
            }
        }

        [Test]
        public void MissingAssetProbeIsSilentAndGetIndexWarnsOncePerObjectUntilRefresh()
        {
            var missing = Asset("Missing");
            var another = Asset("Missing");
            var warning = new Regex("^NetworkAssets: could not resolve 'Missing'");
            Assert.IsFalse(_registry.TryGetIndex(missing, out _));
            LogAssert.NoUnexpectedReceived();
            LogAssert.Expect(LogType.Warning, warning);
            Assert.AreEqual(-1, _registry.GetIndex(missing));
            Assert.AreEqual(-1, _registry.GetIndex(missing));
            LogAssert.NoUnexpectedReceived();
            LogAssert.Expect(LogType.Warning, warning);
            Assert.AreEqual(-1, _registry.GetIndex(another));
            _registry.Refresh();
            LogAssert.Expect(LogType.Warning, warning);
            Assert.AreEqual(-1, _registry.GetIndex(missing));
            LogAssert.NoUnexpectedReceived();
        }
    }
}
