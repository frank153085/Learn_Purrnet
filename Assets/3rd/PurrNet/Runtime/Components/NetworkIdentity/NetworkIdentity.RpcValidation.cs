using System;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Pooling;
using PurrNet.Profiler;
using PurrNet.Transports;

namespace PurrNet
{
    public partial class NetworkIdentity
    {
        private const string RpcLogSource = "NetworkIdentity.Broadcasting.cs";

        [UsedByIL]
        public bool ValidateReceivingRPC<T>(RPCInfo info, RPCSignature signature, T data, bool asServer, uint requestId, bool isAwaitable) where T : struct, IRpc
        {
#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
            _myType ??= GetType();
            Statistics.ReceivedRPC(_myType, signature.type, signature.rpcName, data.rpcData, this);
#endif
            return ValidateIncomingRPC(info, signature, data, asServer, requestId, isAwaitable);
        }

        internal bool ValidateIncomingRPC<T>(RPCInfo info, RPCSignature signature, T data, bool asServer, uint requestId, bool isAwaitable,
            bool ownerOnly = false) where T : struct, IRpc
        {
            using (_validatingRRPCMarker.Auto())
            {
                if (info.receivedImmediate && !signature.immediate)
                {
                    PurrLogger.LogError(
                        $"Rejected RPC '{signature.rpcName}' on '{name}': it arrived on the immediate lane but is not marked immediate.",
                        this, filePath: RpcLogSource);
                    return false;
                }

                var rules = networkManager.networkRules;
                bool shouldIgnoreOwnership = rules && rules.ShouldIgnoreRequireOwner();

                if (!networkManager.TryGetRpcModule(networkManager.isServer, out var module))
                    return false;

                if (!shouldIgnoreOwnership && signature.requireOwnership && info.sender != owner)
                {
                    RPCModule.TrySendRejection(networkManager, info, signature, requestId, isAwaitable, asServer, RpcError.RequireOwnership);
                    return false;
                }

                if (signature.excludeOwner && isOwner)
                    return false;

                if (signature.type == RPCType.ServerRPC)
                    return ValidateServerRPC(in info, in signature, asServer, requestId, isAwaitable);

                if (!asServer)
                    return true;

                bool shouldIgnore = rules && rules.ShouldIgnoreRequireServer();

                if (!shouldIgnore && signature.requireServer)
                {
                    if (!isAwaitable)
                        PurrLogger.LogError(
                            $"Trying to receive client RPC '{signature.rpcName}' from '{name}' on server. " +
                            "If you want automatic forwarding use 'requireServer: false'.", this,
                            filePath: RpcLogSource);
                    RPCModule.TrySendRejection(networkManager, info, signature, requestId, isAwaitable, asServer, RpcError.ServerRequired);
                    return false;
                }

                switch (signature.type)
                {
                    case RPCType.ServerRPC:
                        throw new InvalidOperationException("ServerRPC should be handled by server.");

                    case RPCType.ObserversRPC:
                        return ForwardObserversRPC(module, in info, in signature, data, ownerOnly);
                    case RPCType.TargetRPC:
                    {
                        if (ownerOnly && data.targetPlayerId != owner)
                            return !isClient;

                        bool shouldExecute =
                            SendToTargetOrServer(rules, module, data.targetPlayerId, data, signature, info, requestId, isAwaitable, asServer);
                        AppendToBufferedRPCs(signature, data, module);
                        return shouldExecute;
                    }
                    default: throw new ArgumentOutOfRangeException(nameof(signature.type));
                }
            }
        }

        private bool ValidateServerRPC(in RPCInfo info, in RPCSignature signature,
            bool asServer, uint requestId, bool isAwaitable)
        {
            if (!asServer)
            {
                PurrLogger.LogError(
                    $"Trying to receive server RPC '{signature.rpcName}' from '{name}' on client. Aborting RPC call.",
                    this, filePath: RpcLogSource);
                return false;
            }

            var idObservers = observers;

            if (idObservers == null)
            {
                if (!isAwaitable)
                    PurrLogger.LogError(
                        $"Trying to receive server RPC '{signature.rpcName}' from '{name}' but failed to get observers.",
                        this, filePath: RpcLogSource);
                RPCModule.TrySendRejection(networkManager, info, signature, requestId, isAwaitable, asServer, RpcError.NotObserver);
                return false;
            }

            if (!IsObserver(info.sender))
            {
                if (!isAwaitable && signature.channel == Channel.ReliableOrdered)
                {
                    PurrLogger.LogError(
                        $"Trying to receive server RPC '{signature.rpcName}' from '{name}' by player '{info.sender}' which is not an observer. Aborting RPC call.",
                        this, filePath: RpcLogSource);
                }

                RPCModule.TrySendRejection(networkManager, info, signature, requestId, isAwaitable, asServer, RpcError.NotObserver);
                return false;
            }

            return true;
        }

        private bool ForwardObserversRPC<T>(RPCModule module, in RPCInfo info, in RPCSignature signature,
            T data, bool ownerOnly) where T : struct, IRpc
        {
            var cachedOwner = owner;
            if (ownerOnly && !cachedOwner.HasValue)
                return !isClient;

            using var players = DisposableList<PlayerID>.Create(observers.Count);
            for (int i = 0; i < observers.Count; ++i)
            {
                var observer = observers[i];
                if (NetworkIdentityRpcRouting.ExcludesObserver(in signature, in observer, in cachedOwner, observer == info.sender))
                    continue;
                if (ownerOnly && observer != cachedOwner.Value)
                    continue;
                players.Add(observer);
            }

            if (signature.immediate)
                BatchForwardToTargets(module, players, data, signature);
            else
                Send(players, data, signature.channel, signature.mtuExceeded.AsOverride());
            AppendToBufferedRPCs(signature, data, module);
            return !isClient;
        }

        // Forwarded client RPCs must ride the immediate batch too, otherwise the
        // second hop loses the per-frame send/receive lane.
        private static void BatchForwardToTargets<T>(RPCModule module, DisposableList<PlayerID> players, T data,
            RPCSignature signature) where T : struct, IRpc
        {
            switch (data)
            {
                case RPCPacket rpcPacket:
                    module.BatchToTargets(players, rpcPacket, signature.channel, signature.mtuExceeded, true);
                    break;
                case ChildRPCPacket childRpcPacket:
                    module.BatchToTargets(players, childRpcPacket, signature.channel, signature.mtuExceeded, true);
                    break;
            }
        }

        private static void BatchForwardToTarget<T>(RPCModule module, PlayerID player, T data,
            RPCSignature signature) where T : struct, IRpc
        {
            switch (data)
            {
                case RPCPacket rpcPacket:
                    module.BatchToTarget(player, rpcPacket, signature.channel, signature.mtuExceeded, true);
                    break;
                case ChildRPCPacket childRpcPacket:
                    module.BatchToTarget(player, childRpcPacket, signature.channel, signature.mtuExceeded, true);
                    break;
            }
        }

        private static void AppendToBufferedRPCs(RPCSignature signature, IRpc data, RPCModule module)
        {
            switch (data)
            {
                case RPCPacket rpcPacket:
                    module.AppendToBufferedRPCs(rpcPacket, signature);
                    break;
                case ChildRPCPacket childRpcPacket:
                    module.AppendToBufferedRPCs(childRpcPacket, signature);
                    break;
            }
        }

        private bool SendToTargetOrServer<T>(NetworkRules rules, RPCModule module, PlayerID player, T data, RPCSignature signature, RPCInfo info, uint requestId, bool isAwaitable, bool asServer) where T : struct, IRpc
        {
            if (player == PlayerID.Server)
            {
                if (rules.CanTargetServerWithTargetRpc())
                    return true;

                if (!isAwaitable)
                    PurrLogger.LogError($"Trying to send TargetRPC to server `{name}`" +
                                        $" but `NetworkRules` don't allow for this.", this, filePath: RpcLogSource);
                RPCModule.TrySendRejection(networkManager, info, signature, requestId, isAwaitable, asServer, RpcError.TargetServerNotAllowed);
                return false;
            }

            if (!IsObserver(player))
            {
                if (!isAwaitable)
                    PurrLogger.LogError($"Trying to send TargetRPC to player '{player}' which is not observing '{name}'.",
                        this, filePath: RpcLogSource);
                RPCModule.TrySendRejection(networkManager, info, signature, requestId, isAwaitable, asServer, RpcError.NotObserver);
                return false;
            }

            if (signature.immediate)
                BatchForwardToTarget(module, player, data, signature);
            else
                Send<T>(player, data, signature.channel, signature.mtuExceeded.AsOverride());
            return false;
        }
    }
}
