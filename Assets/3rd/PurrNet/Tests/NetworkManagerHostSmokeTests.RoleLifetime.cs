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
