using System;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class SyncQueueAndSetPoolTests
    {
        [Serializable]
        private sealed class Defaults
        {
            public SyncQueue<int> queue = new();
            public SyncHashSet<int> members = new();
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void TwoResetsRestoreInitialOrderAndMembershipWithoutOldListeners(bool populated, bool serialized)
        {
            var defaults = new Defaults();
            var items = populated ? new[] { 5, 2, 5 } : Array.Empty<int>();
            var members = populated ? new[] { 2, 5 } : Array.Empty<int>();
            if (serialized)
            {
                var values = "[" + string.Join(",", items) + "]";
                JsonUtility.FromJsonOverwrite("{\"queue\":{\"_serializedQueue\":{\"_values\":" + values +
                    "}},\"members\":{\"_serializedSet\":" + values + "}}", defaults);
            }
            else
            {
                foreach (var value in items)
                {
                    defaults.queue.Enqueue(value);
                    defaults.members.Add(value);
                }
            }

            var go = new GameObject("Reusable collections");
            go.SetActive(false);
            var identity = go.AddComponent<NetworkIdentity>();
            var queue = defaults.queue;
            var set = defaults.members;
            int queueEvents = 0, setEvents = 0;
            try
            {
                for (int pass = 1; pass <= 2; pass++)
                {
                    CollectionAssert.AreEqual(items, queue);
                    CollectionAssert.AreEquivalent(members, set);
                    identity.RegisterModuleInternal("queue", "queue", queue, true);
                    identity.RegisterModuleInternal("members", "members", set, true);
                    queue.OnInitializeModules();
                    set.OnInitializeModules();
                    queue.onChanged += _ => queueEvents++;
                    set.onChanged += _ => setEvents++;
                    queue.Clear();
                    queue.Enqueue(pass + 40);
                    set.Clear();
                    Assert.IsTrue(set.Add(pass + 40));
                    Assert.AreEqual(pass + 40, queue.Peek());
                    Assert.IsTrue(set.Contains(pass + 40));
                    // Serializing the live instance must not overwrite the pool defaults.
                    JsonUtility.ToJson(defaults);
                    queue.OnAfterDeserialize();
                    ((ISerializationCallbackReceiver)set).OnAfterDeserialize();
                    Assert.AreEqual(pass + 40, queue.Peek());
                    Assert.IsTrue(set.Contains(pass + 40));

                    identity.ResetIdentity();
                    CollectionAssert.AreEqual(items, queue);
                    CollectionAssert.AreEquivalent(members, set);
                    Assert.AreEqual(pass * 2, queueEvents);
                    Assert.AreEqual(pass * 2, setEvents);
                    Assert.IsEmpty(identity.modules);
                }
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
