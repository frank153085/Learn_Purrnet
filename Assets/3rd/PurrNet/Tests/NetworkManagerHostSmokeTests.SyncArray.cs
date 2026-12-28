#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Utils;
using UnityEngine;
using UnityEngine.TestTools;
using Stats = PurrNet.Profiler.Statistics;

namespace PurrNet.Tests
{
    public sealed partial class NetworkManagerHostSmokeTests
    {
        [Test]
        public void GenericCollectionDeliveryDoesNotPublishTheManagersInternalTypes()
        {
            // The weaver walks fields of generic module payloads. An accidental TickManager
            // field exposes unrelated scene and asset internals even if wire samples pass.
            Assert.IsFalse(typeof(NetworkAssetIndex).IsPublic);
            Assert.IsFalse(typeof(IdentityObservers).IsPublic);
        }

        // Move only the array's send clock. All assertions in one test execute
        // in the same frame, independent of machine speed and tick scheduling.
        private static void ArraySentAgo(SyncArray<int> items, float seconds) =>
            PrivateRoleField<SyncDelivery<(SyncArrayOperation, int, int)>>(items, "_delivery")
                .lastSendTime = Time.time - seconds;

        private static List<string> ArrayMessages(NetworkIdentity identity)
        {
            Stats.MarkEndOfSampling();
            var messages = new List<string>();
            foreach (var rpc in Stats.samples[Stats.samples.Count - 1].sentRpcs)
            {
                if (rpc.context != identity) continue;
                using var data = BitPackerPool.Get(rpc.data.ToByteData());
                messages.Add(rpc.method switch
                {
                    "SendSetToAll" => $"set {Packer<int>.Read(data)} {Packer<int>.Read(data)}",
                    "SendResizeToAll" => $"resize {Packer<int>.Read(data)}",
                    "SendClearToAll" => "clear",
                    "SendInitialArrayToTarget" => $"snapshot {string.Join(",", Packer<int[]>.Read(data))}",
                    _ => rpc.method
                });
            }
            return messages;
        }

        private IEnumerator WithArray(SyncArray<int> items, Action<NetworkIdentity, HierarchyV2> verify)
        {
            manager.StartHost();
            yield return WaitForHost("array dispatch");
            Assert.IsTrue(manager.TryGetSceneID(_host.scene, out var scene));
            Assert.IsTrue(manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(scene, out var hierarchy));
            var go = new GameObject("Array sender");
            go.SetActive(false);
            var identity = go.AddComponent<NetworkIdentity>();
            bool paused = Stats.paused;
            Stats.paused = false;
            Stats.inspecting++;
            try
            {
                identity.PreparePrefabInfo(72, 0, false, false);
                hierarchy.ManualEarlySpawn(identity, new NetworkID(751));
                identity.RegisterModuleInternal("items", "array", items, true);
                items.OnInitializeModules();
                hierarchy.ManualFinalizeSpawn(identity);
                hierarchy.ManualAddObserver(identity, manager.localPlayer);
                Stats.MarkEndOfSampling();
                verify(identity, hierarchy);
            }
            finally
            {
                Stats.inspecting--;
                Stats.paused = paused;
                manager.GetModule<RPCModule>(true).TransferToNewServer();
                if (identity.isSpawned) hierarchy.ManualDespawn(identity);
                UnityProxy.DestroyImmediateDirectly(go);
            }
        }

        [UnityTest]
        public IEnumerator ArrayResizeKeepsEachLengthUntilTheFirstDueTick()
        {
            var a = new SyncArray<int>(1) { sendIntervalInSeconds = .2f };
            yield return WithArray(a, (identity, hierarchy) =>
            {
                a.Length = 3;
                a[2] = 42;
                a.Length = 1;
                a.Length = 3;
                Assert.AreEqual(0, a[2]);
                a.Clear();
                a.Clear();
                a[0] = 7;
                a.SetDirty(0);
                ArraySentAgo(a, .19f);
                a.OnTick();
                Assert.IsEmpty(ArrayMessages(identity));
                ArraySentAgo(a, .21f);
                a.OnTick();
                CollectionAssert.AreEqual(new[] { "resize 3", "set 2 42", "resize 1", "resize 3",
                    "clear", "clear", "set 0 7", "set 0 7" }, ArrayMessages(identity));
                a.OnTick();
                Assert.IsEmpty(ArrayMessages(identity));
            });
        }

        [UnityTest]
        public IEnumerator ArrayImmediateWritesDrainOlderChangesBeforeNestedNotifications()
        {
            var a = new SyncArray<int>(1);
            yield return WithArray(a, (identity, hierarchy) =>
            {
                a.onChanged += change =>
                {
                    if (change.operation == SyncArrayOperation.Cleared) a[0] = 9;
                    else if (change.operation == SyncArrayOperation.Set && change.value == 9) a.Length = 2;
                };
                a.Clear();
                CollectionAssert.AreEqual(new[] { "clear", "set 0 9", "resize 2" }, ArrayMessages(identity));
                CollectionAssert.AreEqual(new[] { 9, 0 }, a.ToArray());
                a.OnTick();
                Assert.IsEmpty(ArrayMessages(identity));
            });
        }

        [UnityTest]
        public IEnumerator ArrayHostDoesNotReplayAnEarlierSnapshotOverNewerWrites()
        {
            var a = new SyncArray<int>(1);
            yield return WithArray(a, (identity, hierarchy) =>
            {
                int notifications = 0;
                a.onChanged += _ => ++notifications;
                a[0] = 7;
                manager.FlushBatchedRPCs();
                Assert.AreEqual(7, a[0]);
                Assert.AreEqual(1, notifications);
            });
        }

        [UnityTest]
        public IEnumerator ArrayAdmissionExcludesBothNewAndPromotedObserversBeforePreAdd()
        {
            var a = new SyncArray<int>(1);
            yield return WithArray(a, (identity, hierarchy) =>
            {
                var first = manager.playerModule.CreateBot();
                var second = manager.playerModule.CreateBot();
                Assert.IsTrue(identity.TryAddObserver(first));
                Assert.IsTrue(identity.TryAddObserver(second));
                Assert.IsTrue(identity.TryMoveObserverToPending(second));
                Assert.IsTrue(identity.TryPromotePendingObserver(second));
                a[0] = 7;
                identity.TriggerOnPreObserverAdded(first, false);
                a[0] = 8;
                identity.TriggerOnPreObserverAdded(second, false);
                identity.TriggerOnObserversAdded(new[] { first, second }, false);
                a[0] = 9;
                CollectionAssert.AreEqual(new[] { "set 0 7", "set 0 8", "snapshot 8", "snapshot 8",
                    "set 0 9", "set 0 9", "set 0 9" }, ArrayMessages(identity));
            });
        }

        [UnityTest]
        public IEnumerator ArrayOwnerOnlyCatchupSkipsPendingWritesAndSendsLatestValue()
        {
            var a = new SyncArray<int>(1, ownerOnly: true) { sendIntervalInSeconds = .2f };
            yield return WithArray(a, (identity, _) =>
            {
                a[0] = 42;
                var local = manager.localPlayer;
                Assert.IsTrue(new SceneOwnership(true).GiveOwnership(identity, local));
                identity.TriggerOnOwnerChanged(null, local, asServer: true, isSpawner: false);
                ArraySentAgo(a, .21f);
                a.OnTick();
                CollectionAssert.AreEqual(new[] { "snapshot 42" }, ArrayMessages(identity));
            });
        }

        [UnityTest]
        public IEnumerator ArrayPendingWritesAreCancelledOnControlLossEvenIfAuthorityReturns()
        {
            var a = new SyncArray<int>(1, ownerAuth: true) { sendIntervalInSeconds = .2f };
            yield return WithArray(a, (identity, _) =>
            {
                var players = manager.GetModule<PlayersManager>(true);
                var scenes = manager.GetModule<ScenePlayersModule>(true);
                var ownership = new SceneOwnership(true);
                var bot = players.CreateBot();
                try
                {
                    if (!scenes.IsPlayerLoadedInScene(bot, identity.sceneId))
                        scenes.AddPlayerToScene(bot, identity.sceneId);
                    a[0] = 42;
                    Assert.IsTrue(ownership.GiveOwnership(identity, bot));
                    identity.TriggerOnOwnerChanged(null, bot, asServer: true, isSpawner: false);
                    Assert.IsFalse(a.IsController(true));
                    Assert.IsTrue(ownership.GiveOwnership(identity, manager.localPlayer));
                    identity.TriggerOnOwnerChanged(bot, manager.localPlayer, asServer: true, isSpawner: false);
                    Assert.IsTrue(a.IsController(true));
                    a[0] = 7;
                    ArraySentAgo(a, .21f);
                    a.OnTick();
                    CollectionAssert.AreEqual(new[] { "set 0 7" }, ArrayMessages(identity));
                }
                finally { players.KickPlayer(bot); }
            });
        }

        [UnityTest]
        public IEnumerator SyncCollectionsRegisterOneTickUntilTheirPendingChangesAreCancelled()
        {
            var array = new SyncArray<int>(1) { sendIntervalInSeconds = 1 };
            yield return WithArray(array, (identity, _) =>
            {
                var list = new SyncList<int>();
                var dictionary = new SyncDictionary<int, int>();
                identity.RegisterModuleInternal("list", "list", list, true);
                identity.RegisterModuleInternal("dictionary", "dictionary", dictionary, true);
                var listeners = PrivateRoleField<PurrAction<ITickListener>>(manager.tickModule, "_tickListeners");
                int initial = listeners.count;
                for (int i = 1; i <= 2; ++i)
                {
                    array[0] = i;
                    list.Add(i);
                    dictionary.Add(i, i);
                }
                Assert.AreEqual(initial + 3, listeners.count);
                array.OnDespawned();
                list.OnPoolReset();
                dictionary.OnDespawned();
                Assert.AreEqual(initial, listeners.count);
                list.Add(3);
                Assert.AreEqual(initial + 1, listeners.count);
                list.OnDespawned();
                Assert.AreEqual(initial, listeners.count);
            });
        }

        [UnityTest]
        public IEnumerator ArrayBatchOfJoinsFlushesOnlyToExistingObserversAndRestartsTheInterval()
        {
            var a = new SyncArray<int>(1) { sendIntervalInSeconds = .2f };
            yield return WithArray(a, (identity, hierarchy) =>
            {
                var first = manager.playerModule.CreateBot();
                var second = manager.playerModule.CreateBot();
                a.Clear();
                a[0] = 7;
                ArraySentAgo(a, .10f);
                Assert.IsTrue(identity.TryAddObserver(first));
                Assert.IsTrue(identity.TryAddObserver(second));
                identity.TriggerOnPreObserverAdded(first, false);
                identity.TriggerOnPreObserverAdded(second, false);
                identity.TriggerOnObserversAdded(new[] { first, second }, false);
                CollectionAssert.AreEqual(new[] { "clear", "set 0 7", "snapshot 7", "snapshot 7" },
                    ArrayMessages(identity));
                var delivery = PrivateRoleField<SyncDelivery<(SyncArrayOperation, int, int)>>(a, "_delivery");
                Assert.AreEqual(Time.time, delivery.lastSendTime);
                a[0] = 8;
                a.OnTick();
                Assert.IsEmpty(ArrayMessages(identity));
                ArraySentAgo(a, .21f);
                a.OnTick();
                CollectionAssert.AreEqual(new[] { "set 0 8", "set 0 8", "set 0 8" }, ArrayMessages(identity));

                var listeners = PrivateRoleField<PurrAction<ITickListener>>(manager.tickModule, "_tickListeners");
                var initial = listeners.count;
                a[0] = 99;
                Assert.AreEqual(initial + 1, listeners.count);
                // Pooled despawn retains the modules until ResetIdentity, unlike
                // the ordinary manual path. Unregister the manual fixture last.
                identity.TriggerDespawnEvent(false, preserveModules: true);
                identity.TriggerDespawnEvent(true, preserveModules: true);
                hierarchy.ManualDespawn(identity);
                identity.ResetIdentity();
                a.OnTick();
                Assert.IsEmpty(ArrayMessages(identity));
                Assert.AreEqual(0, a[0]);
                Assert.AreEqual(initial, listeners.count);
            });
        }
    }
}
#endif
