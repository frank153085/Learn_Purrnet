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
