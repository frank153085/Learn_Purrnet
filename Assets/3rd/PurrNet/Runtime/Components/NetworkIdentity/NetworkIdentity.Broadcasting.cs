using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
#if UNITASK_PURRNET_SUPPORT
using Cysharp.Threading.Tasks;
#endif
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Pooling;
using PurrNet.Profiler;
using PurrNet.Transports;
using Unity.Profiling;
using Channel = PurrNet.Transports.Channel;

#if !UNITASK_PURRNET_SUPPORT
using RawTask = System.Threading.Tasks.Task;
#else
using RawTask = Cysharp.Threading.Tasks.UniTask;
#endif


namespace PurrNet
{
    public partial class NetworkIdentity
    {
        [UsedByIL]
        protected object CallGeneric(string methodName, GenericRPCHeader rpcHeader)
            => GenericRpcDispatch.Invoke(GetType().TypeHandle, this, methodName, rpcHeader);

        private bool TryResolveRequestModule(RPCType rpcType, ref PlayerID? target,
            out RpcRequestResponseModule module, out InvalidOperationException error)
        {
            if (!this || !networkManager)
            {
                module = null;
                error = new InvalidOperationException("NetworkIdentity is not spawned.");
                return false;
            }

            bool asServer = NetworkIdentityRpcRouting.RequestAsServer(rpcType,
                networkManager.isClient, networkManager.isServer);
            if (!networkManager.TryGetModule(asServer, out module))
            {
                error = new InvalidOperationException("RpcRequestResponseModule module is missing.");
                return false;
            }

            if (rpcType == RPCType.ServerRPC)
                target = PlayerID.Server;
            error = null;
            return true;
        }

        /// <summary>
        /// Used internally to get next RPC id.
        /// Do not use this method directly.
        /// </summary>
        [UsedByIL]
        public Task<T> GetNextId<T>(RPCType rpcType, PlayerID? target, float timeout, out RpcRequest request)
        {
            request = default;
            if (!TryResolveRequestModule(rpcType, ref target, out var module, out var error))
                return Task.FromException<T>(error);

            return module.GetNextId<T>(target, timeout, out request);
        }

        [UsedByIL]
        public RawTask GetNextIdUniTask(RPCType rpcType, PlayerID? target, float timeout, out RpcRequest request)
        {
            request = default;
            if (!TryResolveRequestModule(rpcType, ref target, out var module, out var error))
                return RawTask.FromException(error);

            return module.GetNextIdUniTask(target, timeout, out request);
        }

        [UsedByIL]
#if !UNITASK_PURRNET_SUPPORT
        public Task<T>
#else
        public UniTask<T>
#endif
            GetNextIdUniTask<T>(RPCType rpcType, PlayerID? target, float timeout, out RpcRequest request)
        {
            request = default;
            if (!TryResolveRequestModule(rpcType, ref target, out var module, out var error))
                return RawTask.FromException<T>(error);

            return module.GetNextIdUniTask<T>(target, timeout, out request);
        }

        /// <summary>
        /// Used internally to get next RPC id.
        /// Do not use this method directly.
        /// </summary>
        [UsedByIL]
        public Task GetNextId(RPCType rpcType, PlayerID? target, float timeout, out RpcRequest request)
        {
            request = default;
            if (!TryResolveRequestModule(rpcType, ref target, out var module, out var error))
                return Task.FromException(error);

            return module.GetNextId(target, timeout, out request);
        }

#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
        private Type _myType;
#endif

        [UsedByIL]
        public DisposableList<PlayerID> GetObservers(RPCSignature signature)
        {
            var players = DisposableList<PlayerID>.Create(observers.Count);

            if (signature.targetPlayer != null)
            {
                players.Add(signature.targetPlayer.Value);
                return players;
            }

            var cachedOwner = owner;
            var cachedLocalPlayer = networkManager.localPlayer;

            for (var i = 0; i < observers.Count; i++)
            {
                var player = observers[i];
                bool isLocalPlayer = player == cachedLocalPlayer;

                if (NetworkIdentityRpcRouting.ExcludesObserver(in signature, in player, in cachedOwner, isLocalPlayer))
                {
                    if (isLocalPlayer && isServer && networkManager.keepsHostView)
                        players.Add(PlayerID.hostView);
                    continue;
                }

                players.Add(player);
            }
            return players;
        }

        static readonly ProfilerMarker _sendRPCMarker = new ProfilerMarker($"NetworkIdentity.Broadcasting.SendRPC");
        static readonly ProfilerMarker _validatingRPCMarker = new ProfilerMarker($"NetworkIdentity.Broadcasting.ValidateSendingRPC");
        static readonly ProfilerMarker _validatingRRPCMarker = new ProfilerMarker($"NetworkIdentity.Broadcasting.ValidateIncomingRPC");

        [UsedByIL]
        protected void SendRPC(RPCPacket packet, RPCSignature signature) => TrySendRPC(packet, signature);

        [UsedByIL]
        protected void SendRequestRPC(RPCPacket packet, RPCSignature signature, RpcRequest request)
        {
            if (request.IsPending())
                request.FinishSend(TrySendRPC(packet, signature), signature.rpcName);
        }

        private RpcError TrySendRPC(RPCPacket packet, RPCSignature signature)
        {
            NetworkAssetResolver.serializationSceneHint = null;
#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
            _myType ??= GetType();
#endif
            var error = CheckOutgoingRPC(in signature, out var module);
            if (error != RpcError.None)
                return error;

            if (signature.bufferLast)
                module.AppendToBufferedRPCs(packet, signature);

#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
            return DispatchRPC(_myType, module, ref packet, ref signature, false, default(IdentityBatch));
#else
            return DispatchRPC(null, module, ref packet, ref signature, false, default(IdentityBatch));
#endif
        }

        public bool ValidateSendingRPC(RPCSignature signature, out RPCModule module) =>
            CheckOutgoingRPC(in signature, out module) == RpcError.None;

        internal RpcError CheckOutgoingRPC(in RPCSignature signature, out RPCModule module)
        {
            using var marker = _validatingRPCMarker.Auto();
            if (!isSpawned)
            {
                if (NetworkIdentityRpcRouting.ShouldLogSendFailure(in signature))
                {
                    PurrLogger.LogError(
                        $"Trying to send RPC `{signature.rpcName}` from '{GetType().Name}' which is not spawned.",
                        this);
                }
                module = null;
                return RpcError.Unknown;
            }

            if (!networkManager)
            {
                if (NetworkIdentityRpcRouting.ShouldLogSendFailure(in signature))
                {
                    PurrLogger.LogError(
                        $"Trying to send RPC `{signature.rpcName}` from `{GetType().Name}` whose NetworkManager was destroyed.\n" +
                        "This object is left over from a previous session; something (e.g. an event subscription) still references it.");
                }
                module = null;
                return RpcError.Unknown;
            }

            if (!networkManager.TryGetRpcModule(networkManager.isServer, out module))
            {
                if (NetworkIdentityRpcRouting.ShouldLogSendFailure(in signature))
                {
                    PurrLogger.LogError(
                        $"Trying to send RPC `{signature.rpcName}` from `{GetType().Name}` but RPCModule is missing for `{(networkManager.isServer ? "server" : "client")}`.",
                        this);
                }
                return RpcError.Unknown;
            }

            var rules = networkManager.networkRules;
            bool shouldIgnoreOwnership = rules && rules.ShouldIgnoreRequireOwner();

            if (!shouldIgnoreOwnership && signature.requireOwnership && !isOwner)
            {
                if (NetworkIdentityRpcRouting.ShouldLogSendFailure(in signature))
                    PurrLogger.LogError(
                        $"Trying to send RPC '{signature.rpcName}' from '{GetType().Name}' without ownership.",
                        this);
                return RpcError.RequireOwnership;
            }

            bool shouldIgnore = rules && rules.ShouldIgnoreRequireServer();

            if (!shouldIgnore && signature.requireServer && !networkManager.isServer)
            {
                if (NetworkIdentityRpcRouting.ShouldLogSendFailure(in signature))
                    PurrLogger.LogError(
                        $"Trying to send RPC '{signature.rpcName}' from '{GetType().Name}' without server.",
                        this);
                return RpcError.ServerRequired;
            }

            return RpcError.None;
        }

        public void Send<T>(PlayerID player, T packet, Channel method = Channel.ReliableOrdered,
            MTUExceededBehaviour? mtuOverride = null)
        {
            if (networkManager.isServer)
                networkManager.GetModule<PlayersManager>(true).Send(player, packet, method, mtuOverride);
        }

        public void Send<T>(IReadOnlyList<PlayerID> players, T data, Channel method = Channel.ReliableOrdered,
            MTUExceededBehaviour? mtuOverride = null)
        {
            if (networkManager.isServer)
                networkManager.GetModule<PlayersManager>(true).Send(players, data, method, mtuOverride);
        }
    }
}
