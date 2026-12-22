using System;
using PurrNet.Pooling;
using PurrNet.Transports;

namespace PurrNet
{
    internal static class NetworkIdentityRpcRouting
    {
        // On a host, ServerRPCs originate at the local client. Other requests use the server.
        public static bool RequestAsServer(RPCType rpcType, bool isClient, bool isServer)
        {
            return rpcType switch
            {
                RPCType.ServerRPC => !isClient,
                RPCType.TargetRPC => isServer,
                RPCType.ObserversRPC => isServer,
                _ => throw new ArgumentOutOfRangeException(nameof(rpcType), rpcType, null)
            };
        }

        public static bool ShouldLogSendFailure(in RPCSignature signature) =>
            !signature.runLocally && signature.channel is Channel.ReliableOrdered or Channel.ReliableUnordered;

        public static bool ExcludesObserver(in RPCSignature signature, in PlayerID observer,
            in PlayerID? owner, bool isSender)
        {
            return (isSender && (signature.runLocally || signature.excludeSender))
                   || (signature.excludeOwner && observer == owner);
        }

        // GetTargets returns an independent pooled list. The signature can hold a caller-owned list.
        public static void RetainOwner(DisposableList<PlayerID> players, PlayerID owner)
        {
            for (int i = players.Count - 1; i >= 0; --i)
            {
                if (players[i] != owner)
                    players.RemoveAt(i);
            }
        }
    }
}
