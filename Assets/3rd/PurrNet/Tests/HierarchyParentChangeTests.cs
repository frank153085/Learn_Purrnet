using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class HierarchyParentChangeTests
    {
        private readonly List<NetworkIdentity> _spawned = new();
        private bool _runInBackground;
        private GameObject _host;
        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private SceneID _scene;
        private HierarchyV2 _server;

        [UnitySetUp]
        public IEnumerator StartHost()
        {
            _runInBackground = Application.runInBackground;
            _host = new GameObject("Parent change tests");
            _host.SetActive(false);
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;
            var transport = _host.AddComponent<LocalTransport>();
            _manager = _host.AddComponent<NetworkManager>();
            _manager.startServerFlags = StartFlags.None;
            _manager.startClientFlags = StartFlags.None;
            _manager.transport = transport;
            _manager.SetNetworkRules(_rules);
            _manager.SetPrefabProvider(_prefabs);
            _host.SetActive(true);
            _manager.StartHost();

            yield return WaitFor(() => _manager.isHost && _manager.isLocalPlayerReady &&
                _manager.TryGetSceneID(_host.scene, out _scene) &&
                _manager.scenePlayersModule.IsPlayerLoadedInScene(_manager.localPlayer, _scene), "host login");
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(_scene, out _server));
        }

        [UnityTearDown]
        public IEnumerator StopHost()
        {
            try
            {
                for (int i = _spawned.Count - 1; i >= 0; i--)
                {
                    var identity = _spawned[i];
                    if (identity.isSpawned)
                        _server.ManualDespawn(identity);
                    if (identity.componentIndex == 0)
                        Object.Destroy(identity.gameObject);
                }
                _spawned.Clear();
                if (_manager.isClient)
                    _manager.StopClient();
                if (_manager.isServer)
                    _manager.StopServer();
                yield return WaitFor(() => _manager.clientState == ConnectionState.Disconnected &&
                    _manager.serverState == ConnectionState.Disconnected, "host shutdown");
            }
            finally
            {
                Object.Destroy(_host);
                Object.Destroy(_prefabs);
                Object.Destroy(_rules);
                Application.runInBackground = _runInBackground;
            }
            yield return null;
        }

        private static IEnumerator WaitFor(Func<bool> ready, string phase)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 10;
            while (!ready())
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                    Assert.Fail($"Timed out during {phase}");
                yield return null;
            }
        }

        private NetworkIdentity Spawn(string name)
        {
            var go = new GameObject(name);
            go.SetActive(false);
            return AddIdentity(go, 0);
        }

        private NetworkIdentity AddIdentity(GameObject go, int index)
        {
            var identity = go.AddComponent<NetworkIdentity>();
            identity.PreparePrefabInfo(7, index, false, false);
            _server.ManualEarlySpawn(identity, new NetworkID((ulong)(9001 + _spawned.Count)));
            _spawned.Add(identity);
            _server.ManualFinalizeSpawn(identity);
            return identity;
        }

        private static Transform AddSlot(NetworkIdentity parent)
        {
            new GameObject("Spacer").transform.SetParent(parent.transform, false);
            var slot = new GameObject("Slot").transform;
            slot.SetParent(parent.transform, false);
            return slot;
        }

        private void MoveLocally(NetworkIdentity identity, Transform parent)
        {
            identity.transform.SetParent(parent);
            _server.OnParentChanged(identity, parent);
        }

        [UnityTest]
        public IEnumerator LocalMoveUpdatesSiblingsInOrderAndIndexesOnlyTheFirstIdentity()
        {
            var old = Spawn("Old parent");
            var target = Spawn("New parent");
            var slot = AddSlot(target);
            var first = Spawn("Child");
            var second = AddIdentity(first.gameObject, 1);
            MoveLocally(first, old.transform);

            var changes = new List<(NetworkIdentity component, NetworkIdentity before, NetworkIdentity after,
                int oldChildren, int newChildren)>();
            first.onParentChanged += (before, after) =>
                changes.Add((first, before, after, old.directChildren.Count, target.directChildren.Count));
            second.onParentChanged += (before, after) =>
                changes.Add((second, before, after, old.directChildren.Count, target.directChildren.Count));

            MoveLocally(second, slot);
            _server.OnParentChanged(first, slot);
            CollectionAssert.AreEqual(new[] { (first, old, target, 1, 0), (second, old, target, 1, 0) }, changes);
            CollectionAssert.AreEqual(new[] { 0, 1 }, first.invertedPathToNearestParentArray);
            CollectionAssert.AreEqual(first.invertedPathToNearestParentArray, second.invertedPathToNearestParentArray);
            Assert.IsEmpty(old.directChildren);
            CollectionAssert.AreEqual(new[] { first }, target.directChildren);

            MoveLocally(first, null);
            Assert.AreEqual(4, changes.Count);
            Assert.IsNull(first.parent);
            Assert.IsNull(second.parent);
            Assert.IsEmpty(first.invertedPathToNearestParentArray);
            Assert.IsEmpty(second.invertedPathToNearestParentArray);
            Assert.IsEmpty(target.directChildren);
            yield break;
        }

        [UnityTest]
        public IEnumerator UnauthorizedMoveRevertsOnceDuringPostNetworkMessages()
        {
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(false).TryGetHierarchy(_scene, out var client));
            var original = Spawn("Original");
            var slot = AddSlot(original);
            var attempted = Spawn("Attempted");
            var child = Spawn("Child");
            MoveLocally(child, slot);
            new GameObject("Sibling").transform.SetParent(slot, false);
            int changes = 0;
            child.onParentChanged += (_, _) => changes++;

            LogAssert.Expect(LogType.Error, new Regex("lacks change-parent authority"));
            child.transform.SetParent(attempted.transform);
            child.transform.position = new Vector3(3, 4, 5);
            client.OnParentChanged(child, attempted.transform);
            client.OnParentChanged(child, attempted.transform);
            client.PreNetworkMessages();
            Assert.AreSame(attempted.transform, child.transform.parent);
            Assert.AreSame(original, child.parent);

            Transform parentAtFinish = null;
            void CaptureParent(SceneID _) => parentAtFinish = child.transform.parent;
            client.onPreFinishSpawn += CaptureParent;
            try
            {
                client.PostNetworkMessages();
            }
            finally
            {
                client.onPreFinishSpawn -= CaptureParent;
            }
            Assert.AreSame(slot, parentAtFinish);
            Assert.AreEqual(0, child.transform.GetSiblingIndex());
            Assert.AreEqual(new Vector3(3, 4, 5), child.transform.position);
            CollectionAssert.AreEqual(new[] { child }, original.directChildren);
            Assert.IsEmpty(attempted.directChildren);
            Assert.AreEqual(0, changes);

            child.transform.SetParent(attempted.transform);
            client.PostNetworkMessages();
            Assert.AreSame(attempted.transform, child.transform.parent, "The pending revert must be consumed once");
            yield break;
        }

        [UnityTest]
        public IEnumerator CrossSceneParentIsRejectedBeforeChangingTheNetworkHierarchy()
        {
            var original = Spawn("Original");
            var child = Spawn("Child");
            MoveLocally(child, original.transform);
            var foreign = new GameObject("Other scene");
            try
            {
                Object.DontDestroyOnLoad(foreign);
                Assert.AreNotEqual(child.gameObject.scene, foreign.scene);
                LogAssert.Expect(LogType.Error, new Regex("Moving networked objects to a different scene"));
                _server.OnParentChanged(child, foreign.transform);
                Assert.AreSame(original, child.parent);
                CollectionAssert.AreEqual(new[] { child }, original.directChildren);
            }
            finally
            {
                Object.Destroy(foreign);
            }
            yield break;
        }

        [UnityTest]
        public IEnumerator RemoteRequestsValidateAuthorityAndParentBeforeApplyingThePath()
        {
            var original = Spawn("Original");
            var target = Spawn("Target");
            target.transform.position = new Vector3(10, 0, 0);
            var slot = AddSlot(target);
            var child = Spawn("Child");
            MoveLocally(child, original.transform);
            child.transform.localPosition = Vector3.up;
            var order = new List<string>();
            child.onParentChanged += (_, _) => order.Add(child.transform.parent.name);
            var packet = new ChangeParentPacket
            {
                sceneId = _scene,
                childId = child.id.Value,
                newParentId = target.id,
                path = new[] { 0, 1 },
                worldPositionStays = false
            };

            var server = _manager.GetModule<PlayersManager>(true);
            var client = _manager.GetModule<PlayersManager>(false);
            int received = 0;
            void RecordDelivery(PlayerID sender, ChangeParentPacket data, bool asServer) => received++;
            server.Subscribe<ChangeParentPacket>(RecordDelivery);
            try
            {
                LogAssert.Expect(LogType.Error, new Regex("due to lack of permissions"));
                client.SendToServer(packet);
                yield return WaitFor(() => received == 1, "unauthorized request");
                Assert.AreSame(original, child.parent);

                child.SetOwnerForRole(true, _manager.localPlayer);
                LogAssert.Expect(LogType.Error, new Regex("Parent .* not found"));
                packet.newParentId = new NetworkID(99999);
                client.SendToServer(packet);
                LogAssert.Expect(LogType.Error, new Regex("is the object itself or one of its children"));
                packet.newParentId = child.id;
                client.SendToServer(packet);
                yield return WaitFor(() => received == 3, "missing and cyclic parent requests");
                Assert.IsEmpty(order);
                Assert.AreSame(original.transform, child.transform.parent);
                CollectionAssert.AreEqual(new[] { child }, original.directChildren);

                packet.newParentId = target.id;
                client.SendToServer(packet);
                yield return WaitFor(() => received == 4, "authorized request");
                CollectionAssert.AreEqual(new[] { original.name }, order);
                Assert.AreSame(target, child.parent);
                Assert.AreSame(slot, child.transform.parent);
                Assert.AreEqual(Vector3.up, child.transform.localPosition);
                CollectionAssert.AreEqual(packet.path, child.invertedPathToNearestParentArray);
                Assert.IsEmpty(original.directChildren);
                CollectionAssert.AreEqual(new[] { child }, target.directChildren);
            }
            finally
            {
                server.Unsubscribe<ChangeParentPacket>(RecordDelivery);
            }
        }
    }
}
