using System;
using System.Collections.Generic;
using UnityEngine;

namespace PurrNet.Tests
{
    [AddComponentMenu("")]
    public sealed class NetworkIdentitySubscriptionProbe : NetworkIdentity, ITick, IPlayerEvents, IServerSceneEvents
    {
        internal readonly List<string> ticks = new();
        internal readonly List<(PlayerID player, bool server)> joins = new();
        internal readonly List<(PlayerID player, bool server)> departures = new();
        internal readonly List<PlayerID> loaded = new();
        internal readonly List<PlayerID> unloaded = new();
        internal Action duringTick;
        internal Action duringServerDespawn;
        internal bool failFirstModule;

        private sealed class ProbeModule : NetworkModule, ITick
        {
            public void OnTick(float delta)
            {
                var probe = (NetworkIdentitySubscriptionProbe)parent;
                probe.ticks.Add(name);
                if (probe.failFirstModule && name == "first")
                    throw new InvalidOperationException("First module failed");
            }
        }

        protected override void OnInitializeModules()
        {
            RegisterModuleInternal("first", nameof(ProbeModule), new ProbeModule(), true);
            RegisterModuleInternal("second", nameof(ProbeModule), new ProbeModule(), true);
        }

        public void OnTick(float delta)
        {
            ticks.Add("identity");
            duringTick?.Invoke();
        }

        protected override void OnDespawned(bool asServer)
        {
            if (asServer)
                duringServerDespawn?.Invoke();
        }

        public void OnPlayerConnected(PlayerID playerId, bool isReconnect, bool asServer) =>
            joins.Add((playerId, asServer));

        public void OnPlayerDisconnected(PlayerID playerId, bool asServer) =>
            departures.Add((playerId, asServer));

        public void OnPlayerLoadedScene(PlayerID playerId) => loaded.Add(playerId);

        public void OnPlayerUnloadedScene(PlayerID playerId) => unloaded.Add(playerId);
    }
}
