using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace PurrNet.Modules
{
    internal enum StaticRpcRoute
    {
        Skip,
        ToServer,
        HostClientToServer,
        SingleTarget,
        ObserverGroup,
        AllObservers,
        Targets,
        HostServerTarget,
        ForwardTargets
    }

    // Admission is shared by static, identity and child calls. Caller-specific logging,
    // rejection replies and buffering are intentionally outside these decisions.
    internal static class RpcAdmission
    {
        public static bool RequiresServer(in RPCSignature signature, NetworkRules rules) =>
            signature.requireServer && !(rules && rules.ShouldIgnoreRequireServer());

        public static bool RequiresOwner(in RPCSignature signature, NetworkRules rules) =>
            signature.requireOwnership && !(rules && rules.ShouldIgnoreRequireOwner());

        public static RpcError CheckTarget(PlayerID target, NetworkRules rules, NetworkIdentity identity = null)
        {
            if (target == PlayerID.Server)
                return rules.CanTargetServerWithTargetRpc() ? RpcError.None : RpcError.TargetServerNotAllowed;

            return identity is null || identity.IsObserver(target) ? RpcError.None : RpcError.NotObserver;
        }
    }

    internal static class StaticRpcRouting
    {
        // Choose a route after validation and buffering. Do not enumerate caller-owned targets here.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static StaticRpcRoute Select(in RPCSignature signature, bool isServer, bool isClient)
        {
            switch (signature.type)
            {
                case RPCType.ServerRPC:
                    if (!isServer)
                        return StaticRpcRoute.ToServer;
                    return isClient && !signature.runLocally
                        ? StaticRpcRoute.HostClientToServer
                        : StaticRpcRoute.Skip;

                case RPCType.ObserversRPC:
                    if (!isServer)
                        return StaticRpcRoute.ToServer;
                    if (signature.targetPlayer.HasValue)
                        return StaticRpcRoute.SingleTarget;
                    return signature.targetPlayerList is IReadOnlyList<PlayerID>
                        ? StaticRpcRoute.ObserverGroup
                        : StaticRpcRoute.AllObservers;

                case RPCType.TargetRPC:
                    if (!isServer)
                        return StaticRpcRoute.ForwardTargets;
                    if (!signature.targetPlayer.HasValue)
                        return StaticRpcRoute.Targets;
                    return isClient && signature.targetPlayer.Value == PlayerID.Server
                        ? StaticRpcRoute.HostServerTarget
                        : StaticRpcRoute.SingleTarget;

                default:
                    throw new ArgumentOutOfRangeException(nameof(signature.type));
            }
        }

        // Explicit recipients bypass the sender filter, including on a host.
        public static ObserverFilter AllObserversFilter(in RPCSignature signature, PlayerID localPlayer) =>
            new ObserverFilter(localPlayer, signature.runLocally || signature.excludeSender, default, false);
    }
}
