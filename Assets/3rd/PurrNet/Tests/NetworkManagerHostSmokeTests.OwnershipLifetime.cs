using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed partial class NetworkManagerHostSmokeTests
    {
        private sealed class OwnershipObjects : IDisposable
        {
            private readonly NetworkManager _manager;
            private readonly SceneID _scene;
            private readonly bool _server;
            private readonly List<NetworkIdentity> _objects = new();
            public readonly HierarchyV2 hierarchy;
            public readonly GlobalOwnershipModule ownership;

            public OwnershipObjects(NetworkManager manager, bool server = false)
            {
                _manager = manager;
                _server = server;
                Assert.IsTrue(manager.TryGetSceneID(manager.gameObject.scene, out _scene));
                Assert.IsTrue(manager.GetModule<HierarchyFactory>(server).TryGetHierarchy(_scene, out hierarchy));
                ownership = manager.GetModule<GlobalOwnershipModule>(server);
            }

            public T Spawn<T>(NetworkID id) where T : NetworkIdentity
            {
                var root = new GameObject("Ownership lifetime");
                root.SetActive(false);
                var target = root.AddComponent<T>();
                _objects.Add(target);
                target.RecalculateDirectChildren();
                hierarchy.ManualEarlySpawn(target, id);
                hierarchy.ManualFinalizeSpawn(target);
                return target;
            }

            public void Grant(PlayerID actor, params NetworkID[] ids)
            {
                using var identities = DisposableList<NetworkID>.Create(ids);
                var change = new OwnershipChange { sceneId = _scene, identities = identities, isAdding = true, player = actor };
                using var data = BitPackerPool.Get();
                Packer<uint>.Write(data, Hasher.GetStableHashU32<OwnershipChange>());
                Packer<OwnershipChange>.Write(data, change);
                Connection connection = default;
                if (_server)
                    Assert.IsTrue(_manager.GetModule<PlayersManager>(true).TryGetConnection(actor, out connection));
                _manager.GetConnectionBroadcaster(_server).OnDataReceived(connection, data.ToByteData(), _server);
            }

            public void Dispose()
            {
                foreach (var target in _objects)
                {
                    if (target.isSpawned)
                        hierarchy.ManualDespawn(target);
                    target.ResetIdentity();
                    Object.DestroyImmediate(target.gameObject);
                }
            }
        }

        [UnityTest]
        public IEnumerator OwnershipCancellingAnEarlierUnresolvedRequestDoesNotSkipTheNextGrant()
        {
            manager.StartHost();
            yield return WaitForHost("ownership cursor");
            using var session = new OwnershipObjects(manager);
            var actor = new PlayerID(741, false);
            var absent = new NetworkID(9201);
            var first = new NetworkID(9202);
            var last = new NetworkID(9203);
            session.Grant(actor, absent, first, last);
            var a = session.Spawn<NetworkIdentityOwnershipProbe>(first);
            var b = session.Spawn<NetworkIdentityOwnershipProbe>(last);
            var order = new List<int>();
            a.onChange = (_, _, _) =>
            {
                order.Add(1);
                var earlier = session.Spawn<NetworkIdentityOwnershipProbe>(absent);
                session.hierarchy.ManualSetOwner(earlier, manager.localPlayer);
            };
            b.onChange = (_, _, _) => order.Add(2);
            session.ownership.PreFixedUpdate();
            CollectionAssert.AreEqual(new[] { 1, 2 }, order);
            session.ownership.FixedUpdate();
            CollectionAssert.AreEqual(new[] { 1, 2 }, order);
            Assert.AreEqual(actor, b.GetOwner(false));
        }

        [UnityTest]
        public IEnumerator OwnershipPendingGrantsEndOnTransferAndRestart()
        {
            manager.StartHost();
            yield return WaitForHost("ownership session");
            using var session = new OwnershipObjects(manager);
            var beforeTransfer = new NetworkID(9211);
            var beforeRestart = new NetworkID(9212);
            var live = new NetworkID(9213);
            session.Grant(manager.localPlayer, beforeTransfer);
            ((ITransferToNewServer)session.ownership).TransferToNewServer();
            var first = session.Spawn<NetworkIdentityOwnershipProbe>(beforeTransfer);
            session.ownership.FixedUpdate();
            Assert.IsNull(first.GetOwner(false));

            session.Grant(manager.localPlayer, beforeRestart);
            session.ownership.Disable(false);
            session.ownership.Enable(false);
            session.Grant(manager.localPlayer, live);
            var second = session.Spawn<NetworkIdentityOwnershipProbe>(beforeRestart);
            var third = session.Spawn<NetworkIdentityOwnershipProbe>(live);
            session.ownership.FixedUpdate();
            Assert.IsNull(second.GetOwner(false));
            Assert.AreEqual(manager.localPlayer, third.GetOwner(false));
            session.ownership.Enable(false);
            Assert.IsTrue(session.ownership.TryGetOwner(third, out var owner));
            Assert.AreEqual(manager.localPlayer, owner);
        }

        [UnityTest]
        public IEnumerator OwnershipLeavingBeforeLoadAckCancelsOnlyThePreviousVisitsGrant()
        {
            JsonUtility.FromJsonOverwrite("{\"_defaultOwnershipRules\":{\"assignAuth\":" +
                (int)ConnectionAuth.Everyone + "}}", _rules);
            manager.StartHost();
            yield return WaitForHost("ownership before scene confirmation");
            using var session = new OwnershipObjects(manager, true);
            Assert.IsTrue(manager.TryGetSceneID(_host.scene, out var scene));
            var membership = manager.GetModule<ScenePlayersModule>(true);
            var actor = manager.localPlayer;
            var stale = new NetworkID(9216);
            var current = new NetworkID(9217);
            int visits = 0;
            void RequestBeforeLoad(PlayerID player, SceneID id, bool server)
            {
                if (player != actor || id != scene) return;
                Assert.IsTrue(membership.IsPlayerInScene(actor, scene));
                Assert.IsFalse(membership.IsPlayerLoadedInScene(actor, scene));
                ++visits;
                session.Grant(actor, visits == 1 ? stale : current);
                if (visits == 1)
                    membership.RemovePlayerFromScene(actor, scene);
            }

            membership.RemovePlayerFromScene(actor, scene);
            membership.onPlayerJoinedScene += RequestBeforeLoad;
            try
            {
                membership.AddPlayerToScene(actor, scene);
                Assert.IsFalse(membership.IsPlayerInScene(actor, scene));
                membership.AddPlayerToScene(actor, scene);
                Assert.AreEqual(2, visits);
            }
            finally
            {
                membership.onPlayerJoinedScene -= RequestBeforeLoad;
            }

            var first = session.Spawn<NetworkIdentityOwnershipProbe>(stale);
            var second = session.Spawn<NetworkIdentityOwnershipProbe>(current);
            session.ownership.FixedUpdate();
            Assert.IsNull(first.GetOwner(true));
            Assert.AreEqual(actor, second.GetOwner(true));
        }

        [UnityTest]
        public IEnumerator OwnershipReusingASceneIdCannotReplayTheDepartedScenesGrant()
        {
            manager.StartHost();
            yield return WaitForHost("ownership scene reuse");
            using var session = new OwnershipObjects(manager);
            Assert.IsTrue(manager.TryGetSceneID(_host.scene, out var scene));
            var departed = new NetworkID(9218);
            var live = new NetworkID(9219);
            session.Grant(manager.localPlayer, departed);

            // Reuse the real hierarchy to isolate the ownership module's two scene notifications.
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var args = new object[] { scene, false };
            typeof(GlobalOwnershipModule).GetMethod("OnSceneUnloaded", flags).Invoke(session.ownership, args);
            typeof(GlobalOwnershipModule).GetMethod("OnSceneLoaded", flags).Invoke(session.ownership, args);

            session.Grant(manager.localPlayer, live);
            var first = session.Spawn<NetworkIdentityOwnershipProbe>(departed);
            var second = session.Spawn<NetworkIdentityOwnershipProbe>(live);
            session.ownership.FixedUpdate();
            Assert.IsNull(first.GetOwner(false));
            Assert.AreEqual(manager.localPlayer, second.GetOwner(false));
        }

        [UnityTest]
        public IEnumerator OwnershipQueriesAppendToExistingListsAndKeepSnapshotsIndependent()
        {
            manager.StartHost();
            yield return WaitForHost("ownership queries");
            using var session = new OwnershipObjects(manager);
            var owner = new PlayerID(745, false);
            var first = session.Spawn<NetworkIdentityOwnershipProbe>(new NetworkID(9231));
            var second = session.Spawn<NetworkIdentityOwnershipProbe>(new NetworkID(9232));
            session.hierarchy.ManualSetOwner(first, owner);
            var snapshot = session.ownership.GetAllPlayerOwnedIds(owner);
            var live = session.ownership.EnumerateAllPlayerOwnedIds(owner);
            session.hierarchy.ManualSetOwner(second, owner);
            var appended = new List<NetworkIdentity> { null };
            session.ownership.GetAllPlayerOwnedIds(owner, appended);
            CollectionAssert.AreEqual(new[] { first }, snapshot);
            Assert.IsNull(appended[0]);
            appended.RemoveAt(0);
            CollectionAssert.AreEquivalent(new[] { first, second }, appended);
            CollectionAssert.AreEqual(live, appended);
        }

        [UnityTest]
        public IEnumerator OwnershipSceneIndexDropsPreviousOwnerWhenIdentityWasAlreadyRebound()
        {
            manager.StartHost();
            yield return WaitForHost("ownership reverse index");
            using var session = new OwnershipObjects(manager);
            var target = session.Spawn<NetworkIdentityOwnershipProbe>(new NetworkID(9221));
            var scene = new SceneOwnership(false);
            var previous = new PlayerID(742, false);
            scene.GiveOwnership(target, previous);
            target.SetOwnerForRole(false, null);
            scene.GiveOwnership(target, manager.localPlayer);
            Assert.IsEmpty(scene.TryGetOwnedObjects(previous));
            Assert.AreEqual(1, scene.TryGetOwnedObjects(manager.localPlayer).Count);
            scene.RemoveOwnership(target);
        }

        [UnityTest]
        public IEnumerator OwnershipToggleFollowsServerControlOnDisconnectAndReconnect()
        {
            manager.StartHost();
            yield return WaitForHost("ownership toggle");
            using var session = new OwnershipObjects(manager, true);
            var toggle = session.Spawn<NetworkOwnershipToggle>(new NetworkID(9231));
            var child = new GameObject("Server fallback");
            child.transform.SetParent(toggle.transform);
            typeof(NetworkOwnershipToggle).GetField("_gameObjects", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(toggle, new[] { new OwnershipGameObjectToggle { target = child, activeAsOwner = true } });
            toggle.Setup(true);
            var remote = new PlayerID(743, false);
            toggle.SetOwnerForRole(true, remote);
            toggle.TriggerOnOwnerReconnected(remote, true);
            Assert.IsFalse(child.activeSelf);
            toggle.TriggerOnOwnerDisconnected(remote);
            Assert.IsTrue(toggle.isController);
            Assert.IsTrue(child.activeSelf);
            toggle.TriggerOnOwnerReconnected(remote, true);
            Assert.IsFalse(child.activeSelf);
        }

        [Test]
        public void OwnershipAndServerTogglesAcceptPartialTargetLists()
        {
            var root = new GameObject("Partial toggles");
            root.SetActive(false);
            try
            {
                var server = root.AddComponent<NetworkServerToggle>();
                var owner = root.AddComponent<NetworkOwnershipToggle>();
                var child = new GameObject("Optional target");
                child.transform.SetParent(root.transform);
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(NetworkServerToggle).GetField("_toActivate", flags).SetValue(server, null);
                typeof(NetworkServerToggle).GetField("_toDeactivate", flags).SetValue(server, new[] { child });
                typeof(NetworkOwnershipToggle).GetField("_components", flags).SetValue(owner, null);
                typeof(NetworkOwnershipToggle).GetField("_gameObjects", flags).SetValue(owner,
                    new[] { new OwnershipGameObjectToggle { target = child, activeAsOwner = true } });
                server.Setup(true);
                Assert.IsFalse(child.activeSelf);
                owner.Setup(true);
                Assert.IsTrue(child.activeSelf);
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
