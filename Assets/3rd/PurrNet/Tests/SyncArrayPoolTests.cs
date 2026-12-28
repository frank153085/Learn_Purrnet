using System;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class SyncArrayPoolTests
    {
        [Serializable]
        private sealed class Defaults
        {
            public SyncArray<int> items = new();
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void TwoResetsRestoreLengthContentsAndListeners(bool populated, bool serialized)
        {
            var defaults = new Defaults();
            var expected = populated ? new[] { 9, 1, 3 } : Array.Empty<int>();
            if (serialized)
            {
                JsonUtility.FromJsonOverwrite("{\"items\":{\"_length\":" + expected.Length +
                    ",\"_serializedItems\":[" + string.Join(",", expected) + "]}}", defaults);
            }
            else
            {
                defaults.items.Length = expected.Length;
                for (int i = 0; i < expected.Length; i++)
                    defaults.items[i] = expected[i];
            }

            var go = new GameObject("Array reuse");
            go.SetActive(false);
            var identity = go.AddComponent<NetworkIdentity>();
            var a = defaults.items;
            int events = 0;
            try
            {
                for (int round = 1; round <= 2; round++)
                {
                    identity.RegisterModuleInternal("items", "items", a, true);
                    a.OnInitializeModules();
                    CollectionAssert.AreEqual(expected, a.ToArray());
                    a.onChanged += _ => ++events;
                    a.Length = 1;
                    a[0] = 42;
                    a.Clear();
                    JsonUtility.ToJson(defaults);
                    identity.ResetIdentity();
                    Assert.AreEqual(round * 3, events);
                    Assert.AreEqual(expected.Length, a.Length);
                    CollectionAssert.AreEqual(expected, a.ToArray());
                }
            }
            finally { Object.DestroyImmediate(go); }
        }
    }
}
