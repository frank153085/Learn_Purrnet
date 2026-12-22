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
        internal readonly struct InstanceGenericKey : IEquatable<InstanceGenericKey>
        {
            readonly string _methodName;
            readonly Type _caller;
            readonly Type[] _types;
            readonly int _typesHash;

            public InstanceGenericKey(string methodName, Type caller, Type[] types)
            {
                _methodName = methodName;
                _caller = caller;
                _types = types;

                var hash = new HashCode();
                for (int i = 0; i < types.Length; i++)
                    hash.Add(types[i]);
                _typesHash = hash.ToHashCode();
            }

            // Used when storing this key in a long-lived dictionary, since the source
            // `types` array comes from a pool and gets recycled after the call.
            public InstanceGenericKey CloneForStorage()
            {
                return new InstanceGenericKey(_methodName, _caller, (Type[])_types.Clone());
            }

            public override int GetHashCode() =>
                HashCode.Combine(_methodName, _caller, _typesHash);

            public bool Equals(InstanceGenericKey other)
            {
                if (_methodName != other._methodName || _caller != other._caller ||
                    _typesHash != other._typesHash)
                    return false;

                if (_types.Length != other._types.Length)
                    return false;

                for (int i = 0; i < _types.Length; i++)
                {
                    if (_types[i] != other._types[i])
                        return false;
                }

                return true;
            }

            public override bool Equals(object obj)
            {
                return obj is InstanceGenericKey other && Equals(other);
            }
        }

        internal static readonly Dictionary<InstanceGenericKey, MethodInfo> genericMethods =
            new Dictionary<InstanceGenericKey, MethodInfo>();

        [UsedByIL]
        protected object CallGeneric(string methodName, GenericRPCHeader rpcHeader)
        {
            var key = new InstanceGenericKey(methodName, GetType(), rpcHeader.types);

            if (!genericMethods.TryGetValue(key, out var gmethod))
            {
                var method = GetType().GetMethod(methodName,
                    BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                gmethod = method?.MakeGenericMethod(rpcHeader.types);

                genericMethods.Add(key.CloneForStorage(), gmethod);
            }

            if (gmethod == null)
            {
                PurrLogger.LogError($"Calling generic RPC failed. Method '{methodName}' not found.");
                return null;
            }

            try
            {
                var res = gmethod.Invoke(this, rpcHeader.values);
                PreciseArrayPool<Type>.Return(rpcHeader.types);
                PreciseArrayPool<object>.Return(rpcHeader.values);
                return res;
            }
            catch (TargetInvocationException e)
            {
                var actualException = e.InnerException;

                if (actualException != null)
                {
                    PurrLogger.LogException(actualException);
                    throw BypassLoggingException.instance;
                }

                throw;
            }
        }

        private bool TryResolveRequestModule(RPCType rpcType, ref PlayerID? target,
            out RpcRequestResponseModule module, out InvalidOperationException error)
        {
            if (!networkManager)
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
        protected void SendRPC(RPCPacket packet, RPCSignature signature)
        {
            NetworkAssetResolver.serializationSceneHint = null;
#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
            _myType ??= GetType();
#endif
            if (!ValidateSendingRPC(signature, out var module))
                return;

            if (signature.bufferLast)
                module.AppendToBufferedRPCs(packet, signature);

#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
            SendRPCNormal(_myType, module, packet, signature);
#else
            SendRPCNormal(null, module, packet, signature);
#endif
        }

        public bool ValidateSendingRPC(RPCSignature signature, out RPCModule module)
        {
            _validatingRPCMarker.Begin();
            bool valid = TryPrepareOutgoingRPC(in signature, out module);
            _validatingRPCMarker.End();
            return valid;
        }

        private bool TryPrepareOutgoingRPC(in RPCSignature signature, out RPCModule module)
        {
            if (!isSpawned)
            {
                if (NetworkIdentityRpcRouting.ShouldLogSendFailure(in signature))
                {
                    PurrLogger.LogError(
                        $"Trying to send RPC `{signature.rpcName}` from '{GetType().Name}' which is not spawned.",
                        this);
                }
                module = null;
                return false;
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
                return false;
            }

            if (!networkManager.TryGetRpcModule(networkManager.isServer, out module))
            {
                if (NetworkIdentityRpcRouting.ShouldLogSendFailure(in signature))
                {
                    PurrLogger.LogError(
                        $"Trying to send RPC `{signature.rpcName}` from `{GetType().Name}` but RPCModule is missing for `{(networkManager.isServer ? "server" : "client")}`.",
                        this);
                }
                return false;
            }

            var rules = networkManager.networkRules;
            bool shouldIgnoreOwnership = rules && rules.ShouldIgnoreRequireOwner();

            if (!shouldIgnoreOwnership && signature.requireOwnership && !isOwner)
            {
                if (NetworkIdentityRpcRouting.ShouldLogSendFailure(in signature))
                    PurrLogger.LogError(
                        $"Trying to send RPC '{signature.rpcName}' from '{GetType().Name}' without ownership.",
                        this);
                return false;
            }

            bool shouldIgnore = rules && rules.ShouldIgnoreRequireServer();

            if (!shouldIgnore && signature.requireServer && !networkManager.isServer)
            {
                if (NetworkIdentityRpcRouting.ShouldLogSendFailure(in signature))
                    PurrLogger.LogError(
                        $"Trying to send RPC '{signature.rpcName}' from '{GetType().Name}' without server.",
                        this);
                return false;
            }

            return true;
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
