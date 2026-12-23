using PurrNet.Modules;

namespace PurrNet
{
    public sealed partial class NetworkManager
    {
        private sealed partial class ModuleBindings
        {
            public void Register(NetworkManager manager, in ModulesCollection modules)
            {
                var connBroadcaster = new BroadcastModule(manager, _asServer);
                var tickManager = new TickManager(manager._tickRate, manager, connBroadcaster, _asServer, manager._maxTicksPerFrame);

                BindTicks(manager, tickManager);
                if (_asServer)
                    manager._isServerTicking = true;

                broadcast = connBroadcaster;

                var networkCookies = new CookiesModule(manager._cookieScope, _asServer);
                if (!_asServer)
                    manager.CarryPromotedPlayersCookie(networkCookies);
                var authModule = new AuthModule(manager, connBroadcaster, networkCookies);
                var playersManager = new PlayersManager(manager, authModule, connBroadcaster);
                authModule.SetPlayerModule(playersManager);

                if (_asServer)
                    BindServerAuth(manager, authModule);

                BindPlayers(manager, playersManager);

                playersBroadcast = new PlayersBroadcaster(connBroadcaster, playersManager);

                var scenesModule = new ScenesModule(manager, playersManager);
                scenes = scenesModule;

                var scenePlayers = new ScenePlayersModule(manager, scenesModule, playersManager);
                BindScenePlayers(manager, scenePlayers);

                delta = new DeltaModule(playersManager, playersBroadcast);

                scenesModule.SetScenePlayers(scenePlayers);
                playersManager.SetBroadcaster(playersBroadcast);

                // Registration order also determines listener and module startup order.
                modules.AddModule(playersManager);
                modules.AddModule(playersBroadcast);
                modules.AddModule(tickManager);
                modules.AddModule(connBroadcaster);
                modules.AddModule(authModule);
                modules.AddModule(networkCookies);
                modules.AddModule(delta);

                modules.AddModule(scenesModule);
                modules.AddModule(scenePlayers);

                RegisterSceneModules(manager, in modules);
            }

            private void RegisterSceneModules(NetworkManager manager, in ModulesCollection modules)
            {
                var hierarchyV2 = new HierarchyFactory(manager, scenes, scenePlayers, players);
#if ADDRESSABLES_PURRNET_SUPPORT
                manager.addressableUsage.Track(hierarchyV2, _asServer);
#endif
                var ownershipModule =
                    new GlobalOwnershipModule(manager, hierarchyV2, players, scenePlayers, scenes);
                var rpcModule = new RPCModule(manager, players, hierarchyV2, ownershipModule, scenes);
                var networkTransform =
                    new NetworkTransformFactory(scenes, scenePlayers, playersBroadcast, manager, hierarchyV2);
                var colliderRollback = new ColliderRollbackFactory(manager, ticks, scenes);
                var networkLOD = new NetworkLODFactory(manager, scenes, scenePlayers);

                lod = networkLOD;
                rpc = rpcModule;

                if (_asServer)
                    for (int i = 0; i < manager._clientSpawnValidators.Count; i++)
                        hierarchyV2.onClientSpawnValidate += manager._clientSpawnValidators[i];

                modules.AddModule(networkTransform);
                modules.AddModule(hierarchyV2);
                modules.AddModule(ownershipModule);
                modules.AddModule(rpcModule);
                modules.AddModule(new RpcRequestResponseModule(manager, players, _asServer));
                modules.AddModule(colliderRollback);
                modules.AddModule(networkLOD);

#if ADDRESSABLES_PURRNET_SUPPORT
                bool hasAddressablePrefabs = manager.prefabProvider is IAddressablePrefabProvider ||
                                             (manager._addressableNetworkPrefabs && manager._addressableNetworkPrefabs.count > 0);

                if (hasAddressablePrefabs && manager.networkRules && manager.networkRules.AddressablesSyncLoadState)
                {
                    modules.AddModule(new AddressablesSyncModule(manager, players));
                }
#endif
            }

            public void AdoptPromoted(NetworkManager manager, in ModulesCollection modules, ModuleBindings client)
            {
                // Promotion moves the same instances between collections. Detach the
                // client role first. A migrated module can also carry an old listener
                // even when it is no longer in either role's cache.
                client.BindTicks(manager, null);
                modules.TryGetModule(out TickManager ticks);
                BindTicks(manager, ticks);
                manager._isServerTicking = ticks != null;

                client.BindPlayers(manager, null);
                modules.TryGetModule(out PlayersManager players);
                UnsubscribePlayerModuleEvents(manager, players);
                BindPlayers(manager, players);

                client.BindScenePlayers(manager, null);
                modules.TryGetModule(out ScenePlayersModule scenePlayers);
                UnsubscribeScenePlayersModuleEvents(manager, scenePlayers);
                BindScenePlayers(manager, scenePlayers);

                modules.TryGetModule(out AuthModule auth);
                BindServerAuth(manager, auth);

                modules.TryGetModule(out broadcast);
                modules.TryGetModule(out playersBroadcast);
                modules.TryGetModule(out scenes);
                modules.TryGetModule(out delta);
                modules.TryGetModule(out rpc);
                modules.TryGetModule(out lod);

                if (manager._clientSpawnValidators.Count > 0 &&
                    modules.TryGetModule(out HierarchyFactory hierarchyFactory))
                {
                    for (int i = 0; i < manager._clientSpawnValidators.Count; i++)
                    {
                        var validate = manager._clientSpawnValidators[i];
                        hierarchyFactory.onClientSpawnValidate -= validate;
                        hierarchyFactory.onClientSpawnValidate += validate;
                    }
                }

                client.ClearAfterPromotion();
            }
        }
    }
}
