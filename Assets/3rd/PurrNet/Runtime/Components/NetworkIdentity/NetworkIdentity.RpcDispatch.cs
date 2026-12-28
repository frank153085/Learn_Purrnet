using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Pooling;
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
            DispatchRPC(statisticsParent, rpcModule, ref packet, ref signature, ownerOnly, default(ChildBatch));

        public void SendRPCNormal(Type statisticsParent, RPCModule rpcModule, RPCPacket packet, RPCSignature signature)
        {
            DispatchRPC(statisticsParent, rpcModule, ref packet, ref signature, false, default(IdentityBatch));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private RpcError DispatchRPC<T, TBatch>(Type statisticsParent, RPCModule module, ref T packet,
            ref RPCSignature signature, bool ownerOnly, TBatch batch)
            where T : struct, IRpc where TBatch : struct, IRpcBatch<T>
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
                    batch.ToServer(module, in packet, in signature);
                    return RpcError.None;
                case RPCType.ObserversRPC:
                    DispatchObserversRPC(statisticsParent, module, ref packet, ref signature, ownerOnly, batch);
                    return RpcError.None;
                case RPCType.TargetRPC:
                    return DispatchTargetRPC(statisticsParent, module, ref packet, ref signature, ownerOnly, batch);
                default: throw new ArgumentOutOfRangeException();
            }
        }

        private void DispatchObserversRPC<T, TBatch>(Type statisticsParent, RPCModule module, ref T packet,
            ref RPCSignature signature, bool ownerOnly, TBatch batch)
            where T : struct, IRpc where TBatch : struct, IRpcBatch<T>
        {
            if (!isServer)
            {
#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
                Statistics.SentRPC(statisticsParent, signature.type, signature.rpcName, packet.rpcData, this);
#endif
                batch.ToServer(module, in packet, in signature);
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
                batch.ToTarget(module, player, in packet, in signature);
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
                batch.ToObservers(module, group, default, in packet, in signature);
                return;
            }

            if (observers.Count == 0)
                return;

            var ownerId = cachedOwner.GetValueOrDefault();
            var filter = new ObserverFilter(
                networkManager.localPlayer, signature.runLocally || signature.excludeSender,
                ownerId, signature.excludeOwner && cachedOwner.HasValue,
                ownerId, ownerOnly);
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
            batch.ToObservers(module, observers, in filter, in packet, in signature);
        }

        private RpcError DispatchTargetRPC<T, TBatch>(Type statisticsParent, RPCModule module, ref T packet,
            ref RPCSignature signature, bool ownerOnly, TBatch batch)
            where T : struct, IRpc where TBatch : struct, IRpcBatch<T>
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
                    batch.ToServer(module, in packet, in signature);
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
                batch.ToServer(hostClientModule, in packet, in signature);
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
            batch.ToTargets(module, players, in packet, in signature);
            return RpcError.None;
        }

        // Keep the concrete RPCModule overloads, including the pooled list path, without boxing packets.
        private interface IRpcBatch<T> where T : struct, IRpc
        {
            void ToServer(RPCModule module, in T packet, in RPCSignature signature);
            void ToTarget(RPCModule module, PlayerID target, in T packet, in RPCSignature signature);
            void ToTargets(RPCModule module, DisposableList<PlayerID> targets, in T packet, in RPCSignature signature);
            void ToObservers(RPCModule module, IReadOnlyList<PlayerID> targets, in ObserverFilter filter,
                in T packet, in RPCSignature signature);
        }

        [DontPack]
        private readonly struct IdentityBatch : IRpcBatch<RPCPacket>
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void ToServer(RPCModule module, in RPCPacket packet, in RPCSignature signature) =>
                module.BatchToServer(packet, signature.channel, signature.mtuExceeded, signature.immediate);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void ToTarget(RPCModule module, PlayerID target, in RPCPacket packet, in RPCSignature signature) =>
                module.BatchToTarget(target, packet, signature.channel, signature.mtuExceeded, signature.immediate);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void ToTargets(RPCModule module, DisposableList<PlayerID> targets, in RPCPacket packet,
                in RPCSignature signature) =>
                module.BatchToTargets(targets, packet, signature.channel, signature.mtuExceeded, signature.immediate);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void ToObservers(RPCModule module, IReadOnlyList<PlayerID> targets, in ObserverFilter filter,
                in RPCPacket packet, in RPCSignature signature) =>
                module.BatchToTargets(targets, packet, signature.channel, filter, signature.mtuExceeded, signature.immediate);
        }

        [DontPack]
        private readonly struct ChildBatch : IRpcBatch<ChildRPCPacket>
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void ToServer(RPCModule module, in ChildRPCPacket packet, in RPCSignature signature) =>
                module.BatchToServer(packet, signature.channel, signature.mtuExceeded, signature.immediate);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void ToTarget(RPCModule module, PlayerID target, in ChildRPCPacket packet, in RPCSignature signature) =>
                module.BatchToTarget(target, packet, signature.channel, signature.mtuExceeded, signature.immediate);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void ToTargets(RPCModule module, DisposableList<PlayerID> targets, in ChildRPCPacket packet,
                in RPCSignature signature) =>
                module.BatchToTargets(targets, packet, signature.channel, signature.mtuExceeded, signature.immediate);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void ToObservers(RPCModule module, IReadOnlyList<PlayerID> targets, in ObserverFilter filter,
                in ChildRPCPacket packet, in RPCSignature signature) =>
                module.BatchToTargets(targets, packet, signature.channel, filter, signature.mtuExceeded, signature.immediate);
        }
    }
}
