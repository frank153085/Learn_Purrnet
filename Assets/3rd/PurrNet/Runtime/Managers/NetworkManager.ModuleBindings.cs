using System;
using System.Collections.Generic;
using PurrNet.Modules;
using PurrNet.Transports;

namespace PurrNet
{
    public sealed partial class NetworkManager
    {
        // A role owns its collection, callback bindings and shutdown together. A client
        // retained for migration keeps all three until it is promoted or released.
        private sealed partial class ModuleBindings
        {
            private readonly bool _asServer;
            private ModulesCollection _modules;
            public ref readonly ModulesCollection modules => ref _modules;
            public bool isTicking { get; private set; }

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

            // Bindings exist before Awake so callers can register spawn validators first.
            public void Initialize(IRegisterModules owner) => _modules = new ModulesCollection(owner, _asServer);

            public void StartModules(NetworkManager manager)
            {
                isTicking = false;
                _modules.RegisterModules();
                manager._subscriptions.Start(manager, _asServer);
            }

            // GenericTransport registers modules before starting the socket. A stop
            // requested during registration must also stop the socket it is about to open.
            private bool _startingTransport;
            private bool _stopAfterStart;

            public void StartTransport(NetworkManager manager)
            {
                if (_startingTransport) return;
                _startingTransport = true;
                try
                {
                    manager._messagePump.ResetSendClock();
                    if (_asServer) manager._transport.StartServer(manager);
                    else manager._transport.StartClient(manager);
                }
                finally
                {
                    _startingTransport = false;
                    if (_stopAfterStart)
                    {
                        _stopAfterStart = false;
                        if (_asServer) manager.StopServer();
                        else manager.StopClient();
                    }
                }
            }

            public bool DeferStopDuringStart()
            {
                if (!_startingTransport) return false;
                _stopAfterStart = true;
                return true;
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
                isTicking = ticks != null;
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

            // Registrations survive server restarts. Only the current server factory receives them.
            private List<ValidateSpawnAction> _spawnValidators;
            private HierarchyFactory _serverHierarchy;

            public event ValidateSpawnAction onClientSpawnValidate
            {
                add
                {
                    if (value == null) return;
                    (_spawnValidators ??= new()).Add(value);
                    if (_serverHierarchy != null) _serverHierarchy.onClientSpawnValidate += value;
                }
                remove
                {
                    if (value == null || _spawnValidators == null) return;
                    int index = _spawnValidators.LastIndexOf(value);
                    if (index < 0) return;
                    _spawnValidators.RemoveAt(index);
                    if (_serverHierarchy != null) _serverHierarchy.onClientSpawnValidate -= value;
                }
            }

            private void BindServerHierarchy(HierarchyFactory next, bool promoted = false)
            {
                var previous = _serverHierarchy;
                _serverHierarchy = next;
                if (_spawnValidators == null) return;

                if (previous != null)
                    foreach (var validator in _spawnValidators)
                        previous.onClientSpawnValidate -= validator;

                if (next == null) return;
                // Remove stale listeners before replay. Interleaving removal and addition
                // would remove the copy just added when a delegate is registered twice.
                if (promoted)
                    foreach (var validator in _spawnValidators)
                        next.onClientSpawnValidate -= validator;
                foreach (var validator in _spawnValidators)
                    next.onClientSpawnValidate += validator;
            }

            public bool cleanupPending { get; private set; }

            // A client can be reserved by a disconnect listener. The server always
            // queues its own teardown, even when both roles use the same transport.
            public void OnDisconnected(bool preserveClient = false) => cleanupPending = _asServer || !preserveClient;

            // A migration can fail before a socket ever emits Disconnected.
            public void CleanupIfDisconnected(ConnectionState state)
            {
                if (state == ConnectionState.Disconnected && _modules.hasModules)
                    OnDisconnected();
            }

            public void CancelCleanup() => cleanupPending = false;

            public ConnectionState GetConnectionState(ConnectionState transportState) =>
                cleanupPending && transportState == ConnectionState.Disconnected
                    ? ConnectionState.Disconnecting
                    : transportState;

            public void Cleanup(NetworkManager manager, bool destroying)
            {
                if (destroying)
                {
                    // Even an offline migration client can own modules. Drain before
                    // Disable detaches the PlayersBroadcaster bridge.
                    if (!modules.hasModules) return;
                    broadcast?.DrainDeferred();
                }
                else
                {
                    if (!cleanupPending) return;
                    if (_asServer ? manager.isPromotingToServer : manager.keepClientModules)
                    {
                        cleanupPending = false;
                        return;
                    }
                    if (!modules.Cleanup()) return;
                }

                isTicking = false;
                if (_asServer) BindServerHierarchy(null);

                modules.UnregisterModules();
                BindTicks(manager, null);
                BindPlayers(manager, null);
                BindScenePlayers(manager, null);
                BindServerAuth(manager, null);
                ClearSessionReferences();

                // Explicit stops and transport losses converge here. Stop consumes
                // the role once, even if the transport already sent its notification.
                try { manager._subscriptions.Stop(manager, _asServer); }
                finally { cleanupPending = false; }
            }

            private void ClearSessionReferences()
            {
                broadcast = null;
                playersBroadcast = null;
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
        }
    }
}
