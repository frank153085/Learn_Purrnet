using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed partial class NetworkManagerHostSmokeTests
    {
        private bool _runInBackground;
        private GameObject _host;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private NetworkManager manager;

        [UnitySetUp]
        public IEnumerator CreateManager()
        {
            _runInBackground = Application.runInBackground;
            _host = new GameObject("PurrNet local host smoke test");
            _host.SetActive(false);
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;

            var transport = _host.AddComponent<LocalTransport>();
            manager = _host.AddComponent<NetworkManager>();
            manager.startServerFlags = StartFlags.None;
            manager.startClientFlags = StartFlags.None;
            manager.transport = transport;
            manager.SetNetworkRules(_rules);
            manager.SetPrefabProvider(_prefabs);
            _host.SetActive(true);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator DestroyManager()
        {
            try
            {
                if (manager.isPromotingToServer || manager.isTranferingToNewServer)
                {
                    manager.CancelHostMigration();
                    yield return WaitFor(manager, () => !manager.isPromotingToServer && !manager.isTranferingToNewServer,
                        "migration cancellation");
                }
                if (manager.isClientStatePreservedForHostMigration)
                    manager.ReleaseClientStateForHostMigration();
                if (manager.isClient)
                    manager.StopClient();
                if (manager.isServer)
                    manager.StopServer();
                yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected &&
                    manager.serverState == ConnectionState.Disconnected, "test teardown");
            }
            finally
            {
                NetworkPoolManager.RemovePool(_prefabs);
                Object.Destroy(_host);
                Object.Destroy(_prefabs);
                Object.Destroy(_rules);
                Application.runInBackground = _runInBackground;
            }
            yield return null;
        }

        private IEnumerator WaitForHost(string phase) =>
            WaitFor(manager, () => manager.isHost && manager.isLocalPlayerReady &&
                manager.playerCount == 1 && manager.GetModule<PlayersManager>(false).players.Count == 1 &&
                manager.TryGetSceneID(_host.scene, out var scene) &&
                manager.scenePlayersModule.IsPlayerLoadedInScene(manager.localPlayer, scene), phase);

        [UnityTest]
        public IEnumerator StaticSendsUseTheExpectedHostBatchAfterTheServerHook()
        {
            manager.StartHost();
            yield return WaitForHost("static RPC batches");
            var server = manager.GetModule<RPCModule>(true);
            var client = manager.GetModule<RPCModule>(false);
            using var payload = BitPackerPool.Get();
            payload.WriteBits(5, 3);
            var packet = new StaticRPCPacket { data = new BitData(payload) };
            int calls = 0;
            bool queuedBeforeHook = false;
            void BeforeSend()
            {
                calls++;
                queuedBeforeHook |= server.hasPendingBatchedRPCs || client.hasPendingBatchedRPCs;
            }

            void Check(RPCSignature signature, bool toServer, bool toClient)
            {
                signature.channel = Channel.ReliableOrdered;
                int previous = calls;
                RPCModule.SendStaticRPC(packet, signature);
                Assert.AreEqual(previous + 1, calls);
                Assert.IsFalse(queuedBeforeHook);
                Assert.AreEqual(toServer, client.hasPendingBatchedRPCs, signature.type.ToString());
                Assert.AreEqual(toClient, server.hasPendingBatchedRPCs, signature.type.ToString());
                // Discard the synthetic payload before the next send or network tick.
                server.TransferToNewServer();
                client.TransferToNewServer();
            }

            manager.onBeforeServerRpc += BeforeSend;
            try
            {
                Check(new RPCSignature { type = RPCType.ServerRPC }, true, false);
                Check(new RPCSignature { type = RPCType.ServerRPC, runLocally = true }, false, false);
                Check(new RPCSignature { type = RPCType.ObserversRPC }, false, true);
                Check(new RPCSignature { type = RPCType.ObserversRPC, excludeSender = true }, false, false);
                Check(new RPCSignature { type = RPCType.ObserversRPC, runLocally = true }, false, false);
                Check(new RPCSignature { type = RPCType.ObserversRPC, excludeSender = true,
                    targetPlayer = manager.localPlayer }, false, true);
                Check(new RPCSignature { type = RPCType.ObserversRPC, runLocally = true,
                    targetPlayerList = new[] { manager.localPlayer } }, false, true);
                Check(new RPCSignature { type = RPCType.TargetRPC, targetPlayer = PlayerID.Server }, true, false);
                Check(new RPCSignature { type = RPCType.TargetRPC, targetPlayer = manager.localPlayer }, false, true);
            }
            finally
            {
                manager.onBeforeServerRpc -= BeforeSend;
                server.TransferToNewServer();
                client.TransferToNewServer();
            }
        }

        [UnityTest]
        public IEnumerator SpawnedTransformKeepsQueuedSamplesAcrossStrategyChanges()
        {
            manager.tickRate = 60;
            manager.StartHost();
            yield return WaitForHost("transform spawn");
            Assert.IsTrue(manager.TryGetSceneID(_host.scene, out var scene));
            Assert.IsTrue(manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(scene, out var hierarchy));

            var go = new GameObject("Buffered transform");
            go.SetActive(false);
            var nt = go.AddComponent<NetworkTransform>();
            try
            {
                nt.PreparePrefabInfo(7, 0, false, false);
                nt.SetSyncStrategy(new NetworkTransformSyncStrategy { maxSendInterval = 0.3f });
                hierarchy.ManualEarlySpawn(nt, new NetworkID(701));
                hierarchy.ManualFinalizeSpawn(nt);
                Assert.AreEqual(18, nt.adaptiveSendSpacing);

                nt.ApplyAdaptiveSample(nt.capturedState, null);
                Assert.AreEqual(1, nt.ticksBehind);
                nt.adaptiveSync = false;
                Assert.AreEqual(18, nt.adaptiveSendSpacing);
                Assert.AreEqual(1, nt.ticksBehind);
                nt.adaptiveSync = true;
                Assert.AreEqual(1, nt.ticksBehind);

                nt.ClearInterpolation(Vector3.zero, Quaternion.identity, Vector3.one);
                Assert.AreEqual(0, nt.ticksBehind);
                nt.SetSyncStrategy(new NetworkTransformSyncStrategy { maxSendInterval = 0f });
                Assert.AreEqual(2, nt.adaptiveSendSpacing);
                nt.SetSyncStrategy(new NetworkTransformSyncStrategy { maxSendInterval = 1f });
                Assert.AreEqual(NetworkTransformCaptureHistory.Capacity - 2, nt.adaptiveSendSpacing);
            }
            finally
            {
                if (nt.isSpawned)
                    hierarchy.ManualDespawn(nt);
                Object.Destroy(go);
            }
        }

        [UnityTest]
        public IEnumerator LocalHostRebindsBothRolesAfterRestart()
        {
            int ids = 0;
            var joins = new int[2];
            var loads = new int[2];
            var ticks = new int[2];
            manager.onLocalPlayerReceivedID += player => ids++;
            manager.onPlayerJoined += (player, reconnect, server) => joins[server ? 0 : 1]++;
            manager.onPlayerLoadedScene += (player, scene, server) => loads[server ? 0 : 1]++;
            manager.onTick += server => ticks[server ? 0 : 1]++;

            TickManager previousServer = null, previousClient = null;
            for (int run = 1; run <= 2; run++)
            {
                manager.StartHost();
                yield return WaitForHost($"host login and scene load #{run}");

                Assert.That(ids, Is.EqualTo(run));
                CollectionAssert.AreEqual(new[] { run, run }, joins, "player join callbacks");
                CollectionAssert.AreEqual(new[] { run, run }, loads, "scene load callbacks");
                var serverTicks = manager.GetModule<TickManager>(true);
                var clientTicks = manager.GetModule<TickManager>(false);
                Assert.That(serverTicks, Is.Not.SameAs(previousServer));
                Assert.That(clientTicks, Is.Not.SameAs(previousClient));
                Assert.That(serverTicks, Is.Not.SameAs(clientTicks));
                Assert.That(manager.tickModule, Is.SameAs(serverTicks));
                Assert.That(manager.deltaModule, Is.SameAs(manager.GetModule<DeltaModule>(true)));
                Assert.That(manager.playerModule, Is.SameAs(manager.GetModule<PlayersManager>(true)));
                Assert.That(manager.sceneModule, Is.SameAs(manager.GetModule<ScenesModule>(true)));
                Assert.That(manager.scenePlayersModule, Is.SameAs(manager.GetModule<ScenePlayersModule>(true)));
                foreach (bool server in new[] { true, false })
                {
                    Assert.That(manager.GetConnectionBroadcaster(server),
                        Is.SameAs(manager.GetModule<BroadcastModule>(server)));
                    Assert.IsTrue(manager.TryGetRpcModule(server, out var rpc));
                    Assert.That(rpc, Is.SameAs(manager.GetModule<RPCModule>(server)));
                }

                int startServer = ticks[0], startClient = ticks[1];
                int directServer = 0, directClient = 0;
                serverTicks.onTick += () => directServer++;
                clientTicks.onTick += () => directClient++;
                yield return WaitFor(manager, () => directServer >= 2 && directClient >= 2, $"ticks #{run}");
                Assert.That(ticks[0] - startServer, Is.EqualTo(directServer), "server tick forwarding");
                Assert.That(ticks[1] - startClient, Is.EqualTo(directClient), "client tick forwarding");
                previousServer = serverTicks;
                previousClient = clientTicks;

                manager.StopClient();
                manager.StopServer();
                yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected &&
                    manager.serverState == ConnectionState.Disconnected, $"cleanup #{run}");
                Assert.IsTrue(manager.isOffline);
                Assert.IsFalse(manager.isLocalPlayerReady);
                Assert.IsNull(manager.tickModule);
                Assert.IsNull(manager.deltaModule);
                Assert.IsNull(manager.playerModule);
                Assert.IsNull(manager.sceneModule);
                Assert.IsNull(manager.scenePlayersModule);
                foreach (bool server in new[] { true, false })
                {
                    Assert.IsFalse(manager.HasModule<TickManager>(server));
                    Assert.IsFalse(manager.TryGetRpcModule(server, out _));
                }
            }
        }

        [UnityTest]
        public IEnumerator ReceiveNowDefersOrdinaryPacketsAndRejectsNestedReceives()
        {
            manager.StartHost();
            yield return WaitForHost("login");

            var client = manager.GetConnectionBroadcaster(false);
            var server = manager.GetConnectionBroadcaster(true);
            var order = new List<int>();
            server.RegisterImmediateType<int>();
            server.Subscribe<uint>((conn, value, asServer) => order.Add((int)value));
            server.Subscribe<int>((conn, value, asServer) =>
            {
                order.Add(value);
                if (value == 1)
                {
                    manager.ReceiveNow();
                    order.Add(-1);
                }
            });

            client.SendToServer(3u);
            client.SendToServer(1);
            client.SendToServer(2);
            manager.ReceiveNow();
            CollectionAssert.AreEqual(new[] { 1, -1, 2 }, order);

            yield return WaitFor(manager, () => order.Count >= 4, "next network tick");
            CollectionAssert.AreEqual(new[] { 1, -1, 2, 3 }, order);
        }

        [UnityTest]
        public IEnumerator DuplicateSubscriptionsKeepOneCallbackPerRoleAcrossRestart()
        {
            var server = new List<int>();
            var client = new List<int>();
            void First(PlayerID _, int value, bool asServer) => (asServer ? server : client).Add(value);
            void Last(PlayerID _, int value, bool asServer) => (asServer ? server : client).Add(-value);

            manager.Subscribe<int>(First);
            manager.Subscribe<int>(Last);
            manager.Subscribe<int>(First, false);
            for (int run = 1; run <= 2; run++)
            {
                manager.StartHost();
                yield return WaitForHost($"subscription login #{run}");
                if (run == 1)
                    manager.Subscribe<int>(First, true);

                manager.SendToServer(run);
                manager.Send(manager.localPlayer, run);
                yield return WaitFor(manager, () => server.Contains(-run) && client.Contains(-run), "both broadcasts");

                manager.StopClient();
                manager.StopServer();
                yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected &&
                    manager.serverState == ConnectionState.Disconnected, $"subscription cleanup #{run}");
            }

            CollectionAssert.AreEqual(new[] { 1, -1, 2, -2 }, server);
            CollectionAssert.AreEqual(new[] { 1, -1, 2, -2 }, client);
        }

        [UnityTest]
        public IEnumerator UnsubscribeRemovesRepeatedLiveBroadcastRegistration()
        {
            manager.StartHost();
            yield return WaitForHost("login");

            var received = new List<int>();
            void Removed(PlayerID _, int value, bool server) => received.Add(-value);
            manager.Subscribe<int>(Removed, true);
            manager.Subscribe<int>((_, value, _) => received.Add(value), true);
            manager.Subscribe<int>(Removed, true);
            manager.Unsubscribe<int>(Removed, true);

            manager.SendToServer(1);
            yield return WaitFor(manager, () => received.Contains(1), "server broadcast");
            CollectionAssert.AreEqual(new[] { 1 }, received);
        }

        [UnityTest]
        public IEnumerator ResetDetachesManagerSubscriptionsAndPreservesDirectCallbackOrder()
        {
            manager.StartHost();
            yield return WaitForHost("login");

            var received = new List<int>();
            void Shared(PlayerID _, int value, bool server) => received.Add(value);
            void ManagerOnly(PlayerID _, int value, bool server) => received.Add(value * 10);
            var direct = manager.GetModule<PlayersBroadcaster>(true);
            direct.Subscribe<int>(Shared);
            direct.Subscribe<int>((_, value, _) => received.Add(-value));
            direct.Subscribe<int>(Shared);
            manager.Subscribe<int>(Shared, true);
            manager.Subscribe<int>((_, _, _) => received.Add(0), true);
            manager.ResetInternalState();
            manager.Unsubscribe<int>(Shared, true);
            manager.Subscribe<int>(ManagerOnly, true);
            direct.Unsubscribe<int>(ManagerOnly);

            manager.SendToServer(1);
            yield return WaitFor(manager, () => received.Contains(-1), "direct broadcast");
            CollectionAssert.AreEqual(new[] { 1, -1, 1, 10 }, received);
        }

        [UnityTest]
        public IEnumerator HostSubscriptionsPreserveRoleOrderAndReplayBroadcastsOnRestart()
        {
            var starts = new List<string>();
            var received = new List<int>();
            manager.onNetworkStartedSimple += _ => starts.Add("first");
            manager.onNetworkStarted += (_, server) => starts.Add(server ? "server" : "client");
            manager.RegisterEvents((_, server) => starts.Add(server ? "registered server" : "registered client"), null);

            void Removed(PlayerID _, int value, bool server) => received.Add(-value);
            manager.Subscribe<int>(Removed, true);
            manager.Subscribe<int>((_, value, _) => received.Add(value), true);
            manager.Subscribe<int>(Removed, true);
            manager.Unsubscribe<int>(Removed, true);

            for (int run = 1; run <= 2; run++)
            {
                starts.Clear();
                manager.StartHost();
                yield return WaitForHost("subscription replay");
                CollectionAssert.AreEqual(new[] { "first", "server", "registered server", "client", "registered client" }, starts);
                manager.SendToServer(run);
                yield return WaitFor(manager, () => received.Count >= run, "server broadcast");
                manager.StopClient();
                manager.StopServer();
                yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected &&
                    manager.serverState == ConnectionState.Disconnected, "subscription cleanup");
            }

            CollectionAssert.AreEqual(new[] { 1, 2 }, received);
        }

        [UnityTest]
        public IEnumerator PromotionRosterRemovesReturningPlayersBeforeCallbacksAndSettlesOnce()
        {
            manager.StartHost();
            yield return WaitForHost("login");
            var roster = new NetworkManager.HostMigrationRoster(manager);
            var local = manager.localPlayer;
            roster.Capture(null);
            CollectionAssert.AreEqual(new[] { local }, roster.pending);

            var events = new List<string>();
            manager.onHostMigrationPlayerReturned += player =>
            {
                events.Add(roster.Contains(player) ? "pending" : "returned");
                roster.Depart(player);
            };
            manager.onHostMigrationPlayerDeparted += _ => events.Add("departed");
            manager.onHostMigrationRosterSettled += () => events.Add("settled");
            roster.Start();
            roster.Returned(local);
            roster.Returned(local);
            roster.Start();
            yield return null;

            CollectionAssert.AreEqual(new[] { "returned", "settled" }, events);
            Assert.IsEmpty(roster.pending);
        }

        [UnityTest]
        public IEnumerator ConsensusRejectsStaleCallbacksAndOrdersSameTickRejoins()
        {
            var transport = new GameObject("Detached consensus relay");
            transport.SetActive(false);
            transport.transform.SetParent(_host.transform);
            var relay = transport.AddComponent<PurrTransport>();
            var room = new NetworkManager.ConsensusSession(manager);
            var events = new List<string>();
            manager.onPlayerJoined += (_, returning, _) => events.Add(returning ? "return" : "join");
            manager.onPlayerLeft += (_, _) => events.Add("leave");

            room.Begin(relay, true, false, "first", 8000, default);
            int previous = room.Request(false).serial;
            room.Stop();
            room.Begin(relay, false, false, "second", 8000, (new Uri("https://example.invalid"), "test", "na"));
            Assert.Zero(room.Request(false).serial, "only routed adapters can claim this room");
            int current = room.Request(true).serial;
            Assert.AreNotEqual(previous, current);
            room.Apply(previous, 1, 1);
            room.End(previous, DisconnectReason.ClientRequest);
            Assert.AreEqual(ConnectionState.Connecting, relay.clientState);
            Assert.IsEmpty(room.players);

            room.Apply(current, 1, 0x03);
            room.Apply(current, 1, 0x0203);
            CollectionAssert.AreEqual(new[] { "join", "join", "leave", "return" }, events);
            Assert.AreEqual(2, room.players.Count);
            room.Stop();
            Assert.AreEqual(ConnectionState.Disconnected, relay.clientState);
            Assert.IsNull(room.players);
            Assert.IsNull(room.localPlayer);
            yield return null;
        }

        [UnityTest]
        public IEnumerator ServerShutdownExposesPreservedClientDeltaUntilRelease()
        {
            manager.StartHost();
            yield return WaitForHost("login");
            var clientDelta = manager.GetModule<DeltaModule>(false);
            Assert.That(manager.deltaModule, Is.Not.SameAs(clientDelta));

            manager.PreserveClientStateForHostMigration();
            manager.StopClient();
            manager.StopServer();
            yield return WaitFor(manager, () => manager.serverState == ConnectionState.Disconnected &&
                manager.clientState == ConnectionState.Disconnected, "server teardown with preserved client");
            Assert.That(manager.deltaModule, Is.SameAs(clientDelta));

            manager.ReleaseClientStateForHostMigration();
            yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected, "client cleanup");
            Assert.IsNull(manager.deltaModule);
        }

        [UnityTest]
        public IEnumerator DisconnectListenerCanPreserveAndReleaseTheClientWithoutHoldingTheServer()
        {
            manager.StartHost();
            yield return WaitForHost("listener preservation");
            var players = manager.GetModule<PlayersManager>(false);
            void Preserve(ConnectionState state)
            {
                if (state == ConnectionState.Disconnected)
                    manager.PreserveClientStateForHostMigration();
            }

            manager.onClientConnectionState += Preserve;
            try
            {
                manager.StopClient();
                manager.StopServer();
                yield return WaitFor(manager, () => !manager.HasModule<PlayersManager>(true), "server released");
                Assert.AreSame(players, manager.GetModule<PlayersManager>(false));
                Assert.AreEqual(ConnectionState.Disconnected, manager.clientState);

                manager.ReleaseClientStateForHostMigration();
                Assert.AreEqual(ConnectionState.Disconnecting, manager.clientState);
                manager.PreserveClientStateForHostMigration();
                yield return null;
                Assert.AreSame(players, manager.GetModule<PlayersManager>(false));
                Assert.AreEqual(ConnectionState.Disconnected, manager.clientState);
                manager.ReleaseClientStateForHostMigration();
                yield return WaitFor(manager, () => !manager.HasModule<PlayersManager>(false), "client released");
            }
            finally
            {
                manager.onClientConnectionState -= Preserve;
            }
        }

        [UnityTest]
        public IEnumerator PreservedClientSurvivesDisconnectUntilReleased()
        {
            manager.StartHost();
            yield return WaitForHost("login");
            var client = manager.GetModule<PlayersManager>(false);
            var server = manager.GetModule<PlayersManager>(true);

            manager.PreserveClientStateForHostMigration();
            manager.StopClient();
            uint tick = manager.tickModule.localTick;
            yield return WaitFor(manager, () => manager.tickModule.localTick != tick, "cleanup while preserved");

            Assert.IsTrue(manager.isClientStatePreservedForHostMigration);
            Assert.That(manager.clientState, Is.EqualTo(ConnectionState.Disconnected));
            Assert.That(manager.GetModule<PlayersManager>(false), Is.SameAs(client));

            manager.ReleaseClientStateForHostMigration();
            Assert.That(manager.clientState, Is.EqualTo(ConnectionState.Disconnecting));
            yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected, "client cleanup");
            Assert.IsFalse(manager.isClientStatePreservedForHostMigration);
            Assert.IsFalse(manager.HasModule<PlayersManager>(false));
            Assert.That(manager.GetModule<PlayersManager>(true), Is.SameAs(server));
        }

        private IEnumerator PreserveClientAndStopHost()
        {
            manager.StartHost();
            yield return WaitForHost("initial host login");
            manager.PreserveClientStateForHostMigration();
            manager.StopClient();
            manager.StopServer();
            yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected &&
                manager.serverState == ConnectionState.Disconnected, "preserve the client before promotion");
        }

        [UnityTest]
        public IEnumerator PromotionKeepsTheClientModulesUntilListenSucceeds()
        {
            var probe = _host.AddComponent<PromotionListenProbe>();
            manager.transport = probe;
            yield return PreserveClientAndStopHost();
            var players = manager.GetModule<PlayersManager>(false);
            var delta = manager.GetModule<DeltaModule>(false);
            var scenes = manager.GetModule<ScenesModule>(false);
            var ticks = manager.GetModule<TickManager>(false);

            probe.rejectListen = true;
            manager.keepClientStateOnFailedHostMigration = true;
            manager.PromoteToServer();
            yield return WaitFor(manager, () => probe.rejectedAttempts >= 2, "retry failed listen");
            Assert.IsTrue(manager.isPromotingToServer);
            Assert.IsFalse(manager.HasModule<PlayersManager>(true));
            Assert.AreSame(players, manager.GetModule<PlayersManager>(false));

            manager.CancelHostMigration();
            yield return WaitFor(manager, () => !manager.isPromotingToServer &&
                manager.isClientStatePreservedForHostMigration, "abort and preserve");
            Assert.AreSame(delta, manager.GetModule<DeltaModule>(false));

            probe.rejectListen = false;
            manager.PromoteToServer();
            yield return WaitForHost("new host login");
            Assert.IsTrue(manager.isPromotedHost);
            Assert.AreSame(players, manager.GetModule<PlayersManager>(true));
            Assert.AreSame(delta, manager.GetModule<DeltaModule>(true));
            Assert.AreSame(scenes, manager.GetModule<ScenesModule>(true));
            Assert.AreSame(ticks, manager.GetModule<TickManager>(true));
            Assert.AreNotSame(players, manager.GetModule<PlayersManager>(false));
        }

        [UnityTest]
        public IEnumerator CancelledPromotionWithoutPreservationReleasesClientBeforeRestart()
        {
            var probe = _host.AddComponent<PromotionListenProbe>();
            manager.transport = probe;
            yield return PreserveClientAndStopHost();
            var oldClient = manager.GetModule<PlayersManager>(false);

            probe.rejectListen = true;
            manager.keepClientStateOnFailedHostMigration = false;
            manager.PromoteToServer();
            yield return WaitFor(manager, () => probe.rejectedAttempts > 0, "reject listen");
            manager.CancelHostMigration();
            yield return WaitFor(manager, () => !manager.isPromotingToServer &&
                !manager.HasModule<PlayersManager>(false) && !manager.HasModule<PlayersManager>(true),
                "discard preserved modules");
            Assert.IsFalse(manager.isClientStatePreservedForHostMigration);

            probe.rejectListen = false;
            manager.StartHost();
            yield return WaitForHost("ordinary restart");
            Assert.AreNotSame(oldClient, manager.GetModule<PlayersManager>(true));
            Assert.AreNotSame(oldClient, manager.GetModule<PlayersManager>(false));
        }

        [UnityTest]
        public IEnumerator LocalStopAndKickAreConsumedOncePerDisconnect()
        {
            var events = new List<ClientDisconnectInfo>();
            manager.onClientDisconnected += events.Add;
            manager.StartHost();
            yield return WaitForHost("first login");

            manager.MarkClientKicked();
            manager.StopClient();
            yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected, "local stop");
            Assert.AreEqual(1, events.Count);
            Assert.IsTrue(events[0].wasLocalRequest);
            Assert.IsTrue(events[0].wasKicked);

            manager.StartClient();
            yield return WaitForHost("login after kick");
            _host.GetComponent<LocalTransport>().Disconnect();
            yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected,
                "transport disconnect");
            Assert.AreEqual(2, events.Count);
            Assert.IsFalse(events[1].wasLocalRequest);
            Assert.IsFalse(events[1].wasKicked);
        }

        [UnityTest]
        public IEnumerator RpcDisconnectDetachesPendingRequestsBeforeReentrantRestart()
        {
            manager.StartHost();
            yield return WaitForHost("initial RPC session");
            var client = manager.GetModule<RpcRequestResponseModule>(false);
            var server = manager.GetModule<RpcRequestResponseModule>(true);
            var serverTask = server.GetNextId(PlayerID.Server, 60, out var serverRequest);
            var first = client.GetNextId(PlayerID.Server, 60, out _);
            var second = client.GetNextId<int>(PlayerID.Server, -1, out _);
            int completions = 0;
            Task reentrant = null;
            var restart = first.ContinueWith(_ =>
            {
                completions++;
                client.FixedUpdate(); // Must not turn the second disconnect into a timeout.
                client.EndSession();
                reentrant = client.GetNextId(null, 60, out var ignored);
                manager.StartClient();
            }, TaskContinuationOptions.ExecuteSynchronously);
            bool endedBeforeNotification = false;
            manager.onClientConnectionState += state =>
            {
                if (state == ConnectionState.Disconnected)
                    endedBeforeNotification = first.IsFaulted && second.IsFaulted;
            };

            manager.StopClient();
            Assert.IsTrue(endedBeforeNotification);
            Assert.AreEqual(TaskStatus.RanToCompletion, restart.Status, restart.Exception?.ToString());
            AssertDisconnected(first, PlayerID.Server);
            AssertDisconnected(second, PlayerID.Server);
            AssertDisconnected(reentrant, PlayerID.Server);
            Assert.IsFalse(serverTask.IsCompleted, "the server still has its own session");
            var info = new RPCInfo { manager = manager, sender = PlayerID.Server, asServer = true };
            RpcRequestResponseModule.CompleteRequestWithEmptyResponse(Task.CompletedTask, info, serverRequest.id, manager);
            Assert.AreEqual(TaskStatus.RanToCompletion, serverTask.Status);

            yield return WaitForHost("restart from the RPC continuation");
            Assert.AreNotSame(client, manager.GetModule<RpcRequestResponseModule>(false));
            Assert.AreEqual(1, completions);
        }

        private static void AssertDisconnected(Task task, PlayerID target)
        {
            Assert.AreEqual(TaskStatus.Faulted, task.Status);
            var failure = task.Exception.GetBaseException();
            Assert.IsInstanceOf<RpcTargetDisconnectedException>(failure);
            Assert.AreEqual(target, ((RpcTargetDisconnectedException)failure).target);
        }

        [UnityTest]
        public IEnumerator RpcLateResponsesAndRejectionsCannotMatchAfterSameConnectionIdRestart()
        {
            manager.StartHost();
            yield return WaitForHost("first RPC login");
            var connection = manager.clientToServerConn;
            var client = manager.GetModule<RpcRequestResponseModule>(false);
            var old = client.GetNextId(PlayerID.Server, 60, out var previous);
            _host.GetComponent<LocalTransport>().Disconnect();
            AssertDisconnected(old, PlayerID.Server);
            manager.StartClient();
            yield return WaitForHost("second RPC login");
            Assert.AreEqual(connection, manager.clientToServerConn);
            var current = manager.GetModule<RpcRequestResponseModule>(false);
            var pending = current.GetNextId(PlayerID.Server, 60, out var next);
            Assert.AreNotEqual(previous.id, next.id);

            var receiver = manager.GetModule<PlayersManager>(false);
            var sender = manager.GetModule<PlayersManager>(true);
            int received = 0;
            receiver.Subscribe<RpcResponse>((_, _, _) => received++);
            receiver.Subscribe<RpcRejection>((_, _, _) => received++);
            receiver.Subscribe<ImmediateRpcResponse>((_, _, _) => received++);
            receiver.Subscribe<ImmediateRpcRejection>((_, _, _) => received++);
            var response = new RpcResponse { id = previous.id, data = ByteData.empty };
            var rejection = new RpcRejection { id = previous.id, error = RpcError.ServerRequired };
            sender.Send(manager.localPlayer, response);
            sender.Send(manager.localPlayer, rejection);
            sender.Send(manager.localPlayer, new ImmediateRpcResponse { response = response });
            sender.Send(manager.localPlayer, new ImmediateRpcRejection { rejection = rejection });
            yield return WaitFor(manager, () => received == 4, "all four stale packets delivered");
            Assert.IsFalse(pending.IsCompleted);
            AssertDisconnected(old, PlayerID.Server);

            sender.Send(manager.localPlayer, new RpcResponse { id = next.id, data = ByteData.empty });
            yield return WaitFor(manager, () => pending.IsCompleted, "current response");
            Assert.AreEqual(TaskStatus.RanToCompletion, pending.Status);
        }

        // Some transports signal a lost connection before updating their state.
        private sealed class LossFirstTransport : LocalTransport, ITransport
        {
            public new event OnDisconnected onDisconnected;
            public void Lose(Connection connection) =>
                onDisconnected?.Invoke(connection, DisconnectReason.Timeout, false);
        }

        [UnityTest]
        public IEnumerator RpcPreservationEndsAtFirstLossBeforeDeferredResponsesAndRelease()
        {
            var transport = _host.AddComponent<LossFirstTransport>();
            manager.transport = transport;
            manager.StartHost();
            yield return WaitForHost("login before connection loss");
            var client = manager.GetModule<RpcRequestResponseModule>(false);
            var pending = client.GetNextId(PlayerID.Server, 60, out var request);
            var target = new PlayerID(77, false);
            var forwarded = client.GetNextId<int>(target, 60, out _);
            var broadcast = manager.GetModule<BroadcastModule>(false);
            broadcast.SetDeferNonImmediate(true);
            int received = 0;
            manager.GetModule<PlayersManager>(false).Subscribe<RpcResponse>((_, _, _) => received++);
            manager.GetModule<PlayersManager>(true).Send(manager.localPlayer,
                new RpcResponse { id = request.id, data = ByteData.empty });
            transport.ReceiveMessages(0);
            manager.PreserveClientStateForHostMigration();
            Assert.Zero(received);
            Assert.IsFalse(pending.IsCompleted);

            var connection = manager.clientToServerConn.Value;
            transport.Lose(connection);
            Assert.AreEqual(1, received);
            AssertDisconnected(pending, PlayerID.Server);
            AssertDisconnected(forwarded, target);
            transport.Lose(connection);
            manager.StopClient();
            Assert.AreSame(client, manager.GetModule<RpcRequestResponseModule>(false));
            manager.ReleaseClientStateForHostMigration();
            yield return WaitFor(manager, () => !manager.HasModule<RpcRequestResponseModule>(false), "release client");
            AssertDisconnected(pending, PlayerID.Server);
        }

        [UnityTest]
        public IEnumerator RpcPromotionReusesModuleWithoutResumingOldCalls()
        {
            var probe = _host.AddComponent<PromotionListenProbe>();
            manager.transport = probe;
            manager.StartHost();
            yield return WaitForHost("login before RPC promotion");
            var requests = manager.GetModule<RpcRequestResponseModule>(false);
            var old = requests.GetNextId(PlayerID.Server, 60, out var previous);
            int completions = 0;
            var observed = old.ContinueWith(_ => completions++, TaskContinuationOptions.ExecuteSynchronously);
            manager.PreserveClientStateForHostMigration();
            manager.StopClient();
            AssertDisconnected(old, PlayerID.Server);
            Assert.IsTrue(observed.IsCompleted);
            Assert.AreEqual(1, completions);
            manager.StopServer();
            yield return WaitFor(manager, () => manager.serverState == ConnectionState.Disconnected, "stop old server");
            probe.rejectListen = true;
            manager.PromoteToServer();
            yield return WaitFor(manager, () => probe.rejectedAttempts >= 2, "retry before RPC promotion");
            AssertDisconnected(old, PlayerID.Server);
            Assert.AreSame(requests, manager.GetModule<RpcRequestResponseModule>(false));
            probe.rejectListen = false;
            yield return WaitForHost("RPC promotion");
            Assert.AreSame(requests, manager.GetModule<RpcRequestResponseModule>(true));
            var next = requests.GetNextId(PlayerID.Server, 60, out var current);
            var info = new RPCInfo { manager = manager, sender = PlayerID.Server, asServer = true };
            RpcRequestResponseModule.CompleteRequestWithEmptyResponse(Task.CompletedTask, info, previous.id, manager);
            Assert.IsFalse(next.IsCompleted);
            RpcRequestResponseModule.CompleteRequestWithEmptyResponse(Task.CompletedTask, info, current.id, manager);
            Assert.AreEqual(TaskStatus.RanToCompletion, next.Status);
            AssertDisconnected(old, PlayerID.Server);
            Assert.AreEqual(1, completions);
        }

        [UnityTest]
        public IEnumerator RpcTransferEndsOldCallsBeforeNewLoginAndAcceptsFreshOnes()
        {
            manager.StartHost();
            yield return WaitForHost("login before RPC transfer");
            var requests = manager.GetModule<RpcRequestResponseModule>(false);
            var old = requests.GetNextId(PlayerID.Server, 60, out var previous);
            manager.TransferToNewServer();
            AssertDisconnected(old, PlayerID.Server);
            yield return WaitFor(manager, () => manager.clientState == ConnectionState.Connecting, "new connection");
            manager.StartServer();
            yield return WaitForHost("login after RPC transfer");
            yield return WaitFor(manager, () => !manager.isTranferingToNewServer, "RPC transfer completion");
            Assert.AreSame(requests, manager.GetModule<RpcRequestResponseModule>(false));
            var pending = requests.GetNextId(PlayerID.Server, 60, out var current);
            Assert.AreNotEqual(previous.id, current.id);
            manager.GetModule<PlayersManager>(true).Send(manager.localPlayer,
                new RpcRejection { id = current.id, error = RpcError.RequireOwnership });
            yield return WaitFor(manager, () => pending.IsCompleted, "current rejection");
            Assert.IsTrue(pending.IsFaulted);
            Assert.IsInstanceOf<RpcRejectedException>(pending.Exception.GetBaseException());
            AssertDisconnected(old, PlayerID.Server);
        }

        [UnityTest]
        public IEnumerator StartHostDuringTransferShutdownWaitsForCleanup()
        {
            manager.StartHost();
            yield return WaitForHost("first login");
            var oldClient = manager.GetModule<PlayersManager>(false);

            // LocalTransport has no second server. A stop cancels the transfer;
            // the subsequent start must survive the asynchronous abort.
            manager.TransferToNewServer();
            Assert.IsTrue(manager.isTranferingToNewServer);
            manager.StopClient();
            manager.StartHost();
            yield return WaitForHost("restart after cancelling transfer");
            Assert.IsFalse(manager.isTranferingToNewServer);
            Assert.That(manager.GetModule<PlayersManager>(false), Is.Not.SameAs(oldClient));
        }

        [UnityTest]
        public IEnumerator TickSettingsValidateRangeBeforeRunningStateAndUnlockAfterShutdown()
        {
            manager.tickRate = 37;
            manager.maxTicksPerFrame = 3;
            manager.StartHost();
            yield return WaitForHost("tick settings");
            Assert.AreEqual(37, manager.GetModule<TickManager>(true).tickRate);
            Assert.AreEqual(37, manager.GetModule<TickManager>(false).tickRate);

            LogAssert.Expect(LogType.Error, "[NetworkManager] Failed to update tick rate since it must be greater than zero.");
            manager.tickRate = 0;
            LogAssert.Expect(LogType.Error, "[NetworkManager] Failed to update max ticks per frame since it must be greater than zero.");
            manager.maxTicksPerFrame = -1;
            LogAssert.Expect(LogType.Error, "[NetworkManager] Failed to update tick rate since a tick manager is already running.");
            manager.tickRate = 60;
            LogAssert.Expect(LogType.Error, "[NetworkManager] Failed to update max ticks per frame since a tick manager is already running.");
            manager.maxTicksPerFrame = 2;
            Assert.AreEqual(37, manager.tickRate);
            Assert.AreEqual(3, manager.maxTicksPerFrame);

            manager.StopClient();
            manager.StopServer();
            yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected &&
                manager.serverState == ConnectionState.Disconnected, "release tick settings");
            manager.tickRate = 1;
            manager.maxTicksPerFrame = 1;
            Assert.AreEqual(1, manager.tickRate);
            Assert.AreEqual(1, manager.maxTicksPerFrame);
        }

        [UnityTest]
        public IEnumerator UnboundIdentityUsesSuppliedManagerOnlyWhenSpawnHasNoOverride()
        {
            var go = new GameObject("Unbound identity");
            go.SetActive(false);
            try
            {
                var identity = go.AddComponent<NetworkIdentity>();
                Assert.IsTrue(identity.HasSpawnAuthority(manager, true));
                Assert.IsFalse(identity.HasDespawnAuthority(default, true));
                Assert.Throws<NullReferenceException>(() => identity.HasSpawnAuthority(null, true));

                identity.SetNetworkRules(_rules);
                Assert.IsTrue(identity.HasSpawnAuthority(null, true));
                Assert.IsTrue(identity.HasDespawnAuthority(default, true));
                identity.SetNetworkRules(null);
                Assert.IsFalse(identity.HasDespawnAuthority(default, true));
            }
            finally
            {
                Object.Destroy(go);
            }
            yield break;
        }

        [UnityTest]
        public IEnumerator SwitchingOfflineDetachesTheExactTransportAndCannotSplitAnActiveHost()
        {
            var initial = (LocalTransport)manager.transport;
            var next = _host.AddComponent<PromotionListenProbe>();
            AssertManagerBindings(initial, 1);
            manager.transport = initial;
            AssertManagerBindings(initial, 1);

            manager.transport = next;
            AssertManagerBindings(initial, 0);
            AssertManagerBindings(next, 1);
            Assert.AreSame(next, manager.rawTransport);
            Assert.IsFalse(next.isPumpedExternally);
            manager.StartHost();
            yield return WaitForHost("replacement host");
            Assert.IsTrue(next.isPumpedExternally);
            Assert.Throws<InvalidOperationException>(() => manager.transport = initial);
            AssertManagerBindings(initial, 0);
            AssertManagerBindings(next, 1);
        }

        [UnityTest]
        public IEnumerator PreservedClientKeepsItsTransportEvenWhenBothEndsAreOffline()
        {
            var initial = (LocalTransport)manager.transport;
            var next = _host.AddComponent<PromotionListenProbe>();
            yield return PreserveClientAndStopHost();
            Assert.Throws<InvalidOperationException>(() => manager.transport = next);
            AssertManagerBindings(initial, 1);
            AssertManagerBindings(next, 0);
            manager.ReleaseClientStateForHostMigration();
            yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected,
                "release before replacing transport");
            manager.transport = next;
            AssertManagerBindings(initial, 0);
            AssertManagerBindings(next, 1);
        }

        private void AssertManagerBindings(LocalTransport layer, int expected)
        {
            const System.Reflection.BindingFlags flags =
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            foreach (var name in new[] { nameof(layer.onConnected), nameof(layer.onDisconnected),
                         nameof(layer.onConnectionState), nameof(layer.onDataReceived) })
            {
                var handlers = (Delegate)typeof(LocalTransport).GetField(name, flags).GetValue(layer);
                int count = 0;
                if (handlers != null)
                    foreach (var handler in handlers.GetInvocationList())
                        if (ReferenceEquals(handler.Target, manager)) count++;
                Assert.AreEqual(expected, count, name);
            }
            Assert.AreSame(expected == 1 ? manager : null, layer.externalPump?.Target);
        }

        private static IEnumerator WaitFor(NetworkManager manager, Func<bool> done, string phase)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 10;
            while (!done())
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                    Assert.Fail($"Timed out during {phase}. Server {manager.serverState}, client {manager.clientState}, " +
                                $"players {manager.playerCount}, local ID ready {manager.isLocalPlayerReady}.");
                yield return null;
            }
        }
    }
}
