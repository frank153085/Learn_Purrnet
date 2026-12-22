using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed class HierarchyAsyncShapeTests
    {
        private GameObject _prefab;
        private GameObject _instance;
        private AsyncNetworkShapeValidator _validator;
        private readonly List<NetworkIdentity> _identities = new();

        private static GameObject CreateHierarchy(string name)
        {
            var root = new GameObject(name);
            root.SetActive(false);
            root.AddComponent<NetworkIdentity>();
            var node = new GameObject("Node");
            node.transform.SetParent(root.transform);
            node.AddComponent<NetworkIdentity>();
            node.AddComponent<NetworkTransform>();
            new GameObject("Sibling").transform.SetParent(root.transform);
            return root;
        }

        [SetUp]
        public void SetUp()
        {
            _prefab = CreateHierarchy("Prefab");
            _instance = CreateHierarchy("Prefab(Clone)");
            _validator = new AsyncNetworkShapeValidator();
        }

        [TearDown]
        public void TearDown()
        {
            _identities.Clear();
            Object.DestroyImmediate(_instance);
            Object.DestroyImmediate(_prefab);
        }

        private bool Validate()
        {
            _instance.GetComponentsInChildren(true, _identities);
            return _validator.Validate(_prefab, _instance, _identities);
        }

        [Test]
        public void CachedLayoutIgnoresRootNameAndIncludesInactiveChildren()
        {
            Assert.IsTrue(Validate());
            Assert.AreEqual(3, _identities.Count);
            _prefab.transform.GetChild(0).name = "Changed after capture";
            Assert.IsTrue(Validate());
            _validator.ClearPrefabCache();
            LogAssert.Expect(LogType.Error, new Regex("component 1 changed type, component order"));
            Assert.IsFalse(Validate());
        }

        [TestCase("name")]
        [TestCase("path")]
        [TestCase("count")]
        public void ChangesRejectEveryInstanceButLogOnlyOncePerPrefab(string change)
        {
            var child = _instance.transform.GetChild(0);
            switch (change)
            {
                case "name": child.name = "Renamed"; break;
                case "path": child.SetAsLastSibling(); break;
                case "count": Object.DestroyImmediate(child.GetComponent<NetworkTransform>()); break;
            }

            LogAssert.Expect(LogType.Error, new Regex(@"^\[HierarchyV2\] .*hierarchy changed"));
            Assert.IsFalse(Validate());
            _validator.ClearPrefabCache();
            Assert.IsFalse(Validate());
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void AComponentOrderChangeOnTheSameObjectIsRejected()
        {
            _instance.GetComponentsInChildren(true, _identities);
            (_identities[1], _identities[2]) = (_identities[2], _identities[1]);
            LogAssert.Expect(LogType.Error, new Regex("component 1 changed type, component order"));
            Assert.IsFalse(_validator.Validate(_prefab, _instance, _identities));
        }
    }
}
