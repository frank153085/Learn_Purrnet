using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using PurrNet.Logging;
using PurrNet.Packing;
using PurrNet.Transports;

#if !UNITASK_PURRNET_SUPPORT
using RawTask = System.Threading.Tasks.Task;
#else
using Cysharp.Threading.Tasks;
using RawTask = Cysharp.Threading.Tasks.UniTask;
#endif

namespace PurrNet.Modules
{
    public partial class RpcRequestResponseModule
    {
        // A reconnect can reuse both the module and the player ID. Awaiting handlers keep
        // their original session, never a lookup that could resolve to the next login.
        private sealed class ReplySession
        {
            public RpcRequestResponseModule module;
            public readonly PlayerID sender;

            public ReplySession(RpcRequestResponseModule module, PlayerID sender)
            {
                this.module = module;
                this.sender = sender;
            }
        }

        private readonly Dictionary<PlayerID, ReplySession> _replySessions = new();

        private ReplySession GetReplySession(PlayerID sender)
        {
            if (_sessionEnded)
                return null;
            if (!_replySessions.TryGetValue(sender, out var session))
            {
                session = new ReplySession(this, sender);
                _replySessions.Add(sender, session);
            }
            return session;
        }

        private void InvalidateReplies(PlayerID sender)
        {
            if (_replySessions.Remove(sender, out var session))
                session.module = null;
        }

        private void InvalidateReplies()
        {
            foreach (var session in _replySessions.Values)
                session.module = null;
            _replySessions.Clear();
        }

        private readonly struct Reply
        {
            private readonly ReplySession _session;
            private readonly uint _id;
            private readonly Channel _channel;
            private readonly MTUBehaviour _mtu;
            private readonly bool _immediate;

            public Reply(NetworkManager manager, in RPCInfo info, uint id)
            {
                _id = id;
                _channel = info.compileTimeSignature.channel;
                _mtu = info.compileTimeSignature.mtuExceeded;
                _immediate = info.compileTimeSignature.immediate;
                _session = manager is not null && manager.TryGetModule<RpcRequestResponseModule>(info.asServer, out var module)
                    ? module.GetReplySession(info.sender)
                    : null;
            }

            public void Succeed<T>(T result)
            {
                if (_session?.module == null)
                    return;
                using var stream = RPCModule.AllocStream(false);
                Packer<T>.Write(stream, result);
                Send(stream);
            }

            public void Succeed(Type resultType, object result)
            {
                if (_session?.module == null)
                    return;
                if (resultType == typeof(void))
                {
                    Send();
                    return;
                }

                using var stream = RPCModule.AllocStream(false);
                Packer.Write(stream, resultType, result);
                Send(stream);
            }

            public void Send(BitPacker stream = null)
            {
                // Serialization may run user code, including a disconnect.
                var module = _session?.module;
                if (module == null)
                    return;

                var sender = _session.sender;
                if (module._asServer && sender.isServer)
                {
                    module.CompleteResponse(_id, sender, null, ByteData.empty, stream);
                    return;
                }

                var packet = new RpcResponse { id = _id, data = stream?.ToByteData() ?? ByteData.empty };
                try
                {
                    if (!module._asServer && !sender.isServer)
                    {
                        packet.forward = sender;
                        packet.channel = _channel;
                    }

                    var mtu = _mtu.AsOverride();
                    if (_immediate)
                        module.SendImmediateResponse(module._asServer ? sender : (PlayerID?)null, packet, _channel, mtu);
                    else if (module._asServer)
                        module._playersManager.Send(sender, packet, _channel, mtu);
                    else
                        module._playersManager.SendToServer(packet, _channel, mtu);
                }
                catch (Exception error)
                {
                    // The transport may have delivered the packet before throwing.
                    PurrLogger.LogError($"Failed to send RPC response: {error}");
                }
            }

            public void Fail(Exception error)
            {
                PurrLogger.LogError($"Error while processing RPC response: {error}");
                Reject();
            }

            public void Reject()
            {
                try
                {
                    _session?.module?.SendRejection(_session.sender, _id, RpcError.HandlerFailed, _channel, _immediate);
                }
                catch (Exception error)
                {
                    PurrLogger.LogError($"Failed to send RPC rejection: {error}");
                }
            }
        }

        // The generated handler rethrows the original exception for the dispatch logger.
        [UsedByIL]
        public static void RejectFailedInvocation(RPCInfo info, uint reqId)
        {
            new Reply(info.manager, info, reqId).Reject();
        }

        private static IEnumerator WaitThen(IEnumerator coroutine, Reply reply)
        {
            Exception failure = null;
            try
            {
                while (true)
                {
                    object item;
                    try
                    {
                        if (!coroutine.MoveNext())
                            break;
                        item = coroutine.Current;
                    }
                    catch (Exception error)
                    {
                        failure = error;
                        break;
                    }
                    yield return item;
                }
            }
            finally
            {
                try { (coroutine as IDisposable)?.Dispose(); }
                catch (Exception error) { failure ??= error; }
            }

            if (failure == null)
                reply.Send();
            else
                reply.Fail(failure);
        }

        [UsedByIL]
        public static void CompleteRequestWithCoroutine(IEnumerator response, RPCInfo info, uint reqId,
            NetworkManager manager)
        {
            var reply = new Reply(manager, info, reqId);
            try
            {
                manager.StartCoroutine(WaitThen(response, reply));
            }
            catch (Exception error)
            {
                reply.Fail(error);
            }
        }

        [UsedByIL]
        public static async void CompleteRequestWithEmptyResponse(Task response, RPCInfo info, uint reqId,
            NetworkManager manager)
        {
            var reply = new Reply(manager, info, reqId);
            try
            {
                await response;
                reply.Send();
            }
            catch (Exception error)
            {
                reply.Fail(error);
            }
        }

        [UsedByIL]
        public static async void CompleteRequestWithResponse<T>(Task<T> response, RPCInfo info, uint reqId,
            NetworkManager manager)
        {
            var reply = new Reply(manager, info, reqId);
            try
            {
                reply.Succeed(await response);
            }
            catch (Exception error)
            {
                reply.Fail(error);
            }
        }

        [UsedByIL]
        public static async void CompleteRequestWithUniTaskEmptyResponse(RawTask response, RPCInfo info, uint reqId,
            NetworkManager manager)
        {
            var reply = new Reply(manager, info, reqId);
            try
            {
                await response;
                reply.Send();
            }
            catch (Exception error)
            {
                reply.Fail(error);
            }
        }

        [UsedByIL]
        public static async void CompleteRequestWithUniTask<T>(
#if !UNITASK_PURRNET_SUPPORT
            Task<T> response
#else
            UniTask<T> response
#endif
            , RPCInfo info, uint reqId, NetworkManager manager)
        {
            var reply = new Reply(manager, info, reqId);
            try
            {
                reply.Succeed(await response);
            }
            catch (Exception error)
            {
                reply.Fail(error);
            }
        }

        [UsedByIL]
        public static void CompleteRequestWithResponseObject<T>(object task, RPCInfo info, uint reqId,
            NetworkManager manager)
        {
            if (task is Task<T> response)
                CompleteRequestWithResponse(response, info, reqId, manager);
            else
                new Reply(manager, info, reqId).Fail(new InvalidOperationException("Expected a Task<T> response."));
        }

        [UsedByIL]
        public static void CompleteRequestWithUniTaskObject<T>(object task, RPCInfo info, uint reqId,
            NetworkManager manager)
        {
#if !UNITASK_PURRNET_SUPPORT
            if (task is Task<T> response)
#else
            if (task is UniTask<T> response)
#endif
                CompleteRequestWithUniTask(response, info, reqId, manager);
            else
                new Reply(manager, info, reqId).Fail(new InvalidOperationException("Expected a UniTask<T> response."));
        }

        // Reflection RPCs may only know the closed result type at invocation time.
        [UsedByIL]
        public static void CompleteRequestWithResponseObject(object task, RPCInfo info, uint reqId, NetworkManager manager)
            => CompleteRequestWithResponse(task, info, reqId, manager);

        [UsedByIL]
        public static void CompleteRequestWithUniTaskObject(object task, RPCInfo info, uint reqId, NetworkManager manager)
            => CompleteRequestWithUniTask(task, info, reqId, manager);

        [UsedByIL]
        public static void CompleteRequestWithUniTask(object task, RPCInfo info, uint reqId, NetworkManager manager)
            => CompleteRequestWithResponse(task, info, reqId, manager);

        [UsedByIL]
        public static async void CompleteRequestWithResponse(object task, RPCInfo info, uint reqId, NetworkManager manager)
        {
            var reply = new Reply(manager, info, reqId);
            try
            {
                var awaiter = task?.GetType().GetMethod("GetAwaiter", Type.EmptyTypes)?.Invoke(task, null)
                    ?? throw new InvalidOperationException("RPC result is not awaitable.");
                var type = awaiter.GetType();
                var getResult = type.GetMethod("GetResult", Type.EmptyTypes)
                    ?? throw new InvalidOperationException("RPC awaiter has no GetResult method.");
                if (type.GetProperty("IsCompleted")?.GetValue(awaiter) is not true)
                {
                    var onCompleted = type.GetMethod("OnCompleted", new[] { typeof(Action) })
                        ?? throw new InvalidOperationException("RPC awaiter has no OnCompleted method.");
                    var ready = new TaskCompletionSource<bool>();
                    onCompleted.Invoke(awaiter, new object[] { (Action)(() => ready.TrySetResult(true)) });
                    await ready.Task;
                }

                reply.Succeed(getResult.ReturnType, getResult.Invoke(awaiter, null));
            }
            catch (Exception error)
            {
                reply.Fail(error);
            }
        }

        [UsedByIL]
        public static IEnumerator WaitForTask(Task task)
        {
            while (task is { IsCompleted: false })
                yield return null;

            if (task is { IsFaulted: true, Exception: not null })
                throw task.Exception;
        }
    }
}
