using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Collections;
using PurrNet.Modules;
using PurrNet.Utils;
using UnityEngine;

namespace PurrNet
{
    // Stored inline on NetworkIdentity. A host has two sets of subscriptions but
    // runs the identity and its modules only once per tick, on the client side.
    [DontPack]
    internal struct IdentitySubscriptions
    {
        private struct Role
        {
            public TickManager ticks;
            public int tickRequests;
            public int tickHandle;
            public PlayersManager players;
            public ScenePlayersModule scenePlayers;

            public void AcquireTick(NetworkIdentity identity, bool asServer)
            {
                if (tickRequests++ > 0)
                    return;

                ticks = identity.networkManager.GetModule<TickManager>(asServer);
                tickHandle = ticks.AddIdentityTick(identity);
            }

            public void ReleaseTick(NetworkIdentity identity)
            {
                if (--tickRequests > 0)
                    return;

                if (ticks != null)
                    ticks.RemoveIdentityTick(tickHandle, identity);
                tickHandle = PurrAction<NetworkIdentity>.InvalidHandle;
            }

            public void ResetForPool()
            {
                ticks = null;
                players = null;
                scenePlayers = null;
                tickRequests = 0;
            }
        }

        private Role _server, _client;
        private ITick _ticker;
        private List<ITick> _modules;
        private bool _visibilityDirty;
        private PurrHashSet<PlayerID> _dirtyPlayers;

        public IServerSceneEvents sceneEvents { get; private set; }

        public static IdentitySubscriptions Create() => new IdentitySubscriptions
        {
            _server = new Role { tickHandle = PurrAction<NetworkIdentity>.InvalidHandle },
            _client = new Role { tickHandle = PurrAction<NetworkIdentity>.InvalidHandle },
            _modules = new List<ITick>(),
            _dirtyPlayers = new PurrHashSet<PlayerID>()
        };

        public void BindModules(List<NetworkModule> modules)
        {
            _modules.Clear();
            for (var i = 0; i < modules.Count; i++)
            {
                if (modules[i] is ITick tickable)
                    _modules.Add(tickable);
            }
        }

        public void OnSpawn(NetworkIdentity identity, bool asServer)
        {
            ref var role = ref asServer ? ref _server : ref _client;
            if (_ticker == null && identity is ITick ticker)
                _ticker = ticker;
            if (_ticker != null || _modules.Count > 0)
                role.AcquireTick(identity, asServer);

            if (!identity.networkManager.TryGetModule<PlayersManager>(asServer, out var players))
                return;

            if (identity is IPlayerEvents events)
            {
                players.onPlayerJoined += events.OnPlayerConnected;
                players.onPlayerLeft += events.OnPlayerDisconnected;
                role.players = players;
            }

            if (identity.networkManager.TryGetModule<ScenePlayersModule>(asServer, out var scenePlayers) &&
                identity is IServerSceneEvents sceneEvents)
            {
                this.sceneEvents = sceneEvents;
                // Keep the identity as the delegate target. Binding a struct method
                // would box a copy and lose both live scene changes and unsubscribe.
                scenePlayers.onPlayerLoadedScene += identity.OnServerJoinedScene;
                scenePlayers.onPlayerUnloadedScene += identity.OnServerLeftScene;
                role.scenePlayers = scenePlayers;
            }
        }

        public void OnDespawn(NetworkIdentity identity, bool asServer)
        {
            ref var role = ref asServer ? ref _server : ref _client;
            if (_ticker != null || _modules.Count > 0)
                role.ReleaseTick(identity);

            // Promotion can move the client modules to the server. Always unsubscribe
            // from the original sources, even if the manager now resolves other ones.
            if (role.players != null && identity is IPlayerEvents events)
            {
                role.players.onPlayerJoined -= events.OnPlayerConnected;
                role.players.onPlayerLeft -= events.OnPlayerDisconnected;
            }
            role.players = null;

            if (role.scenePlayers != null)
            {
                role.scenePlayers.onPlayerLoadedScene -= identity.OnServerJoinedScene;
                role.scenePlayers.onPlayerUnloadedScene -= identity.OnServerLeftScene;
            }
            role.scenePlayers = null;
        }

        public void ReleaseClientTick(NetworkIdentity identity) => _client.ReleaseTick(identity);

        public void MarkVisibilityDirty(NetworkIdentity identity, PlayerID player)
        {
            // Multiple whitelist/blacklist changes share a single extra server tick.
            if (!_visibilityDirty)
            {
                _server.AcquireTick(identity, true);
                _visibilityDirty = true;
            }
            _dirtyPlayers.Add(player);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ClientTick(NetworkIdentity identity)
        {
            if (_visibilityDirty)
                FlushVisibility(identity);
            Dispatch(ref _client.ticks);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ServerTick(NetworkIdentity identity)
        {
            if (_client.tickRequests > 0)
                return;
            if (_visibilityDirty)
                FlushVisibility(identity);
            Dispatch(ref _server.ticks);
        }

        private void Dispatch(ref TickManager ticks)
        {
            // A callback can despawn or rebind the identity. Keep a reference to
            // the manager field and read the current module list on each iteration.
            try
            {
                _ticker?.OnTick(ticks.tickDelta);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }

            for (var i = 0; i < _modules.Count; i++)
            {
                try
                {
                    var ticker = _modules[i];
                    ticker.OnTick(ticks.tickDelta);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }
        }

        private void FlushVisibility(NetworkIdentity identity)
        {
            foreach (var player in _dirtyPlayers)
                identity.EvaluateVisibility(player);

            _dirtyPlayers.Clear();
            _visibilityDirty = false;
            _server.ReleaseTick(identity);
        }

        public void OnDestroy() => _ticker = null;

        public void ResetForPool()
        {
            _modules.Clear();
            sceneEvents = null;
            _server.ResetForPool();
            _client.ResetForPool();
            _ticker = null;
            _visibilityDirty = false;
            _dirtyPlayers.Clear();
        }
    }
}
