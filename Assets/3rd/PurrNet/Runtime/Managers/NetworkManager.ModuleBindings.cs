using System;
using PurrNet.Modules;
using PurrNet.Transports;

namespace PurrNet
{
    public sealed partial class NetworkManager
    {
        // ModulesCollection owns the modules. These bindings cache frequently used
        // modules and forward their events to the manager for one role.
        private sealed class ModuleBindings
        {
            private readonly bool _asServer;

            public TickManager ticks { get; private set; }
            public PlayersManager players { get; private set; }
            public ScenePlayersModule scenePlayers { get; private set; }
            public BroadcastModule broadcast;
            public PlayersBroadcaster playersBroadcast;
            public ScenesModule scenes;
            public RPCModule rpc;
            public NetworkLODFactory lod;

            public ModuleBindings(bool asServer)
            {
                _asServer = asServer;
            }

            public void BindTicks(NetworkManager manager, TickManager next)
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

            public void BindPlayers(NetworkManager manager, PlayersManager next)
            {
                manager.UnsubscribePlayerModuleEvents(players);
                players = next;
                if (players == null)
                    return;

                players.onPlayerJoined += manager.OnPlayerJoined;
                players.onPlayerLeft += manager.OnPlayerLeft;
                players.onLocalPlayerReceivedID += manager.OnLocalPlayerReceivedID;
            }

            public void BindScenePlayers(NetworkManager manager, ScenePlayersModule next)
            {
                manager.UnsubscribeScenePlayersModuleEvents(scenePlayers);
                scenePlayers = next;
                if (scenePlayers == null)
                    return;

                scenePlayers.onPlayerJoinedScene += manager.OnPlayerJoinedScene;
                scenePlayers.onPlayerLoadedScene += manager.OnPlayerLoadedScene;
                scenePlayers.onPlayerUnloadedScene += manager.OnPlayerUnloadedScene;
                scenePlayers.onPlayerLeftScene += manager.OnPlayerLeftScene;
            }

            public bool cleanupPending;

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
                if (_asServer)
                    manager._serverDeltaModule = null;
                else
                    manager._clientDeltaModule = null;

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
                scenes = null;
                rpc = null;
                lod = null;
            }
        }

        private void UnsubscribePlayerModuleEvents(PlayersManager players)
        {
            if (players == null)
                return;

            players.onPlayerJoined -= OnPlayerJoined;
            players.onPlayerLeft -= OnPlayerLeft;
            players.onLocalPlayerReceivedID -= OnLocalPlayerReceivedID;
        }

        private void UnsubscribeScenePlayersModuleEvents(ScenePlayersModule scenePlayers)
        {
            if (scenePlayers == null)
                return;

            scenePlayers.onPlayerJoinedScene -= OnPlayerJoinedScene;
            scenePlayers.onPlayerLoadedScene -= OnPlayerLoadedScene;
            scenePlayers.onPlayerUnloadedScene -= OnPlayerUnloadedScene;
            scenePlayers.onPlayerLeftScene -= OnPlayerLeftScene;
        }

        private void BindServerAuth(AuthModule next)
        {
            if (_serverAuthModule != null)
                _serverAuthModule.onAuthenticationDenied -= OnAuthenticationDenied;

            _serverAuthModule = next;
            if (_serverAuthModule != null)
                _serverAuthModule.onAuthenticationDenied += OnAuthenticationDenied;
        }
    }
}
