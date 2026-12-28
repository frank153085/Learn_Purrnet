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

                if (!networkManager.TryGetRpcModule(networkManager.isServer, out var module))
                    return false;

                if (RpcAdmission.RequiresOwner(signature, rules) && info.sender != owner)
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

                if (RpcAdmission.RequiresServer(signature, rules))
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
                    case RPCType.ObserversRPC:
                        return ForwardObserversRPC(module, in info, in signature, data, ownerOnly);
                    case RPCType.TargetRPC:
                        if (ownerOnly && data.targetPlayerId != owner)
                            return !isClient;

                        return ForwardTargetRPC(module, in info, in signature, data, requestId, isAwaitable);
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

            var filter = new ObserverFilter(in signature, info.sender, cachedOwner, ownerOnly);
            using var players = DisposableList<PlayerID>.Create(observers.Count);
            for (int i = 0; i < observers.Count; ++i)
            {
                var observer = observers[i];
                if (!filter.ShouldSkip(observer))
                    players.Add(observer);
            }

            // Preserve the immediate lane on the relay hop as well.
            if (signature.immediate)
                module.BatchToTargets(players, data, signature.channel, signature.mtuExceeded, immediate: true);
            else
                Send(players, data, signature.channel, signature.mtuExceeded.AsOverride());
            AppendToBufferedRPCs(signature, data, module);
            return !isClient;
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

        private bool ForwardTargetRPC<T>(RPCModule module, in RPCInfo info, in RPCSignature signature, T data,
            uint requestId, bool isAwaitable) where T : struct, IRpc
        {
            var player = data.targetPlayerId;
            var error = RpcAdmission.CheckTarget(player, networkManager.networkRules, this);
            if (error != RpcError.None)
            {
                if (!isAwaitable)
                {
                    var message = error == RpcError.TargetServerNotAllowed
                        ? $"Trying to send TargetRPC to server `{name}` but `NetworkRules` don't allow for this."
                        : $"Trying to send TargetRPC to player '{player}' which is not observing '{name}'.";
                    PurrLogger.LogError(message, this, filePath: RpcLogSource);
                }
                RPCModule.TrySendRejection(networkManager, info, signature, requestId, isAwaitable, true, error);
                return false;
            }

            bool executeHere = player == PlayerID.Server;
            if (!executeHere)
            {
                if (signature.immediate)
                    module.BatchToTarget(player, data, signature.channel, signature.mtuExceeded, immediate: true);
                else
                    Send(player, data, signature.channel, signature.mtuExceeded.AsOverride());
            }

            AppendToBufferedRPCs(signature, data, module);
            return executeHere;
        }
    }
}
