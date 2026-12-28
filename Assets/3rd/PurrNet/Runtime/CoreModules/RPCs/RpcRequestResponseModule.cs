using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using PurrNet.Logging;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using UnityEngine;
using Channel = PurrNet.Transports.Channel;

#if !UNITASK_PURRNET_SUPPORT
using RawTask = System.Threading.Tasks.Task;
#else
using Cysharp.Threading.Tasks;
using RawTask = Cysharp.Threading.Tasks.UniTask;
#endif

namespace PurrNet.Modules
{
    public struct RpcRequest
    {
        [UsedByIL] public uint id;
        public PlayerID? target;

        public float timeSent;
        public float timeout;

        internal IRpcRequestCompleter completer;

        // Local only. Host requests may be owned by the client-side table even
        // when the packet is dispatched through the server-side RPC module.
        [DontPack] internal RpcRequestResponseModule registry;

        [UsedByIL]
        public bool IsPending() => registry != null && registry.IndexOfPending(in this) >= 0;

        internal void FinishSend(RpcError error, string method)
        {
            if (error == RpcError.None) return;
            FailSend(error == RpcError.Unknown
                ? new InvalidOperationException($"RPC '{method}' could not be dispatched locally.")
                : new RpcRejectedException(error, $"RPC '{method}' was rejected locally: {error}"));
        }

        [UsedByIL]
        public void FailSend(Exception failure) => registry?.FailLocal(in this, failure);
    }

    internal interface IRpcRequestCompleter
    {
        void Respond(BitPacker stream);
        void Fail(Exception exception);
    }

    internal sealed class TaskRequestCompleter : IRpcRequestCompleter
    {
        private readonly TaskCompletionSource<bool> _tcs = new TaskCompletionSource<bool>();
        public Task task => _tcs.Task;
        public void Respond(BitPacker stream) => _tcs.SetResult(true);
        public void Fail(Exception exception) => _tcs.SetException(exception);
    }

    internal sealed class TaskRequestCompleter<T> : IRpcRequestCompleter
    {
        private readonly TaskCompletionSource<T> _tcs = new TaskCompletionSource<T>();
        public Task<T> task => _tcs.Task;

        public void Respond(BitPacker stream)
        {
            T response = default;
            Packer<T>.Read(stream, ref response);
            _tcs.SetResult(response);
        }

        public void Fail(Exception exception) => _tcs.SetException(exception);
    }

    internal sealed class UniTaskRequestCompleter : IRpcRequestCompleter
    {
#if !UNITASK_PURRNET_SUPPORT
        private readonly TaskCompletionSource<bool> _tcs = new TaskCompletionSource<bool>();
#else
        private readonly UniTaskCompletionSource<bool> _tcs = new UniTaskCompletionSource<bool>();
#endif
        public RawTask task => _tcs.Task;
        public void Respond(BitPacker stream) => _tcs.TrySetResult(true);
        public void Fail(Exception exception) => _tcs.TrySetException(exception);
    }

    internal sealed class UniTaskRequestCompleter<T> : IRpcRequestCompleter
    {
#if !UNITASK_PURRNET_SUPPORT
        private readonly TaskCompletionSource<T> _tcs = new TaskCompletionSource<T>();
        public Task<T> task => _tcs.Task;
#else
        private readonly UniTaskCompletionSource<T> _tcs = new UniTaskCompletionSource<T>();
        public UniTask<T> task => _tcs.Task;
#endif

        public void Respond(BitPacker stream)
        {
            T response = default;
            Packer<T>.Read(stream, ref response);
            _tcs.TrySetResult(response);
        }

        public void Fail(Exception exception) => _tcs.TrySetException(exception);
    }

    public struct RpcResponse
    {
        public PlayerID? sender;
        public PlayerID? forward;
        public Channel? channel;
        public PackedUInt id;
        public ByteData data;
    }

    public struct RpcRejection
    {
        public PlayerID? sender;
        public PlayerID? forward;
        public Channel? channel;
        public PackedUInt id;
        public RpcError error;
    }

    /// <summary>
    /// Envelope for responses to immediate RPCs; registered as an immediate broadcast
    /// type so the response dispatches on arrival instead of waiting for the tick.
    /// </summary>
    public struct ImmediateRpcResponse
    {
        public RpcResponse response;
    }

    /// <inheritdoc cref="ImmediateRpcResponse"/>
    public struct ImmediateRpcRejection
    {
        public RpcRejection rejection;
    }

    [PackerDependencies]
    public partial class RpcRequestResponseModule : INetworkModule, IFixedUpdate, IPromoteToServerModule, IConnectionStateListener
    {
        private readonly NetworkManager _manager;
        private readonly PlayersManager _playersManager;
        private readonly List<RpcRequest> _requests = new List<RpcRequest>();
        internal int pendingRequestCount => _requests.Count;

        private bool _sessionEnded;
        private bool _asServer;

        public RpcRequestResponseModule(NetworkManager manager, PlayersManager playersManager, bool asServer)
        {
            _asServer = asServer;
            _playersManager = playersManager;
            _manager = manager;
        }

        public void PromoteToServerModule()
        {
            EndSession();
            _asServer = true;
            _sessionEnded = false;
        }

        public void PostPromoteToServerModule() { }

        public void Enable(bool asServer)
        {
            _sessionEnded = false;
            _playersManager.Subscribe<RpcResponse>(OnRpcResponse);
            _playersManager.Subscribe<RpcRejection>(OnRpcRejection);
            _playersManager.RegisterImmediateType<ImmediateRpcResponse>();
            _playersManager.Subscribe<ImmediateRpcResponse>(OnImmediateRpcResponse);
            _playersManager.RegisterImmediateType<ImmediateRpcRejection>();
            _playersManager.Subscribe<ImmediateRpcRejection>(OnImmediateRpcRejection);
            _playersManager.onPlayerLeft += OnPlayerLeft;
        }

        public void Disable(bool asServer)
        {
            _playersManager.Unsubscribe<RpcResponse>(OnRpcResponse);
            _playersManager.Unsubscribe<RpcRejection>(OnRpcRejection);
            _playersManager.Unsubscribe<ImmediateRpcResponse>(OnImmediateRpcResponse);
            _playersManager.UnregisterImmediateType<ImmediateRpcResponse>();
            _playersManager.Unsubscribe<ImmediateRpcRejection>(OnImmediateRpcRejection);
            _playersManager.UnregisterImmediateType<ImmediateRpcRejection>();
            _playersManager.onPlayerLeft -= OnPlayerLeft;
            EndSession();
        }

        void IConnectionStateListener.OnConnectionState(ConnectionState state, bool asServer)
        {
            if (state == ConnectionState.Disconnected)
                EndSession();
            else if (state == ConnectionState.Connected)
                _sessionEnded = false;
        }

        internal void EndSession()
        {
            if (_sessionEnded)
                return;

            _sessionEnded = true;
            InvalidateReplies();
            if (_requests.Count == 0)
                return;

            // Completions can run user code synchronously, including another disconnect,
            // a late response, or a reconnect that reuses this module during migration.
            using var pending = DisposableList<RpcRequest>.Create(_requests);
            _requests.Clear();
            foreach (var request in pending.list)
                FailDisconnected(request);
        }

        private static void FailDisconnected(RpcRequest request)
        {
            var target = request.target ?? PlayerID.Server;
            try
            {
                request.completer.Fail(new RpcTargetDisconnectedException(target,
                    $"Async RPC with request id of '{request.id}' failed because target player '{target}' disconnected."));
            }
            catch (Exception e)
            {
                PurrLogger.LogError($"Error while failing RPC request after target disconnect: {e}");
            }
        }

        private void OnPlayerLeft(PlayerID player, bool asServer)
        {
            InvalidateReplies(player);
            if (player.isServer || _requests.Count == 0)
                return;

            // A synchronous continuation may start the next login or process a timeout.
            // Detach the entire old batch first, preserving the order of both groups.
            List<RpcRequest> leaving = null;
            int keep = 0;
            for (int i = 0; i < _requests.Count; i++)
            {
                var request = _requests[i];
                if (request.target == player)
                    (leaving ??= ListPool<RpcRequest>.Instantiate()).Add(request);
                else
                {
                    if (keep != i)
                        _requests[keep] = request;
                    keep++;
                }
            }

            if (leaving == null)
                return;

            _requests.RemoveRange(keep, leaving.Count);
            try
            {
                foreach (var request in leaving)
                    FailDisconnected(request);
            }
            finally
            {
                ListPool<RpcRequest>.Destroy(leaving);
            }
        }

        // Remove first because a continuation may synchronously dispatch another reply.
        private bool TryTakeRequest(uint id, PlayerID responder, out RpcRequest request,
            bool rejectedBeforeForwarding = false)
        {
            for (int i = 0; i < _requests.Count; i++)
            {
                var candidate = _requests[i];
                if (candidate.id != id)
                    continue;
                if (!rejectedBeforeForwarding && candidate.target.HasValue && candidate.target.Value != responder)
                    continue;

                _requests.RemoveAt(i);
                request = candidate;
                return true;
            }

            request = default;
            return false;
        }

        private void OnRpcResponse(PlayerID conn, RpcResponse data, bool asServer)
            => HandleRpcResponse(conn, data, asServer, false);

        private void OnImmediateRpcResponse(PlayerID conn, ImmediateRpcResponse data, bool asServer)
            => HandleRpcResponse(conn, data.response, asServer, true);

        private void HandleRpcResponse(PlayerID conn, RpcResponse data, bool asServer, bool immediate)
        {
            var localPlayer = _manager.localPlayer;

            switch (asServer)
            {
                case true when data.forward.HasValue && data.forward != localPlayer:
                    data.sender = conn;
                    var relayChannel = data.channel ?? Channel.ReliableOrdered;
                    if (immediate)
                        SendImmediateResponse(data.forward.Value, data, relayChannel, null);
                    else
                        _playersManager.Send(data.forward.Value, data, relayChannel);
                    return;
                case true:
                    data.sender = null;
                    break;
                case false when data.forward.HasValue && data.forward != localPlayer:
                    return;
            }

            CompleteResponse(data.id, data.sender ?? conn, data.data);
        }

        private void CompleteResponse(uint id, PlayerID responder, ByteData data, BitPacker localStream = null)
        {
            if (!TryTakeRequest(id, responder, out var request))
                return;

            try
            {
                // A loopback caller still owns its encoded result. Decode in place and let
                // that caller return it to the pool, even if the request continuation throws.
                using var rented = localStream == null ? RPCModule.AllocStream(false) : null;
                var stream = localStream ?? rented;
                if (rented != null)
                    rented.WriteBytes(data);
                stream.ResetPositionAndMode(true);
                request.completer.Respond(stream);
            }
            catch (Exception e)
            {
                PurrLogger.LogError($"Error while processing RPC response: {e}");
                request.completer.Fail(e);
            }
        }

        private void OnRpcRejection(PlayerID conn, RpcRejection data, bool asServer)
            => HandleRpcRejection(conn, data, asServer, false);

        private void OnImmediateRpcRejection(PlayerID conn, ImmediateRpcRejection data, bool asServer)
            => HandleRpcRejection(conn, data.rejection, asServer, true);

        private void HandleRpcRejection(PlayerID conn, RpcRejection data, bool asServer, bool immediate)
        {
            var localPlayer = _manager.localPlayer;

            switch (asServer)
            {
                case true when data.forward.HasValue && data.forward != localPlayer:
                    data.sender = conn;
                    var relayChannel = data.channel ?? Channel.ReliableOrdered;
                    if (immediate)
                        SendImmediateRejection(data.forward.Value, data, relayChannel);
                    else
                        _playersManager.Send(data.forward.Value, data, relayChannel);
                    return;
                case true:
                    data.sender = null;
                    break;
                case false when data.forward.HasValue && data.forward != localPlayer:
                    return;
            }

            // A direct validation denial has no relay destination or player ID.
            // Handler failures still have to come from the requested target.
            bool rejectedBeforeForwarding = !asServer && conn.isServer && !data.sender.HasValue &&
                !data.forward.HasValue && data.error is RpcError.NotObserver or RpcError.RequireOwnership
                    or RpcError.ServerRequired or RpcError.Unknown;
            if (!TryTakeRequest(data.id, data.sender ?? conn, out var request, rejectedBeforeForwarding))
                return;

            try
            {
                request.completer.Fail(new RpcRejectedException(data.error));
            }
            catch (Exception e)
            {
                PurrLogger.LogError($"Error while processing RPC rejection: {e}");
            }
        }

        public void SendRejection(PlayerID originalSender, uint requestId, RpcError error, Channel channel,
            bool immediate = false)
        {
            var rejection = new RpcRejection
            {
                id = requestId,
                error = error,
                channel = channel
            };

            if (_asServer)
            {
                if (originalSender.isServer)
                {
                    OnRpcRejection(PlayerID.Server, rejection, true);
                    return;
                }

                if (immediate)
                    SendImmediateRejection(originalSender, rejection, channel);
                else
                    _playersManager.Send(originalSender, rejection, channel);
                return;
            }

            if (!originalSender.isServer)
                rejection.forward = originalSender;

            if (immediate)
                SendImmediateRejection(null, rejection, channel);
            else
                _playersManager.SendToServer(rejection, channel);
        }

        private void SendImmediateRejection(PlayerID? target, RpcRejection rejection, Channel channel)
        {
            var wrapped = new ImmediateRpcRejection { rejection = rejection };

            if (target.HasValue)
                _playersManager.Send(target.Value, wrapped, channel);
            else
                _playersManager.SendToServer(wrapped, channel);

            if (_manager.TryGetModule<RPCModule>(_asServer, out var rpcModule))
                rpcModule.MarkImmediateContentPending();
        }

        private static bool TryResolveStaticRequest(RPCType rpcType, ref PlayerID? target,
            out RpcRequestResponseModule module, out InvalidOperationException error)
        {
            var manager = NetworkManager.main;
            if (!manager)
            {
                module = null;
                error = new InvalidOperationException(
                    "NetworkManager is not initialized. Make sure you have a NetworkManager active.");
                return false;
            }

            bool asServer = NetworkIdentityRpcRouting.RequestAsServer(rpcType, manager.isClient, manager.isServer);
            if (!manager.TryGetModule(asServer, out module))
            {
                error = new InvalidOperationException("RpcRequestResponseModule is not initialized.");
                return false;
            }

            if (rpcType == RPCType.ServerRPC)
                target = PlayerID.Server;
            error = null;
            return true;
        }

        [UsedByIL]
        public static Task GetNextIdStatic(PlayerID? target, RPCType rpcType, float timeout, out RpcRequest request)
        {
            request = default;
            if (!TryResolveStaticRequest(rpcType, ref target, out var module, out var error))
                return Task.FromException(error);

            return module.GetNextId(target, timeout, out request);
        }

        [UsedByIL]
        public static Task<T> GetNextIdStatic<T>(PlayerID? target, RPCType rpcType, float timeout,
            out RpcRequest request)
        {
            request = default;
            if (!TryResolveStaticRequest(rpcType, ref target, out var module, out var error))
                return Task.FromException<T>(error);

            return module.GetNextId<T>(target, timeout, out request);
        }

        [UsedByIL]
        public static RawTask GetNextIdUniTaskStatic(PlayerID? target, RPCType rpcType, float timeout,
            out RpcRequest request)
        {
            request = default;
            if (!TryResolveStaticRequest(rpcType, ref target, out var module, out var error))
                return RawTask.FromException(error);

            return module.GetNextIdUniTask(target, timeout, out request);
        }

        [UsedByIL]
#if !UNITASK_PURRNET_SUPPORT
        public static Task<T>
#else
        public static UniTask<T>
#endif
        GetNextIdUniTaskStatic<T>(PlayerID? target, RPCType rpcType, float timeout,
            out RpcRequest request)
        {
            request = default;
            if (!TryResolveStaticRequest(rpcType, ref target, out var module, out var error))
                return RawTask.FromException<T>(error);

            return module.GetNextIdUniTask<T>(target, timeout, out request);
        }

        public Task GetNextId(PlayerID? target, float timeout, out RpcRequest request)
        {
            var completer = new TaskRequestCompleter();
            request = NewRequest(target, timeout, completer);
            return completer.task;
        }

        public RawTask GetNextIdUniTask(PlayerID? target, float timeout, out RpcRequest request)
        {
            var completer = new UniTaskRequestCompleter();
            request = NewRequest(target, timeout, completer);
            return completer.task;
        }

#if !UNITASK_PURRNET_SUPPORT
        public Task<T>
#else
        public UniTask<T>
#endif
        GetNextIdUniTask<T>(PlayerID? target, float timeout, out RpcRequest request)
        {
            var completer = new UniTaskRequestCompleter<T>();
            request = NewRequest(target, timeout, completer);
            return completer.task;
        }

        public Task<T> GetNextId<T>(PlayerID? target, float timeout, out RpcRequest request)
        {
            var completer = new TaskRequestCompleter<T>();
            request = NewRequest(target, timeout, completer);
            return completer.task;
        }

        private RpcRequest NewRequest(PlayerID? target, float timeout, IRpcRequestCompleter completer)
        {
            var request = new RpcRequest
            {
                id = _manager.NextRpcRequestId(),
                target = target,
                timeSent = Time.unscaledTime,
                timeout = timeout,
                registry = this,
                completer = completer
            };
            if (_sessionEnded)
                FailDisconnected(request);
            else
                _requests.Add(request);
            return request;
        }

        // A freshly allocated request is normally last. The completer also
        // distinguishes a stale handle after an id is reused in a new session.
        internal int IndexOfPending(in RpcRequest request)
        {
            for (int i = _requests.Count - 1; i >= 0; --i)
            {
                var candidate = _requests[i];
                if (candidate.id == request.id && ReferenceEquals(candidate.completer, request.completer))
                    return i;
            }
            return -1;
        }

        internal void FailLocal(in RpcRequest request, Exception failure)
        {
            int index = IndexOfPending(in request);
            if (index < 0) return;

            // A continuation can synchronously disconnect or issue another request.
            _requests.RemoveAt(index);
            request.completer.Fail(failure);
        }

        public void FixedUpdate()
        {
            for (int i = 0; i < _requests.Count; i++)
            {
                var request = _requests[i];
                if (Time.unscaledTime - request.timeSent > request.timeout)
                {
                    _requests.RemoveAt(i);
                    i--;
                    request.completer.Fail(new TimeoutException(
                        $"Async RPC with request id of '{request.id}' timed out after {request.timeout} seconds."));
                }
            }
        }

        private void SendImmediateResponse(PlayerID? target, RpcResponse responsePacket, Channel channel,
            MTUExceededBehaviour? mtuOverride)
        {
            var wrapped = new ImmediateRpcResponse { response = responsePacket };

            if (target.HasValue)
                _playersManager.Send(target.Value, wrapped, channel, mtuOverride);
            else
                _playersManager.SendToServer(wrapped, channel, mtuOverride);

            // the response bypasses the immediate RPC batch, so poke the module
            // to still force a transport send this frame
            if (_manager.TryGetModule<RPCModule>(_asServer, out var rpcModule))
                rpcModule.MarkImmediateContentPending();
        }
    }
}
