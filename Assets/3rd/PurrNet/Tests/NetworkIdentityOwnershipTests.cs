using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed partial class NetworkIdentityOwnershipTests
    {
        private static readonly NetworkID RootId = new(7101);
        private static readonly PlayerID Remote = new(999, false);
        private bool _runInBackground;
        private GameObject _host;
        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private SceneID _scene;
        private HierarchyV2 _server;
        private NetworkIdentityOwnershipProbe _root;

        [UnitySetUp]
        public IEnumerator StartHost()
        {
            _runInBackground = Application.runInBackground;
            _host = new GameObject("Identity ownership tests");
            _host.SetActive(false);
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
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

            _root = CreateProbe("Ownership root");
        }

        private static NetworkIdentityOwnershipProbe CreateProbe(string name)
        {
            var go = new GameObject(name);
            go.SetActive(false);
            var probe = go.AddComponent<NetworkIdentityOwnershipProbe>();
            probe.RecalculateDirectChildren();
            return probe;
        }

        [UnityTearDown]
        public IEnumerator StopHost()
        {
            try
            {
                if (_root)
                {
                    _root.onPhase = null;
                    _root.onChange = null;
                    _root.ResetIdentity();
                    Object.DestroyImmediate(_root.gameObject);
                }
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

        private void BindHost()
        {
            _root.SetID(RootId);
            _root.SetIdentity(_manager, _server, _scene, true, true);
            _root.TriggerSpawnEvent(true);
            _root.TriggerSpawnEvent(false);
        }

        [UnityTest]
        public IEnumerator ModuleControlFollowsConnectedOwnerChangesOnHost()
        {
            BindHost();
            var module = new NetworkModule();
            _root.RegisterModuleInternal("role", nameof(NetworkModule), module, true);
            Assert.IsTrue(module.isHost);
            var players = _manager.GetModule<PlayersManager>(true);
            var scenes = _manager.GetModule<ScenePlayersModule>(true);
            var ownership = new SceneOwnership(true);
            var bot = players.CreateBot();

            void CheckOwner(PlayerID owner, bool local)
            {
                Assert.IsTrue(ownership.GiveOwnership(_root, owner));
                _root.RecacheHasConnectedOwner();
                Assert.IsTrue(module.hasConnectedOwner);
                Assert.AreEqual(local, module.isOwner);
                Assert.AreEqual(local, module.isController);
                foreach (bool asServer in new[] { false, true })
                {
                    Assert.AreEqual(asServer, module.IsController(ownerHasAuthority: false, asServer: asServer));
                    Assert.AreEqual(local, module.IsController(ownerHasAuthority: true, asServer: asServer));
                }
            }

            try
            {
                if (!scenes.IsPlayerLoadedInScene(bot, _scene))
                    scenes.AddPlayerToScene(bot, _scene);
                CheckOwner(_manager.localPlayer, true);
                CheckOwner(bot, false);
                CheckOwner(_manager.localPlayer, true);
            }
            finally
            {
                players.KickPlayer(bot);
            }
            yield break;
        }

        [UnityTest]
        public IEnumerator NestedReceivedTransferOnlyAdmitsTheFinalOwner()
        {
            BindHost();
            var local = _manager.localPlayer;
            var server = new SceneOwnership(true);
            var visibility = new OwnerVisibilityProbe();
            _root.RegisterModuleInternal("visibility", nameof(OwnerVisibilityProbe), visibility, true);
            _root.TryAddObserver(local);
            _root.TryAddObserver(Remote);
            var replacement = new OwnershipChange { player = Remote, isAdding = true };
            var committed = new List<PlayerID>();
            _root.onChange = (_, next, _) =>
            {
                if (server.TryGetOwner(_root, out var current))
                    committed.Add(current);
                if (next == local)
                    server.ApplyReceivedChange(_root, replacement);
            };

            server.ApplyReceivedChange(_root, new OwnershipChange { player = local, isAdding = true });
            server.ApplyReceivedChange(_root, replacement);
            CollectionAssert.AreEqual(new[] { local, Remote }, committed);
            CollectionAssert.AreEqual(new[] { Remote }, visibility.added);
            Assert.AreEqual(Remote, _root.owner);
            Assert.IsEmpty(server.TryGetOwnedObjects(local));
            CollectionAssert.AreEqual(new[] { RootId }, server.TryGetOwnedObjects(Remote));
            yield break;
        }

        [DontPack]
        private sealed class OwnerVisibilityProbe : NetworkModule
        {
            public override bool ownerOnly => true;
            internal readonly List<PlayerID> added = new();
            public override void OnObserverAdded(PlayerID player) => added.Add(player);
        }

        [UnityTest]
        public IEnumerator SceneOwnershipKeepsBothIndexesAndRolesIndependent()
        {
            var server = new SceneOwnership(true);
            var client = new SceneOwnership(false);
            var local = _manager.localPlayer;
            Assert.IsFalse(server.GiveOwnership(_root, local));
            BindHost();
            Assert.IsTrue(client.GiveOwnership(_root, Remote));
            Assert.IsTrue(server.GiveOwnership(_root, local));
            Assert.AreEqual(local, _root.owner);
            Assert.AreEqual(local, _root.GetOwner(true));
            Assert.AreEqual(Remote, _root.GetOwner(false));
            CollectionAssert.AreEqual(new[] { RootId }, server.TryGetOwnedObjects(local));

            Assert.IsTrue(server.GiveOwnership(_root, Remote));
            Assert.IsTrue(server.GiveOwnership(_root, Remote));
            Assert.IsEmpty(server.TryGetOwnedObjects(local));
            CollectionAssert.AreEqual(new[] { RootId }, server.TryGetOwnedObjects(Remote));
            Assert.IsTrue(server.TryGetOwner(_root, out var current));
            Assert.AreEqual(Remote, current);

            Assert.IsTrue(server.RemoveOwnership(_root));
            Assert.IsFalse(server.RemoveOwnership(_root));
            Assert.IsFalse(server.TryGetOwner(_root, out _));
            Assert.IsEmpty(server.TryGetOwnedObjects(Remote));
            Assert.IsNull(_root.owner);
            Assert.IsTrue(client.TryGetOwner(_root, out current));
            Assert.AreEqual(Remote, current);
            Assert.AreEqual(Remote, _root.GetOwner(false));
            yield break;
        }

        [UnityTest]
        public IEnumerator SingleRoleDespawnPreservesBothIdsAndOwnersUntilPoolReset()
        {
            BindHost();
            var local = _manager.localPlayer;
            new SceneOwnership(true).GiveOwnership(_root, local);
            new SceneOwnership(false).GiveOwnership(_root, Remote);
            _root.RecacheHasConnectedOwner();
            Assert.IsTrue(_root.hasConnectedOwner);

            var despawns = new List<(bool server, bool active, PlayerID? owner)>();
            _root.onPhase = (phase, server) =>
            {
                if (phase == "despawn")
                    despawns.Add((server, _root.IsSpawned(server), _root.GetOwner(server)));
            };
            _root.TriggerDespawnEvent(false);
            Assert.IsTrue(_root.isSpawned);
            Assert.IsFalse(_root.IsSpawned(false));
            Assert.IsTrue(_root.IsSpawned(true));
            Assert.AreEqual(RootId, _root.GetNetworkID(true));
            Assert.AreEqual(RootId, _root.GetNetworkID(false));
            Assert.AreEqual(Remote, _root.GetOwner(false));
            Assert.AreEqual(local, _root.owner);
            Assert.IsTrue(_root.hasConnectedOwner);

            _root.ResetIdentity();
            CollectionAssert.AreEqual(new[] { (false, true, (PlayerID?)Remote), (true, true, (PlayerID?)local) }, despawns);
            Assert.IsTrue(_root.isInPool);
            Assert.IsFalse(_root.isSpawned);
            Assert.IsFalse(_root.hasConnectedOwner);
            foreach (bool server in new[] { true, false })
            {
                Assert.IsNull(_root.GetNetworkID(server));
                Assert.IsNull(_root.GetOwner(server));
            }
            yield break;
        }

        [UnityTest]
        public IEnumerator PreparingAsyncDestroyClearsIdsWithoutResettingRoles()
        {
            BindHost();
            new SceneOwnership(true).GiveOwnership(_root, Remote);
            new SceneOwnership(false).GiveOwnership(_root, _manager.localPlayer);
            _root.PrepareForAsyncDestroy();
            Assert.IsTrue(_root.isDestroyingAsync);
            Assert.IsTrue(_root.IsSpawned(true));
            Assert.IsTrue(_root.IsSpawned(false));
            Assert.IsNull(_root.GetNetworkID(true));
            Assert.IsNull(_root.GetNetworkID(false));
            Assert.AreEqual(Remote, _root.GetOwner(true));
            Assert.AreEqual(_manager.localPlayer, _root.GetOwner(false));
            yield break;
        }

        [UnityTest]
        public IEnumerator PromotionRestoresOwnerBeforeEarlySpawnAndRefreshesConnectionCache()
        {
            // Promote just this hierarchy so the fixture's live client remains untouched.
            var hierarchy = new HierarchyV2(_manager, _scene, _host.scene, _manager.scenePlayersModule,
                _manager.playerModule, false);
            var ownership = new SceneOwnership(false);
            var local = _manager.localPlayer;
            hierarchy.ManualEarlySpawn(_root, RootId);
            try
            {
                hierarchy.ManualFinalizeSpawn(_root);
                Assert.IsTrue(ownership.GiveOwnership(_root, local));
                Assert.AreEqual(local, _root.GetOwner(false));
                Assert.IsNull(_root.GetOwner(true));
                hierarchy.PromoteToServerModule();
                ownership.PromoteToServerModule(hierarchy);
                Assert.IsNull(_root.GetOwner(false));
                Assert.AreEqual(local, _root.GetOwner(true));

                var events = new List<(string phase, bool server, PlayerID? owner, bool connected)>();
                _root.onPhase = (phase, server) => events.Add((phase, server, _root.owner, _root.hasConnectedOwner));
                hierarchy.PostPromoteToServerModule();
                _root.TriggerOnOwnerDisconnected(local);
                _root.TriggerOnOwnerReconnected(local, true);

                CollectionAssert.AreEqual(new (string, bool, PlayerID?, bool)[]
                {
                    ("owner", false, local, true), ("despawn", false, local, true),
                    ("early", true, local, false), ("owner", true, local, true),
                    ("disconnect", true, local, false), ("spawn", true, local, true),
                    ("promote", true, local, true), ("disconnect", true, local, false),
                    ("reconnect", true, local, true)
                }, events);
                Assert.AreEqual(RootId, _root.id);
                Assert.IsTrue(_root.IsSpawned(true));
                Assert.IsFalse(_root.IsSpawned(false));
                Assert.IsTrue(ownership.RemoveOwnership(_root));
                Assert.IsNull(_root.GetOwner(true));
            }
            finally
            {
                _root.onPhase = null;
                hierarchy.ManualDespawn(_root);
            }
            yield break;
        }

        [UnityTest]
        public IEnumerator SceneReloadAllowsOwnershipChangesDuringReconnect()
        {
            var players = _manager.GetModule<PlayersManager>(true);
            var scenes = _manager.GetModule<ScenePlayersModule>(true);
            var ownership = _manager.GetModule<GlobalOwnershipModule>(true);
            var bot = players.CreateBot();
            var second = CreateProbe("Original ownership");
            var added = CreateProbe("Granted during reconnect");
            var probes = new[] { _root, second, added };
            var reconnected = new List<NetworkIdentity>();
            NetworkIdentity transferred = null;
            int postLoads = 0;

            void OnPostLoad(PlayerID player, SceneID scene, bool server)
            {
                if (player == bot && scene == _scene && server)
                    postLoads++;
            }

            try
            {
                scenes.RemovePlayerFromScene(bot, _scene);
                for (int i = 0; i < probes.Length; i++)
                {
                    var probe = probes[i];
                    _server.ManualEarlySpawn(probe, new NetworkID(RootId, (ulong)i));
                    _server.ManualFinalizeSpawn(probe);
                    probe.onPhase = (phase, _) =>
                    {
                        if (phase != "reconnect") return;
                        reconnected.Add(probe);
                        if (reconnected.Count != 1) return;
                        if (postLoads == 1)
                            ownership.GiveOwnership(added, bot);
                        else if (postLoads == 2)
                        {
                            transferred = probe == _root ? second : _root;
                            ownership.GiveOwnership(transferred, Remote, false, true);
                        }
                    };
                }

                ownership.GiveOwnership(_root, bot);
                ownership.GiveOwnership(second, bot);
                scenes.onPostPlayerLoadedScene += OnPostLoad;
                scenes.AddPlayerToScene(bot, _scene);
                CollectionAssert.AreEquivalent(new[] { _root, second }, reconnected);
                var originalOrder = reconnected.ToArray();
                Assert.IsNull(added.GetOwner(true));
                Assert.AreEqual(1, postLoads);

                scenes.RemovePlayerFromScene(bot, _scene);
                reconnected.Clear();
                scenes.AddPlayerToScene(bot, _scene);
                CollectionAssert.AreEqual(originalOrder, reconnected);
                Assert.AreEqual(bot, added.GetOwner(true));
                Assert.AreEqual(2, postLoads);

                scenes.RemovePlayerFromScene(bot, _scene);
                reconnected.Clear();
                scenes.AddPlayerToScene(bot, _scene);
                Assert.AreEqual(2, reconnected.Count);
                CollectionAssert.Contains(reconnected, added);
                CollectionAssert.DoesNotContain(reconnected, transferred);
                Assert.AreEqual(Remote, transferred.GetOwner(true));
                Assert.IsFalse(transferred.hasConnectedOwner);
                Assert.AreEqual(3, postLoads);
            }
            finally
            {
                scenes.onPostPlayerLoadedScene -= OnPostLoad;
                foreach (var probe in probes)
                {
                    probe.onPhase = null;
                    if (probe.isSpawned)
                        _server.ManualDespawn(probe);
                }
                Object.DestroyImmediate(second.gameObject);
                Object.DestroyImmediate(added.gameObject);
                players.KickPlayer(bot);
            }
            yield break;
        }

        [UnityTest]
        public IEnumerator OwnershipReentryDuringSceneUnloadKeepsTheNewOwnerConnected() =>
            TransferDuringDisconnect(true);

        [UnityTest]
        public IEnumerator OwnershipReentryDuringClientDepartureSkipsTransferredObjects() =>
            TransferDuringDisconnect(false);

        private IEnumerator TransferDuringDisconnect(bool server)
        {
            var players = _manager.GetModule<PlayersManager>(true);
            var client = _manager.GetModule<PlayersManager>(false);
            var scenes = _manager.GetModule<ScenePlayersModule>(true);
            var ownership = _manager.GetModule<GlobalOwnershipModule>(server);
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(server).TryGetHierarchy(_scene, out var hierarchy));
            var bot = players.CreateBot();
            var local = _manager.localPlayer;
            var second = CreateProbe("Second disconnect");
            var third = CreateProbe("Third disconnect");
            var probes = new[] { _root, second, third };
            var disconnected = new List<NetworkIdentity>();
            NetworkIdentity transferred = null;

            try
            {
                yield return WaitFor(() => client.IsValidPlayer(bot), "bot join");
                for (int i = 0; i < probes.Length; i++)
                {
                    var probe = probes[i];
                    hierarchy.ManualEarlySpawn(probe, new NetworkID(RootId, (ulong)i));
                    if (!server) hierarchy.ManualSetOwner(probe, bot);
                    hierarchy.ManualFinalizeSpawn(probe);
                    if (server) ownership.GiveOwnership(probe, bot);

                    probe.onPhase = (phase, _) =>
                    {
                        if (phase != "disconnect") return;
                        disconnected.Add(probe);
                        if (disconnected.Count != 1) return;
                        transferred = probe == _root ? second : _root;
                        if (server)
                            ownership.GiveOwnership(transferred, local, false, true);
                        else
                            ownership.ApplyManualOwner(transferred, local);
                    };
                }

                if (server)
                    scenes.RemovePlayerFromScene(bot, _scene);
                else
                {
                    players.KickPlayer(bot);
                    yield return WaitFor(() => !client.IsValidPlayer(bot), "bot departure");
                }

                Assert.NotNull(transferred);
                Assert.AreEqual(local, transferred.GetOwner(server));
                Assert.IsTrue(ownership.TryGetOwner(transferred, out var owner));
                Assert.AreEqual(local, owner);
                if (server) Assert.IsTrue(transferred.hasConnectedOwner);
                CollectionAssert.DoesNotContain(disconnected, transferred);
                CollectionAssert.AllItemsAreUnique(disconnected);
                Assert.AreEqual(2, disconnected.Count);
            }
            finally
            {
                foreach (var probe in probes)
                {
                    probe.onPhase = null;
                    if (probe.isSpawned)
                        hierarchy.ManualDespawn(probe);
                }
                Object.DestroyImmediate(second.gameObject);
                Object.DestroyImmediate(third.gameObject);
                if (players.IsValidPlayer(bot))
                    players.KickPlayer(bot);
            }
        }

        [UnityTest]
        public IEnumerator OwnershipReentryDuringBatchGrantSkipsSupersededChildCallbacks()
        {
            var child = CreateProbe("Transferred child");
            child.transform.SetParent(_root.transform);
            _root.RecalculateDirectChildren();
            _server.ManualEarlySpawn(_root, RootId);
            _server.ManualEarlySpawn(child, new NetworkID(7102));
            try
            {
                _server.ManualFinalizeSpawn(_root);
                _server.ManualFinalizeSpawn(child);
                var ownership = _manager.GetModule<GlobalOwnershipModule>(true);
                var local = _manager.localPlayer;
                var seen = new List<(PlayerID? from, PlayerID? to, PlayerID? current)>();
                child.onChange = (before, after, server) =>
                {
                    if (server) seen.Add((before, after, child.GetOwner(true)));
                };
                _root.onChange = (_, _, server) =>
                {
                    if (server) ownership.GiveOwnership(child, local, false, true);
                };

                ownership.GiveOwnership(_root, Remote, true, true);
                Assert.AreEqual(Remote, _root.GetOwner(true));
                Assert.AreEqual(local, child.GetOwner(true));
                Assert.IsTrue(child.hasConnectedOwner);
                CollectionAssert.AreEqual(new (PlayerID?, PlayerID?, PlayerID?)[] { (Remote, local, local) }, seen);
            }
            finally
            {
                _root.onChange = null;
                child.onChange = null;
                _server.ManualDespawn(child);
                _server.ManualDespawn(_root);
            }
            yield break;
        }

        [UnityTest]
        public IEnumerator OwnershipReentryDuringRemovalKeepsTheClientsNewGrant() =>
            RegrantWhileRemoving(false);

        [UnityTest]
        public IEnumerator OwnershipReentryDuringClearKeepsTheClientsNewGrant() =>
            RegrantWhileRemoving(true);

        private IEnumerator RegrantWhileRemoving(bool clear)
        {
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(false).TryGetHierarchy(_scene, out var client));
            var ownership = _manager.GetModule<GlobalOwnershipModule>(true);
            var receiver = _manager.GetModule<PlayersManager>(false);
            var sender = _manager.GetModule<PlayersManager>(true);
            var local = _manager.localPlayer;
            var child = CreateProbe("Regrant on removal");
            child.transform.SetParent(_root.transform);
            _root.RecalculateDirectChildren();
            var clientRoot = CreateProbe("Client grant");
            var clientChild = CreateProbe("Client removal");
            var childId = new NetworkID(7102);
            bool delivered = false;
            void AfterRemoval(PlayerID _, int marker, bool __) => delivered = marker == 7102;

            try
            {
                _server.ManualEarlySpawn(_root, RootId);
                _server.ManualEarlySpawn(child, childId);
                _server.ManualFinalizeSpawn(_root);
                _server.ManualFinalizeSpawn(child);
                client.ManualEarlySpawn(clientRoot, RootId);
                client.ManualEarlySpawn(clientChild, childId);
                client.ManualFinalizeSpawn(clientRoot);
                client.ManualFinalizeSpawn(clientChild);
                ownership.GiveOwnership(_root, Remote, true, true);
                yield return WaitFor(() => clientChild.GetOwner(false) == Remote && clientRoot.GetOwner(false) == Remote,
                    "initial client grant");

                child.onChange = (_, next, server) =>
                {
                    if (server && !next.HasValue)
                        ownership.GiveOwnership(_root, local, false, true);
                };
                receiver.Subscribe<int>(AfterRemoval);
                if (clear) ownership.ClearOwnerships(_root);
                else ownership.RemoveOwnership(_root, true);

                // The ordered marker comes after both the nested grant and the outer removal.
                sender.Send(local, 7102);
                yield return WaitFor(() => delivered, "ownership removal marker");
                Assert.AreEqual(local, _root.GetOwner(true));
                Assert.IsNull(child.GetOwner(true));
                Assert.IsNull(clientChild.GetOwner(false));
                Assert.AreEqual(local, clientRoot.GetOwner(false));
            }
            finally
            {
                receiver.Unsubscribe<int>(AfterRemoval);
                child.onChange = null;
                if (clientChild.isSpawned) client.ManualDespawn(clientChild);
                if (clientRoot.isSpawned) client.ManualDespawn(clientRoot);
                if (child.isSpawned) _server.ManualDespawn(child);
                if (_root.isSpawned) _server.ManualDespawn(_root);
                Object.DestroyImmediate(clientChild.gameObject);
                Object.DestroyImmediate(clientRoot.gameObject);
            }
        }

        [UnityTest]
        public IEnumerator BatchGrantAndTransferUpdateBothIndexesBeforeFirstCallbackButRemovalIsPerIdentity()
        {
            var childObject = new GameObject("Ownership child");
            childObject.SetActive(false);
            childObject.transform.SetParent(_root.transform);
            var child = childObject.AddComponent<NetworkIdentity>();
            _root.RecalculateDirectChildren();
            child.RecalculateDirectChildren();
            _server.ManualEarlySpawn(_root, RootId);
            _server.ManualEarlySpawn(child, new NetworkID(7102));
            try
            {
                _server.ManualFinalizeSpawn(_root);
                _server.ManualFinalizeSpawn(child);
                var ownership = _manager.GetModule<GlobalOwnershipModule>(true);
                var local = _manager.localPlayer;
                var observed = new List<(PlayerID? before, PlayerID? after, PlayerID? owner, PlayerID? child,
                    PlayerID? indexed, bool connected, bool childConnected)>();
                _root.onChange = (before, after, server) =>
                {
                    if (!server) return;
                    PlayerID? indexed = ownership.TryGetOwner(child, out var player) ? player : (PlayerID?)null;
                    observed.Add((before, after, _root.GetOwner(true), child.GetOwner(true), indexed,
                        _root.hasConnectedOwner, child.hasConnectedOwner));
                };

                ownership.GiveOwnership(_root, local, true, true);
                Assert.IsTrue(child.hasConnectedOwner);
                ownership.GiveOwnership(_root, Remote, true, true);
                Assert.IsFalse(child.hasConnectedOwner);
                ownership.RemoveOwnership(_root, true);
                CollectionAssert.AreEqual(new (PlayerID?, PlayerID?, PlayerID?, PlayerID?, PlayerID?, bool, bool)[]
                {
                    (null, local, local, local, local, true, false),
                    (local, Remote, Remote, Remote, Remote, false, true),
                    (Remote, null, null, Remote, Remote, false, false)
                }, observed);
                Assert.IsFalse(ownership.TryGetOwner(child, out _));
                Assert.IsNull(child.GetOwner(true));
            }
            finally
            {
                _root.onChange = null;
                _server.ManualDespawn(child);
                _server.ManualDespawn(_root);
            }
            yield break;
        }
    }
}
