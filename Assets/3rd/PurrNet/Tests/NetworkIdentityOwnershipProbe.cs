using System;
using UnityEngine;

namespace PurrNet.Tests
{
    [AddComponentMenu("")]
    public sealed class NetworkIdentityOwnershipProbe : NetworkIdentity
    {
        internal Action<string, bool> onPhase;
        internal Action<PlayerID?, PlayerID?, bool> onChange;
        internal Action<PlayerID> onAdding;

        protected override void OnObserverAdded(PlayerID player) => onAdding?.Invoke(player);

        protected override void OnEarlySpawn(bool asServer) => onPhase?.Invoke("early", asServer);
        protected override void OnSpawned(bool asServer) => onPhase?.Invoke("spawn", asServer);
        protected override void OnDespawned(bool asServer) => onPhase?.Invoke("despawn", asServer);
        protected override void OnOwnerDisconnected(PlayerID player) => onPhase?.Invoke("disconnect", true);
        protected override void OnOwnerReconnected(PlayerID player) => onPhase?.Invoke("reconnect", true);
        protected override void PromoteToServer() => onPhase?.Invoke("promote", true);

        protected override void OnOwnerChanged(PlayerID? previous, PlayerID? next, bool asServer)
        {
            onChange?.Invoke(previous, next, asServer);
            onPhase?.Invoke("owner", asServer);
        }
    }
}
