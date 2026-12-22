using System;
using System.Collections;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class NetworkManagerHostSmokeTests
    {
        [UnityTest]
        public IEnumerator LocalHostRebindsBothRolesAfterRestart()
        {
            var runInBackground = Application.runInBackground;
            var go = new GameObject("PurrNet local host smoke test");
            go.SetActive(false);
            var rules = ScriptableObject.CreateInstance<NetworkRules>();
            var prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            prefabs.autoGenerate = false;

            try
            {
                var transport = go.AddComponent<LocalTransport>();
                var manager = go.AddComponent<NetworkManager>();
                manager.startServerFlags = StartFlags.None;
                manager.startClientFlags = StartFlags.None;
                manager.transport = transport;
                manager.SetNetworkRules(rules);
                manager.SetPrefabProvider(prefabs);

                int ids = 0;
                var joins = new int[2];
                var loads = new int[2];
                var ticks = new int[2];
                manager.onLocalPlayerReceivedID += player => ids++;
                manager.onPlayerJoined += (player, reconnect, server) => joins[server ? 0 : 1]++;
                manager.onPlayerLoadedScene += (player, scene, server) => loads[server ? 0 : 1]++;
                manager.onTick += server => ticks[server ? 0 : 1]++;
                go.SetActive(true);
                yield return null;

                TickManager previousServer = null, previousClient = null;
                for (int run = 1; run <= 2; run++)
                {
                    manager.StartHost();
                    yield return WaitFor(manager, () => manager.isHost && manager.isLocalPlayerReady &&
                        manager.playerCount == 1 && manager.GetModule<PlayersManager>(false).players.Count == 1 &&
                        manager.TryGetSceneID(go.scene, out var scene) &&
                        manager.scenePlayersModule.IsPlayerLoadedInScene(manager.localPlayer, scene),
                        $"host login and scene load #{run}");

                    Assert.That(ids, Is.EqualTo(run));
                    CollectionAssert.AreEqual(new[] { run, run }, joins, "player join callbacks");
                    CollectionAssert.AreEqual(new[] { run, run }, loads, "scene load callbacks");
                    var serverTicks = manager.GetModule<TickManager>(true);
                    var clientTicks = manager.GetModule<TickManager>(false);
                    Assert.That(serverTicks, Is.Not.SameAs(previousServer));
                    Assert.That(clientTicks, Is.Not.SameAs(previousClient));
                    Assert.That(serverTicks, Is.Not.SameAs(clientTicks));
                    Assert.That(manager.tickModule, Is.SameAs(serverTicks));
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
            finally
            {
                Object.Destroy(go);
                Object.Destroy(prefabs);
                Object.Destroy(rules);
                Application.runInBackground = runInBackground;
            }
            yield return null;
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
