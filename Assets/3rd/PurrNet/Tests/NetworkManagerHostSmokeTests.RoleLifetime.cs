using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed partial class NetworkManagerHostSmokeTests
    {
        private static T PrivateRoleField<T>(object source, string name)
        {
            var field = source.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field, name);
            return (T)field.GetValue(source);
        }

        private static int RoleListeners(object source, string name, object target)
        {
            var callbacks = PrivateRoleField<Delegate>(source, name)?.GetInvocationList();
            return callbacks == null ? 0 : Array.FindAll(callbacks, d => ReferenceEquals(target, d.Target)).Length;
        }

        private static int RolePacketCount<T>(BroadcastModule source)
        {
            var actions = PrivateRoleField<Dictionary<uint, BroadcastCallbacks<IBroadcastCallback>>>(source, "_actions");
            return actions.TryGetValue(Hasher.GetStableHashU32<T>(), out var group) ? group.Count : 0;
        }

        private IEnumerator WaitForRoleShutdown() =>
            WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected &&
                manager.serverState == ConnectionState.Disconnected, "both roles stopped");

        private static void AssertSpawnValidators(object source, params ValidateSpawnAction[] expected)
        {
            CollectionAssert.AreEqual(expected, PrivateRoleField<List<ValidateSpawnAction>>(source, "_clientSpawnValidators"));
        }

        [UnityTest]
        public IEnumerator RoleLifetimeSpawnValidatorsKeepRegistrationOrderAcrossServerRestart()
        {
            ValidateSpawnAction first = (_, _) => true;
            ValidateSpawnAction second = (_, _) => true;
            ValidateSpawnAction local = (_, _) => true;
            manager.onClientSpawnValidate += first;
            manager.onClientSpawnValidate += second;
            manager.StartHost();
            yield return WaitForHost("spawn validation");
            var server = manager.GetModule<HierarchyFactory>(true);
            var client = manager.GetModule<HierarchyFactory>(false);
            Assert.IsTrue(server.TryGetHierarchy(_host.scene, out var scene));
            scene.onClientSpawnValidate += local;
            manager.onClientSpawnValidate += first;
            AssertSpawnValidators(client);
            AssertSpawnValidators(server, first, second, first);
            AssertSpawnValidators(scene, first, second, local, first);
            manager.onClientSpawnValidate -= first;
            manager.onClientSpawnValidate -= local;
            AssertSpawnValidators(scene, first, second, local);
            manager.StopClient();
            manager.StopServer();
            yield return WaitForRoleShutdown();
            AssertSpawnValidators(server);
            AssertSpawnValidators(scene, local);
            manager.onClientSpawnValidate += first;
            manager.StartHost();
            yield return WaitForHost("spawn validation after restart");
            var restarted = manager.GetModule<HierarchyFactory>(true);
            Assert.AreNotSame(server, restarted);
            AssertSpawnValidators(restarted, first, second, first);
            AssertSpawnValidators(server);
        }

        [UnityTest]
        public IEnumerator RoleLifetimeSpawnValidatorsFollowThePromotedFactoryOnly()
        {
            manager.transport = _host.AddComponent<PromotionListenProbe>();
            ValidateSpawnAction first = (_, _) => true;
            ValidateSpawnAction second = (_, _) => true;
            ValidateSpawnAction local = (_, _) => true;
            manager.onClientSpawnValidate += first;
            yield return PreserveClientAndStopHost();
            var promoted = manager.GetModule<HierarchyFactory>(false);
            AssertSpawnValidators(promoted);
            promoted.onClientSpawnValidate += first;
            promoted.onClientSpawnValidate += local;
            manager.onClientSpawnValidate += second;
            manager.onClientSpawnValidate += first;
            manager.PromoteToServer();
            yield return WaitForHost("promoted spawn validation");
            Assert.AreSame(promoted, manager.GetModule<HierarchyFactory>(true));
            AssertSpawnValidators(promoted, local, first, second, first);
            AssertSpawnValidators(manager.GetModule<HierarchyFactory>(false));
            manager.onClientSpawnValidate -= first;
            AssertSpawnValidators(promoted, local, first, second);
        }

        private ModulesCollection RoleModules(bool server)
        {
            var role = PrivateRoleField<object>(manager, server ? "_serverBindings" : "_clientBindings");
            return PrivateRoleField<ModulesCollection>(role, "_modules");
        }

        private sealed class PhaseProbe : INetworkModule, IRegisterModules, IPreFixedUpdate, IFixedUpdate,
            IPostFixedUpdate, IBatch, IPostBatch, IPromoteToServerModule
        {
            public readonly List<string> events;
            public Action before;
            private readonly string _role;

            public PhaseProbe(List<string> events, string role)
            {
                this.events = events;
                _role = role;
            }

            public bool isPromotingToServer => false;
            public bool isTranferingToNewServer => false;
            public void RegisterModules(ModulesCollection modules, bool asServer) => modules.AddModule(this);
            public void Enable(bool asServer) => events.Add(_role + "enable");
            public void Disable(bool asServer) => events.Add(_role + "disable");
            public void PromoteToServerModule() => events.Add(_role + "promote");
            public void PostPromoteToServerModule() => events.Add(_role + "promoted");

            public void PreFixedUpdate()
            {
                events.Add(_role + "pre");
                before?.Invoke();
            }

            public void FixedUpdate() => events.Add(_role + "fixed");
            public void PostFixedUpdate() => events.Add(_role + "post");
            public void BatchNetworkMessages() => events.Add(_role + "batch");
            public void PostBatchNetworkMessages() => events.Add(_role + "sent");
        }

        [Test]
        public void RoleLifetimePromotionMovesAllCapabilitiesWithoutEnablingTwice()
        {
            var events = new List<string>();
            var probe = new PhaseProbe(events, "");
            var client = new ModulesCollection(probe, false);
            var server = new ModulesCollection(probe, true);
            client.RegisterModules();
            server.MigrateFrom(client);
            server.PostPromoteToServer();
            foreach (var role in new[] { client, server })
            {
                role.TriggerOnPreFixedUpdate();
                role.TriggerOnFixedUpdate();
                role.TriggerOnPostFixedUpdate();
                role.TriggerOnBatch();
                role.TriggerOnPostBatch();
                role.UnregisterModules();
            }
            CollectionAssert.AreEqual(new[]
            {
                "enable", "promote", "promoted", "pre", "fixed", "post", "batch", "sent", "disable"
            }, events);
        }

        [UnityTest]
        public IEnumerator RoleLifetimeDisconnectInPreTickFinishesTheCapturedClientPhases()
        {
            manager.StartHost();
            yield return WaitForHost("role phase snapshot");
            var events = new List<string>();
            var server = new PhaseProbe(events, "s.");
            var client = new PhaseProbe(events, "c.");
            // Observe the real dispatch without tearing down the host to rebuild its module lists.
            var subscribe = typeof(ModulesCollection).GetMethod("Subscribe", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(subscribe);
            subscribe.Invoke(RoleModules(true), new object[] { server });
            subscribe.Invoke(RoleModules(false), new object[] { client });
            server.before = () =>
            {
                server.before = null;
                manager.StopClient();
            };
            yield return WaitFor(manager, () => events.Count >= 10, "client finished its last tick");
            CollectionAssert.AreEqual(new[]
            {
                "s.pre", "c.pre", "s.fixed", "c.fixed", "s.post", "c.post", "s.batch", "c.batch", "s.sent", "c.sent"
            }, events.GetRange(0, 10));
        }

        private sealed class RoleReleaseProbe : INetworkModule
        {
            public readonly List<bool> released = new();
            public void Enable(bool asServer) { }
            public void Disable(bool asServer) => released.Add(asServer);
        }

        [UnityTest]
        public IEnumerator RoleLifetimeDestroyReleasesEvenAPreservedClientBeforeTheServer()
        {
            manager.StartHost();
            yield return WaitForHost("forced module release");
            var probe = new RoleReleaseProbe();
            RoleModules(false).AddModule(probe);
            RoleModules(true).AddModule(probe);
            manager.PreserveClientStateForHostMigration();
            manager.StopClient();
            yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected, "preserved client");
            Assert.IsEmpty(probe.released);
            Object.Destroy(manager);
            yield return null;
            CollectionAssert.AreEqual(new[] { false, true }, probe.released);
        }

        [UnityTest]
        public IEnumerator RoleLifetimePairsStartsAndStopsAcrossClientRestart()
        {
            int first = 0, last = 0;
            var starts = new List<bool>();
            var stops = new List<bool>();
            var unsubscribed = new List<bool>();
            manager.onNetworkStartedSimple += _ => ++first;
            manager.onNetworkShutdownSimple += _ => ++last;
            manager.onNetworkStarted += (_, role) => starts.Add(role);
            manager.onNetworkShutdown += (_, role) => stops.Add(role);
            manager.RegisterEvents(null, (_, role) => unsubscribed.Add(role));
            manager.StartHost();
            yield return WaitForHost("initial login");
            manager.StopClient();
            yield return WaitFor(manager, () => manager.clientState == ConnectionState.Disconnected, "client left");
            CollectionAssert.AreEqual(new[] { false }, stops);
            Assert.AreEqual(0, last);
            manager.StartClient();
            yield return WaitForHost("second login");
            manager.StopClient();
            manager.StopServer();
            yield return WaitForRoleShutdown();
            CollectionAssert.AreEqual(new[] { true, false, false }, starts);
            CollectionAssert.AreEqual(new[] { false, false, true }, stops);
            CollectionAssert.AreEqual(stops, unsubscribed);
            Assert.AreEqual((1, 1), (first, last));
        }

        [UnityTest]
        public IEnumerator RoleLifetimeReleasesSceneAuthenticationAndBroadcastReferences()
        {
            manager.StartHost();
            yield return WaitForHost("session bindings");
            var server = manager.GetModule<ScenePlayersModule>(true);
            var client = manager.GetModule<ScenePlayersModule>(false);
            var auth = manager.GetModule<AuthModule>(true);
            manager.StopClient();
            manager.StopServer();
            yield return WaitForRoleShutdown();
            Assert.AreEqual(0, RoleListeners(server, nameof(server.onPlayerLoadedScene), manager));
            Assert.AreEqual(0, RoleListeners(client, nameof(client.onPlayerLoadedScene), manager));
            Assert.AreEqual(0, RoleListeners(auth, nameof(auth.onAuthenticationDenied), manager));
            Assert.IsNull(manager.broadcastModule);
            Assert.IsNull(manager.GetConnectionBroadcaster(true));
            Assert.IsNull(manager.GetConnectionBroadcaster(false));
        }

        [UnityTest]
        public IEnumerator RoleLifetimePromotedTicksOnlyServeTheNewRoleOnce()
        {
            manager.transport = _host.AddComponent<PromotionListenProbe>();
            yield return PreserveClientAndStopHost();
            var ticks = manager.GetModule<TickManager>(false);
            var source = manager.GetConnectionBroadcaster(false);
            manager.PromoteToServer();
            yield return WaitForHost("promoted host");
            Assert.AreSame(ticks, manager.GetModule<TickManager>(true));
            Assert.AreSame(source, manager.GetConnectionBroadcaster(true));
            ticks.PromoteToServerModule();
            ticks.Enable(true);
            Assert.AreEqual(0, RolePacketCount<TickManagerResponseLocalTick>(source));
            Assert.AreEqual(1, RolePacketCount<TickManagerRequestLocalTick>(source));
            ticks.Disable(true);
            Assert.AreEqual(0, RolePacketCount<TickManagerRequestLocalTick>(source));
            ticks.Enable(true);
        }

        [UnityTest]
        public IEnumerator RoleLifetimeStatisticsOwnOneTransportSubscriptionAcrossRepeatedStateChanges()
        {
            var stats = _host.AddComponent<StatisticsManager>();
            manager.StartHost();
            yield return WaitForHost("statistics bindings");
            var transport = manager.rawTransport;
            var state = typeof(StatisticsManager).GetMethod("OnServerConnectionState",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(state);
            state.Invoke(stats, new object[] { ConnectionState.Connected });
            Assert.AreEqual(1, RoleListeners(transport, nameof(ITransport.onDataSent), stats));
            state.Invoke(stats, new object[] { ConnectionState.Disconnected });
            Assert.IsTrue(stats.connectedClient);
            Assert.AreEqual(1, RoleListeners(transport, nameof(ITransport.onDataReceived), stats));
            state.Invoke(stats, new object[] { ConnectionState.Connected });
            Object.Destroy(stats);
            yield return null;
            Assert.AreEqual(0, RoleListeners(transport, nameof(ITransport.onDataSent), stats));
            Assert.AreEqual(0, RoleListeners(transport, nameof(ITransport.onDataReceived), stats));
        }

        [UnityTest]
        public IEnumerator RoleLifetimeRegistrationChangesDuringNotificationsHaveOneDeliveryPerRole()
        {
            int starts = 0, stops = 0, late = 0;
            void Reattach(NetworkManager owner, bool role)
            {
                // Cap retries so a regression cannot hang the test runner.
                if (++starts > 3) return;
                owner.UnregisterEvents(Reattach, null);
                owner.RegisterEvents(Reattach, null);
            }
            void Stopped(NetworkManager owner, bool role)
            {
                if (++stops > 3) return;
                owner.UnregisterEvents(null, Stopped);
                owner.RegisterEvents(null, Stopped);
            }
            manager.RegisterEvents(Reattach, Stopped);
            manager.onNetworkStartedSimple += owner => owner.RegisterEvents((_, role) => ++late, null);
            manager.StartServer();
            yield return WaitFor(manager, () => manager.isServer, "server started");
            manager.StopServer();
            yield return WaitForRoleShutdown();
            Assert.AreEqual((1, 1, 1), (starts, stops, late));
            manager.StartServer();
            yield return WaitFor(manager, () => manager.isServer, "server restarted");
            manager.StopServer();
            yield return WaitForRoleShutdown();
            Assert.AreEqual((2, 2, 3), (starts, stops, late));
        }

        [UnityTest]
        public IEnumerator RoleLifetimeDisconnectCannotRetireTheServerRestartedByItsListener()
        {
            manager.StartServer();
            yield return WaitFor(manager, () => manager.isServer, "server started");
            var original = manager.GetModule<TickManager>(true);
            void Restart(ConnectionState state)
            {
                if (state != ConnectionState.Disconnected) return;
                manager.onServerConnectionState -= Restart;
                manager.StartServer();
            }

            manager.onServerConnectionState += Restart;
            manager.StopServer();
            Assert.IsTrue(manager.isServer);
            var current = manager.GetModule<TickManager>(true);
            Assert.AreNotSame(original, current);
            uint tick = current.localTick;
            yield return WaitFor(manager, () => current.localTick != tick, "restarted server tick");
            Assert.AreSame(current, manager.GetModule<TickManager>(true));
            Assert.IsTrue(manager.TryGetModule<HierarchyFactory>(true, out _));
        }

        [UnityTest]
        public IEnumerator RoleLifetimeThrowingDisconnectListenerStillReleasesItsModules()
        {
            manager.StartServer();
            yield return WaitFor(manager, () => manager.isServer, "server started");
            var released = new RoleReleaseProbe();
            RoleModules(true).AddModule(released);
            void Fail(ConnectionState state)
            {
                if (state == ConnectionState.Disconnected)
                    throw new InvalidOperationException("disconnect listener failed");
            }

            manager.onServerConnectionState += Fail;
            try
            {
                var failure = Assert.Throws<InvalidOperationException>(manager.StopServer);
                Assert.AreEqual("disconnect listener failed", failure.Message);
            }
            finally
            {
                manager.onServerConnectionState -= Fail;
            }

            yield return WaitForRoleShutdown();
            CollectionAssert.AreEqual(new[] { true }, released.released);
            Assert.IsFalse(manager.TryGetModule<TickManager>(true, out _));
        }

        [UnityTest]
        public IEnumerator RoleLifetimeStopDuringRegistrationCompletesStartupBeforeStoppingTransport()
        {
            var events = new List<string>();
            manager.onNetworkStarted += (owner, role) =>
            {
                if (role) owner.StopServer();
                else owner.StopClient();
            };
            manager.RegisterEvents((_, role) => events.Add(role ? "server+" : "client+"),
                (_, role) => events.Add(role ? "server-" : "client-"));
            manager.StartServer();
            yield return WaitForRoleShutdown();
            manager.StartClient();
            yield return WaitFor(manager, () => events.Count >= 4, "client stop during startup");
            yield return WaitForRoleShutdown();
            CollectionAssert.AreEqual(new[] { "server+", "server-", "client+", "client-" }, events);
        }

        [UnityTest]
        public IEnumerator RoleLifetimeUnregisteringInsideStartDoesNotSkipItsNeighbour()
        {
            int next = 0;
            void Once(NetworkManager owner, bool role) => owner.UnregisterEvents(Once, null);
            manager.RegisterEvents(Once, null);
            manager.RegisterEvents((_, role) => next++, null);
            manager.StartServer();
            yield return WaitFor(manager, () => manager.isServer, "registered role");
            Assert.AreEqual(1, next);
        }
    }
}
