#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;
using Stats = PurrNet.Profiler.Statistics;

namespace PurrNet.Tests
{
    public sealed partial class NetworkManagerHostSmokeTests
    {
        [UnityTest]
        public IEnumerator QueueDispatchFollowsLocalOrderAcrossNestedDequeueClearAndEnqueue()
        {
            var queue = new SyncQueue<int>();
            var observed = new List<(SyncQueueOperation operation, int item, int count)>();
            queue.onChanged += change =>
            {
                observed.Add((change.operation, change.value, queue.Count));
                if (change.operation == SyncQueueOperation.Enqueued)
                {
                    if (change.value == 42) queue.Dequeue();
                    if (change.value == 17) queue.Clear();
                    if (change.value == 8) queue.Enqueue(9);
                }
                else if (change.operation == SyncQueueOperation.Cleared)
                    queue.Enqueue(8);
                else if (change.value == 8)
                    queue.Enqueue(35);
            };

            yield return VerifyImmediateDispatch(queue, () =>
            {
                queue.Enqueue(42);
                Assert.AreEqual(0, queue.Count);
                queue.Enqueue(17);
                CollectionAssert.AreEqual(new[] { 8, 9 }, queue);
                queue.Enqueue(100);
                Assert.AreEqual(8, queue.Dequeue());
                CollectionAssert.AreEqual(new[] { 9, 100, 35 }, queue);
            }, "SendEnqueueToAll 42", "SendDequeueToAll", "SendEnqueueToAll 17", "SendClearToAll",
                "SendEnqueueToAll 8", "SendEnqueueToAll 9", "SendEnqueueToAll 100", "SendDequeueToAll",
                "SendEnqueueToAll 35");

            CollectionAssert.AreEqual(new[]
            {
                (SyncQueueOperation.Enqueued, 42, 1), (SyncQueueOperation.Dequeued, 42, 0),
                (SyncQueueOperation.Enqueued, 17, 1), (SyncQueueOperation.Cleared, 0, 0),
                (SyncQueueOperation.Enqueued, 8, 1), (SyncQueueOperation.Enqueued, 9, 2),
                (SyncQueueOperation.Enqueued, 100, 3), (SyncQueueOperation.Dequeued, 8, 2),
                (SyncQueueOperation.Enqueued, 35, 3)
            }, observed);
        }

        [UnityTest]
        public IEnumerator SetDispatchFollowsNestedChangesAndSkipsDuplicateMembers()
        {
            var set = new SyncHashSet<int>();
            var counts = new List<int>();
            set.onChanged += change =>
            {
                counts.Add(set.Count);
                if (change.operation == SyncHashSetOperation.Added && change.value == 42)
                    set.Remove(42);
                else if (change.operation == SyncHashSetOperation.Removed)
                    set.Add(8);
                else if (change.operation == SyncHashSetOperation.Cleared)
                    set.Add(7);
            };

            yield return VerifyImmediateDispatch(set, () =>
            {
                Assert.IsTrue(set.Add(42));
                Assert.IsFalse(set.Add(8));
                Assert.IsFalse(set.Remove(42));
                set.Clear();
                CollectionAssert.AreEquivalent(new[] { 7 }, set);
            }, "SendAddToAll 42", "SendRemoveToAll 42", "SendAddToAll 8", "SendClearToAll", "SendAddToAll 7");
            CollectionAssert.AreEqual(new[] { 1, 0, 1, 0, 1 }, counts);
        }

        private IEnumerator VerifyImmediateDispatch(NetworkModule module, Action mutate, params string[] expected)
        {
            manager.StartHost();
            yield return WaitForHost("collection dispatch");
            Assert.IsTrue(manager.TryGetSceneID(_host.scene, out var scene));
            Assert.IsTrue(manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(scene, out var hierarchy));
            PackCollections.RegisterQueue<int>();
            PackCollections.RegisterHashSet<int>();
            var go = new GameObject("Immediate collection sender");
            go.SetActive(false);
            var identity = go.AddComponent<NetworkIdentity>();
            try
            {
                identity.PreparePrefabInfo(72, 0, false, false);
                hierarchy.ManualEarlySpawn(identity, new NetworkID(751));
                identity.RegisterModuleInternal("items", module.GetType().Name, module, true);
                module.OnInitializeModules();
                hierarchy.ManualFinalizeSpawn(identity);
                hierarchy.ManualAddObserver(identity, manager.localPlayer);
                bool paused = Stats.paused;
                Stats.paused = false;
                Stats.inspecting++;
                try
                {
                    Stats.MarkEndOfSampling();
                    mutate();
                    Stats.MarkEndOfSampling();
                    var sent = new List<string>();
                    foreach (var rpc in Stats.samples[Stats.samples.Count - 1].sentRpcs)
                    {
                        if (rpc.context != identity || rpc.rpcType != RPCType.ObserversRPC)
                            continue;
                        if (rpc.data.positionInBits == 0)
                            sent.Add(rpc.method);
                        else
                        {
                            // Decode a separate view so the profiler keeps its original cursor.
                            using var reader = BitPackerPool.Get(rpc.data.ToByteData());
                            sent.Add($"{rpc.method} {Packer<int>.Read(reader)}");
                        }
                    }
                    CollectionAssert.AreEqual(expected, sent);
                }
                finally
                {
                    Stats.inspecting--;
                    Stats.paused = paused;
                }
            }
            finally
            {
                manager.GetModule<RPCModule>(true).TransferToNewServer();
                if (identity.isSpawned) hierarchy.ManualDespawn(identity);
                Object.Destroy(go);
            }
        }
    }
}
#endif
