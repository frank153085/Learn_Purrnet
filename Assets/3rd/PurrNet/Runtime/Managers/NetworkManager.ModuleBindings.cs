using System;
using PurrNet.Modules;
using PurrNet.Transports;

namespace PurrNet
{
    public sealed partial class NetworkManager
    {
        // ModulesCollection owns the modules. These bindings cache frequently used
        // modules and forward their events to the manager for one role.
        private sealed partial class ModuleBindings
        {
            private readonly bool _asServer;

            public TickManager ticks { get; private set; }
            public PlayersManager players { get; private set; }
            public ScenePlayersModule scenePlayers { get; private set; }
            private AuthModule _serverAuth;
            public DeltaModule delta;
            public BroadcastModule broadcast;
            public PlayersBroadcaster playersBroadcast;
            public ScenesModule scenes;
            public RPCModule rpc;
            public NetworkLODFactory lod;

            public ModuleBindings(bool asServer)
            {
                _asServer = asServer;
            }

            private void BindTicks(NetworkManager manager, TickManager next)
            {
                Action preTick = _asServer ? manager.OnServerPreTick : manager.OnClientPreTick;
                Action tick = _asServer ? manager.OnServerTick : manager.OnClientTick;
                Action postTick = _asServer ? manager.OnServerPostTick : manager.OnClientPostTick;

                if (ticks != null)
                {
                    ticks.onPreTick -= preTick;
                    ticks.onTick -= tick;
                    ticks.onPostTick -= postTick;
                }

                ticks = next;
                if (ticks == null)
                    return;

                ticks.onPreTick += preTick;
                ticks.onTick += tick;
                ticks.onPostTick += postTick;
            }

            private void BindPlayers(NetworkManager manager, PlayersManager next)
            {
                UnsubscribePlayerModuleEvents(manager, players);
                players = next;
                if (players == null)
                    return;

                players.onPlayerJoined += manager.OnPlayerJoined;
                players.onPlayerLeft += manager.OnPlayerLeft;
                players.onLocalPlayerReceivedID += manager.OnLocalPlayerReceivedID;
            }

            private void BindScenePlayers(NetworkManager manager, ScenePlayersModule next)
            {
                UnsubscribeScenePlayersModuleEvents(manager, scenePlayers);
                scenePlayers = next;
                if (scenePlayers == null)
                    return;

                scenePlayers.onPlayerJoinedScene += manager.OnPlayerJoinedScene;
                scenePlayers.onPlayerLoadedScene += manager.OnPlayerLoadedScene;
                scenePlayers.onPlayerUnloadedScene += manager.OnPlayerUnloadedScene;
                scenePlayers.onPlayerLeftScene += manager.OnPlayerLeftScene;
            }

            public bool cleanupPending { get; private set; }

            // A client can be reserved by a disconnect listener. The server always
            // queues its own teardown, even when both roles use the same transport.
            public void OnDisconnected(bool preserveClient = false) => cleanupPending = _asServer || !preserveClient;

            public void CancelCleanup() => cleanupPending = false;

            public ConnectionState GetConnectionState(ConnectionState transportState) =>
                cleanupPending && transportState == ConnectionState.Disconnected
                    ? ConnectionState.Disconnecting
                    : transportState;

            public void RunPendingCleanup(NetworkManager manager, in ModulesCollection modules)
            {
                if (!cleanupPending)
                    return;

                if (_asServer ? manager.isPromotingToServer : manager.keepClientModules)
                {
                    cleanupPending = false;
                    return;
                }

                if (!modules.Cleanup())
                    return;

                if (_asServer)
                    manager._isServerTicking = false;

                modules.UnregisterModules();
                ClearAfterDisconnect(manager);

                // Shutdown listeners still see Disconnecting until all cleanup has finished.
                manager._subscriptions.NotifyShutdown(manager, _asServer);
                cleanupPending = false;
            }

            private void ClearAfterDisconnect(NetworkManager manager)
            {
                BindTicks(manager, null);
                BindPlayers(manager, null);
                // Ordinary teardown drops the scene references without rebinding
                // their events and keeps both broadcasters until the next start.
                scenePlayers = null;
                ClearSessionReferences();
            }

            private void ClearSessionReferences()
            {
                scenes = null;
                rpc = null;
                lod = null;
                delta = null;
            }

            private static void UnsubscribePlayerModuleEvents(NetworkManager manager, PlayersManager players)
            {
                if (players == null)
                    return;

                players.onPlayerJoined -= manager.OnPlayerJoined;
                players.onPlayerLeft -= manager.OnPlayerLeft;
                players.onLocalPlayerReceivedID -= manager.OnLocalPlayerReceivedID;
            }

            private static void UnsubscribeScenePlayersModuleEvents(NetworkManager manager, ScenePlayersModule scenePlayers)
            {
                if (scenePlayers == null)
                    return;

                scenePlayers.onPlayerJoinedScene -= manager.OnPlayerJoinedScene;
                scenePlayers.onPlayerLoadedScene -= manager.OnPlayerLoadedScene;
                scenePlayers.onPlayerUnloadedScene -= manager.OnPlayerUnloadedScene;
                scenePlayers.onPlayerLeftScene -= manager.OnPlayerLeftScene;
            }

            private void BindServerAuth(NetworkManager manager, AuthModule next)
            {
                if (_serverAuth != null)
                    _serverAuth.onAuthenticationDenied -= manager.OnAuthenticationDenied;

                _serverAuth = next;
                if (_serverAuth != null)
                    _serverAuth.onAuthenticationDenied += manager.OnAuthenticationDenied;
            }

            private void ClearAfterPromotion()
            {
                // Tick, player and scene player handlers have already moved to the server.
                broadcast = null;
                playersBroadcast = null;
                ClearSessionReferences();
                cleanupPending = false;
            }
        }
    }
}
