using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Modules;
using PurrNet.Pooling;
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
                if (tickRequests == 0 || --tickRequests > 0)
                    return;

                ReleaseAllTicks(identity);
            }

            public void ReleaseAllTicks(NetworkIdentity identity)
            {
                // Keep ticks available to an in-flight dispatch until the identity is reset.
                if (ticks != null && tickHandle != PurrAction<NetworkIdentity>.InvalidHandle)
                    ticks.RemoveIdentityTick(tickHandle, identity);
                tickHandle = PurrAction<NetworkIdentity>.InvalidHandle;
                tickRequests = 0;
            }
        }

        private Role _server, _client;
        private ITick _ticker;
        private List<ITick> _modules;
        private bool _flushingVisibility;
        private HashSet<PlayerID> _dirtyPlayers;

        public IServerSceneEvents sceneEvents { get; private set; }

        public static IdentitySubscriptions Create() => new IdentitySubscriptions
        {
            _server = new Role { tickHandle = PurrAction<NetworkIdentity>.InvalidHandle },
            _client = new Role { tickHandle = PurrAction<NetworkIdentity>.InvalidHandle },
            _modules = new List<ITick>()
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
            if (asServer)
                CancelVisibility(identity);
            role.ReleaseAllTicks(identity);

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
            if (_dirtyPlayers == null)
            {
                if (!_flushingVisibility)
                    _server.AcquireTick(identity, true);
                _dirtyPlayers = HashSetPool<PlayerID>.Instantiate();
            }
            _dirtyPlayers.Add(player);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ClientTick(NetworkIdentity identity)
        {
            if (_flushingVisibility || (_dirtyPlayers != null && !FlushVisibility(identity)))
                return;
            Dispatch(ref _client.ticks);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ServerTick(NetworkIdentity identity)
        {
            if (_client.tickRequests > 0)
                return;
            if (_flushingVisibility || (_dirtyPlayers != null && !FlushVisibility(identity)))
                return;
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

        private bool FlushVisibility(NetworkIdentity identity)
        {
            // Callbacks can queue another batch, or even despawn and reuse this identity.
            // Keep the current batch local so neither path can mutate its enumerator.
            var batch = _dirtyPlayers;
            _dirtyPlayers = null;
            _flushingVisibility = true;
            try
            {
                foreach (var player in batch)
                {
                    identity.EvaluateVisibility(player);
                    if (!_flushingVisibility)
                        return false; // Cancelled. Do not dispatch a tick to a new incarnation.
                }
            }
            catch
            {
                // Preserve the pending work for retry only if this is still the same spawn.
                if (_flushingVisibility)
                {
                    _flushingVisibility = false;
                    (_dirtyPlayers ??= HashSetPool<PlayerID>.Instantiate()).UnionWith(batch);
                }
                throw;
            }
            finally
            {
                HashSetPool<PlayerID>.Destroy(batch);
            }

            _flushingVisibility = false;
            if (_dirtyPlayers == null)
                _server.ReleaseTick(identity);
            return true;
        }

        public void CancelVisibility(NetworkIdentity identity)
        {
            if (_dirtyPlayers == null && !_flushingVisibility)
                return;

            if (_dirtyPlayers != null)
            {
                HashSetPool<PlayerID>.Destroy(_dirtyPlayers);
                _dirtyPlayers = null;
            }
            _flushingVisibility = false;
            _server.ReleaseTick(identity);
        }

        public void Reset(NetworkIdentity identity)
        {
            // Spawn flags can already be clear. Detach from the original sources
            // before dropping the last references to them.
            OnDespawn(identity, false);
            OnDespawn(identity, true);
            _server.ticks = null;
            _client.ticks = null;
            _modules.Clear();
            sceneEvents = null;
            _ticker = null;
        }
    }
}
