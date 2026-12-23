using System;
using System.Collections;
using System.Collections.Generic;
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
    public sealed class OwnershipPendingRequestTests
    {
        private static readonly NetworkID First = new(8101);
        private static readonly NetworkID Second = new(8102);
        private static readonly NetworkID Third = new(8103);
        private static readonly PlayerID Remote = new(701, false);
        private readonly List<(HierarchyV2 hierarchy, NetworkIdentityOwnershipProbe probe)> _spawned = new();
        private GameObject _host;
        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private SceneID _scene;
        private HierarchyV2 _server;
        private HierarchyV2 _client;
        private GlobalOwnershipModule _clientOwnership;
        private bool _background;

        [UnitySetUp]
        public IEnumerator StartHost()
        {
            _background = Application.runInBackground;
            _host = new GameObject("Pending ownership");
            _host.SetActive(false);
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            // Allow the authenticated local client to make the initial assignment in the capacity test.
            JsonUtility.FromJsonOverwrite("{\"_defaultOwnershipRules\":{\"assignAuth\":" +
                (int)ConnectionAuth.Everyone + "}}", _rules);
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;
            var transport = _host.AddComponent<LocalTransport>();
            _manager = _host.AddComponent<NetworkManager>();
            _manager.startServerFlags = _manager.startClientFlags = StartFlags.None;
            _manager.transport = transport;
            _manager.SetNetworkRules(_rules);
            _manager.SetPrefabProvider(_prefabs);
            _host.SetActive(true);
            _manager.StartHost();
            yield return WaitFor(() => _manager.isHost && _manager.isLocalPlayerReady &&
                _manager.TryGetSceneID(_host.scene, out _scene) &&
                _manager.scenePlayersModule.IsPlayerLoadedInScene(_manager.localPlayer, _scene), "scene load");
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(_scene, out _server));
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(false).TryGetHierarchy(_scene, out _client));
            _clientOwnership = _manager.GetModule<GlobalOwnershipModule>(false);
        }

        [UnityTearDown]
        public IEnumerator StopHost()
        {
            try
            {
                foreach (var (hierarchy, probe) in _spawned)
                {
                    probe.onChange = null;
                    if (probe.isSpawned)
                        hierarchy.ManualDespawn(probe);
                    probe.ResetIdentity();
                    Object.DestroyImmediate(probe.gameObject);
                }
                _spawned.Clear();
                if (_manager.isClient)
                    _manager.StopClient();
                if (_manager.isServer)
                    _manager.StopServer();
                yield return WaitFor(() => _manager.serverState == ConnectionState.Disconnected &&
                    _manager.clientState == ConnectionState.Disconnected, "host shutdown");
            }
            finally
            {
                NetworkPoolManager.RemovePool(_prefabs);
                Object.Destroy(_host);
                Object.Destroy(_prefabs);
                Object.Destroy(_rules);
                Application.runInBackground = _background;
            }
            yield return null;
        }

        private static IEnumerator WaitFor(Func<bool> ready, string phase)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 12;
            while (!ready())
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, phase);
                yield return null;
            }
        }

        private NetworkIdentityOwnershipProbe Spawn(HierarchyV2 hierarchy, NetworkID id)
        {
            var go = new GameObject("Ownership probe");
            go.SetActive(false);
            var probe = go.AddComponent<NetworkIdentityOwnershipProbe>();
            _spawned.Add((hierarchy, probe));
            probe.RecalculateDirectChildren();
            hierarchy.ManualEarlySpawn(probe, id);
            hierarchy.ManualFinalizeSpawn(probe);
            return probe;
        }

        private void Deliver<T>(T packet, bool toServer = false)
        {
            Connection connection = default;
            if (toServer)
                Assert.IsTrue(_manager.GetModule<PlayersManager>(true)
                    .TryGetConnection(_manager.localPlayer, out connection));
            using var data = BitPackerPool.Get();
            Packer<uint>.Write(data, Hasher.GetStableHashU32<T>());
            Packer<T>.Write(data, packet);
            _manager.GetConnectionBroadcaster(toServer).OnDataReceived(connection, data.ToByteData(), toServer);
        }

        private void Change(bool toServer, bool add, PlayerID player, params NetworkID[] ids)
        {
            using var identities = DisposableList<NetworkID>.Create(ids);
            Deliver(new OwnershipChange
            {
                sceneId = _scene, identities = identities, isAdding = add, player = player
            }, toServer);
        }

        [UnityTest]
        public IEnumerator CallbackCanSupersedeAnotherRequestAndQueueAnObjectDuringTheSamePass()
        {
            using var state = DisposableList<OwnershipInfo>.Create();
            state.Add(new OwnershipInfo { identity = First, player = Remote });
            state.Add(new OwnershipInfo { identity = Second, player = Remote });
            Deliver(new OwnershipChangeBatch { scene = _scene, state = state });
            var first = Spawn(_client, First);
            var second = Spawn(_client, Second);
            var changes = new List<(NetworkID id, PlayerID? owner)>();
            second.onChange = (old, next, server) => changes.Add((Second, next));
            first.onChange = (old, next, server) =>
            {
                changes.Add((First, next));
                _client.ManualSetOwner(second, _manager.localPlayer);
                Change(false, true, Remote, Third);
                var third = Spawn(_client, Third);
                third.onChange = (previous, value, asServer) => changes.Add((Third, value));
            };

            Assert.IsNull(first.GetOwner(false));
            _clientOwnership.PreFixedUpdate();
            CollectionAssert.AreEqual(new (NetworkID, PlayerID?)[]
            {
                (First, Remote), (Second, _manager.localPlayer), (Third, Remote)
            }, changes);
            _clientOwnership.FixedUpdate();
            Assert.AreEqual(3, changes.Count);
            Assert.AreEqual(_manager.localPlayer, second.GetOwner(false));
            yield break;
        }

        [UnityTest]
        public IEnumerator LateSpawnAppliesGrantThenRemovalOnceInArrivalOrder()
        {
            Change(false, true, Remote, First);
            Change(false, false, default, First);
            var first = Spawn(_client, First);
            var changes = new List<(PlayerID? previous, PlayerID? next)>();
            first.onChange = (previous, next, server) => changes.Add((previous, next));
            _clientOwnership.PreFixedUpdate();
            _clientOwnership.FixedUpdate();
            CollectionAssert.AreEqual(new (PlayerID?, PlayerID?)[] { (null, Remote), (Remote, null) }, changes);
            Assert.IsNull(first.GetOwner(false));
            Assert.IsFalse(_clientOwnership.PlayerOwnsSomething(Remote));
            yield break;
        }

        [UnityTest]
        public IEnumerator ImmediateRemovalAndDespawnCancelAllMatchingRequestsButLeaveOtherIdsPending()
        {
            Change(false, true, Remote, First, Second, Third);
            Change(false, true, _manager.localPlayer, First, Second);
            var first = Spawn(_client, First);
            var second = Spawn(_client, Second);
            Change(false, false, default, First);
            _client.ManualDespawn(second);
            var replacement = Spawn(_client, Second);
            var third = Spawn(_client, Third);
            _clientOwnership.FixedUpdate();
            Assert.IsNull(first.GetOwner(false));
            Assert.IsNull(replacement.GetOwner(false));
            Assert.AreEqual(Remote, third.GetOwner(false));
            yield break;
        }

        [UnityTest]
        public IEnumerator ClientRequestsStopAt1024AndResolvingOneFreesOneSlot()
        {
            var ids = new NetworkID[1025];
            for (int i = 0; i < ids.Length; i++)
                ids[i] = new NetworkID((ulong)(12000 + i));
            var local = _manager.localPlayer;
            Change(true, true, local, ids);
            var lastAccepted = Spawn(_server, ids[1023]);
            var overflow = Spawn(_server, ids[1024]);
            var ownership = _manager.GetModule<GlobalOwnershipModule>(true);
            ownership.PreFixedUpdate();
            Assert.AreEqual(local, lastAccepted.GetOwner(true));
            Assert.IsNull(overflow.GetOwner(true));

            Change(true, true, local, First, Second);
            var accepted = Spawn(_server, First);
            var rejected = Spawn(_server, Second);
            ownership.FixedUpdate();
            Assert.AreEqual(local, accepted.GetOwner(true));
            Assert.IsNull(rejected.GetOwner(true));
            yield break;
        }

        [UnityTest]
        public IEnumerator DelayedRequestChecksSceneMembershipAgainBeforeApplying()
        {
            var local = _manager.localPlayer;
            var scenes = _manager.GetModule<ScenePlayersModule>(true);
            Assert.IsTrue(scenes.IsPlayerInScene(local, _scene));
            Change(true, true, local, First);
            scenes.RemovePlayerFromScene(local, _scene);
            Assert.IsFalse(scenes.IsPlayerInScene(local, _scene));

            var late = Spawn(_server, First);
            _manager.GetModule<GlobalOwnershipModule>(true).PreFixedUpdate();
            Assert.IsNull(late.GetOwner(true));
            yield break;
        }

        [UnityTest]
        public IEnumerator ExpiredRequestsAreSkippedWhileFreshRequestsStillResolve()
        {
            Change(false, true, Remote, First, Second);
            float queuedAt = Time.time;
            yield return WaitFor(() => Time.time - queuedAt > 5f, "ownership timeout");
            Change(false, true, Remote, Third);
            var first = Spawn(_client, First);
            var second = Spawn(_client, Second);
            var third = Spawn(_client, Third);
            _clientOwnership.PreFixedUpdate();
            Assert.IsNull(first.GetOwner(false));
            Assert.IsNull(second.GetOwner(false));
            Assert.AreEqual(Remote, third.GetOwner(false));
        }
    }
}
