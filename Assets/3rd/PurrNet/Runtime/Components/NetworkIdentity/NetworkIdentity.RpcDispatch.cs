using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Profiler;

namespace PurrNet
{
    public partial class NetworkIdentity
    {
        public void SendRPCChild(Type statisticsParent, RPCModule rpcModule, ChildRPCPacket packet, RPCSignature signature,
            bool ownerOnly = false) =>
            DispatchChildRPC(statisticsParent, rpcModule, packet, signature, ownerOnly);

        internal RpcError DispatchChildRPC(Type statisticsParent, RPCModule rpcModule, ChildRPCPacket packet,
            RPCSignature signature, bool ownerOnly) =>
            DispatchRPC(statisticsParent, rpcModule, ref packet, ref signature, ownerOnly);

        public void SendRPCNormal(Type statisticsParent, RPCModule rpcModule, RPCPacket packet, RPCSignature signature)
        {
            DispatchRPC(statisticsParent, rpcModule, ref packet, ref signature, false);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private RpcError DispatchRPC<T>(Type statisticsParent, RPCModule module, ref T packet,
            ref RPCSignature signature, bool ownerOnly)
            where T : struct, IRpc
        {
            using var marker = _sendRPCMarker.Auto();
            if (isServer)
                networkManager.BeforeServerRpc();

            switch (signature.type)
            {
                case RPCType.ServerRPC:
                    if (networkManager.isServerOnly || (signature.runLocally && isServer))
                        return RpcError.Unknown;

                    if (isServer && !networkManager.TryGetRpcModule(false, out module))
                    {
                        PurrLogger.LogError("Failed to get client-side RPC module while sending ServerRPC from host.", this,
                            filePath: RpcLogSource);
                        return RpcError.Unknown;
                    }

#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
                    Statistics.SentRPC(statisticsParent, signature.type, signature.rpcName, packet.rpcData, this);
#endif
                    module.BatchToServer(packet, signature.channel, signature.mtuExceeded, signature.immediate);
                    return RpcError.None;
                case RPCType.ObserversRPC:
                    DispatchObserversRPC(statisticsParent, module, ref packet, ref signature, ownerOnly);
                    return RpcError.None;
                case RPCType.TargetRPC:
                    return DispatchTargetRPC(statisticsParent, module, ref packet, ref signature, ownerOnly);
                default: throw new ArgumentOutOfRangeException();
            }
        }

        private void DispatchObserversRPC<T>(Type statisticsParent, RPCModule module, ref T packet,
            ref RPCSignature signature, bool ownerOnly)
            where T : struct, IRpc
        {
            if (!isServer)
            {
#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
                Statistics.SentRPC(statisticsParent, signature.type, signature.rpcName, packet.rpcData, this);
#endif
                module.BatchToServer(packet, signature.channel, signature.mtuExceeded, signature.immediate);
                return;
            }

            var cachedOwner = owner;
            if (ownerOnly && !cachedOwner.HasValue)
                return;

            if (signature.targetPlayer.HasValue)
            {
                var player = signature.targetPlayer.Value;
                if (ownerOnly && player != cachedOwner.Value)
                    return;

#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
                Statistics.SentRPC(statisticsParent, signature.type, signature.rpcName, packet.rpcData, this);
#endif
                module.BatchToTarget(player, packet, signature.channel, signature.mtuExceeded, signature.immediate);
                return;
            }

            // A delta-packed group has already selected its recipients.
            if (signature.targetPlayerList is IReadOnlyList<PlayerID> group)
            {
#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
                if (Statistics.shouldTrack)
                {
                    for (int i = group.Count - 1; i >= 0; --i)
                        Statistics.SentRPC(statisticsParent, signature.type, signature.rpcName, packet.rpcData, this);
                }
#endif
                module.BatchToTargets(group, packet, signature.channel, default, signature.mtuExceeded, signature.immediate);
                return;
            }

            if (observers.Count == 0)
                return;

            var filter = new ObserverFilter(in signature, networkManager.localPlayer, cachedOwner, ownerOnly);
#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
            if (Statistics.shouldTrack)
            {
                for (int i = observers.Count - 1; i >= 0; --i)
                {
                    if (!filter.ShouldSkip(observers[i]))
                        Statistics.SentRPC(statisticsParent, signature.type, signature.rpcName, packet.rpcData, this);
                }
            }
#endif
            module.BatchToTargets(observers, packet, signature.channel, filter, signature.mtuExceeded, signature.immediate);
        }

        private RpcError DispatchTargetRPC<T>(Type statisticsParent, RPCModule module, ref T packet,
            ref RPCSignature signature, bool ownerOnly)
            where T : struct, IRpc
        {
            if (!isServer)
            {
                // Each forwarded target needs its own target ID on the client-to-server hop.
                using var targets = signature.GetTargets();
                for (int i = 0; i < targets.Count; ++i)
                {
                    packet.targetPlayerId = targets[i];
#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
                    Statistics.SentRPC(statisticsParent, signature.type, signature.rpcName, packet.rpcData, this);
#endif
                    module.BatchToServer(packet, signature.channel, signature.mtuExceeded, signature.immediate);
                }
                return targets.Count == 0 ? RpcError.Unknown : RpcError.None;
            }

            PlayerID ownerValue = default;
            if (ownerOnly)
            {
                var cachedOwner = owner;
                if (!cachedOwner.HasValue)
                    return RpcError.NotObserver;
                ownerValue = cachedOwner.Value;
            }

            if (networkManager.isHost && signature.targetPlayer == PlayerID.Server &&
                networkManager.TryGetRpcModule(false, out var hostClientModule))
            {
                packet.targetPlayerId = PlayerID.Server;
#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
                Statistics.SentRPC(statisticsParent, signature.type, signature.rpcName, packet.rpcData, this);
#endif
                hostClientModule.BatchToServer(packet, signature.channel, signature.mtuExceeded, signature.immediate);
                return RpcError.None;
            }

            using var players = signature.GetTargets();
            if (ownerOnly)
                NetworkIdentityRpcRouting.RetainOwner(players, ownerValue);
            if (players.Count == 0)
                return ownerOnly ? RpcError.NotObserver : RpcError.Unknown;

#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
            if (Statistics.shouldTrack)
            {
                for (int i = players.Count - 1; i >= 0; --i)
                    Statistics.SentRPC(statisticsParent, signature.type, signature.rpcName, packet.rpcData, this);
            }
#endif
            module.BatchToTargets(players, packet, signature.channel, signature.mtuExceeded, signature.immediate);
            return RpcError.None;
        }
    }
}
