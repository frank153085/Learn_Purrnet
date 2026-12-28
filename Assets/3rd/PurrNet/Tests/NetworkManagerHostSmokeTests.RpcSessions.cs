using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed partial class NetworkManagerHostSmokeTests
    {
        private RPCInfo ReplyInfo(bool asServer, bool immediate = false) => new RPCInfo
        {
            manager = manager,
            sender = asServer ? manager.localPlayer : PlayerID.Server,
            asServer = asServer,
            compileTimeSignature = new RPCSignature { channel = Channel.ReliableOrdered, immediate = immediate }
        };

        private static void AssertHandlerFailed(Task task)
        {
            Assert.IsTrue(task.IsFaulted, $"Expected failure, got {task.Status}");
            var exception = task.Exception.GetBaseException();
            Assert.IsInstanceOf<RpcRejectedException>(exception, exception.ToString());
            Assert.AreEqual(RpcError.HandlerFailed, ((RpcRejectedException)exception).error);
        }

        [UnityTest]
        public IEnumerator RpcSessionLeavingPlayerDetachesAllRequestsBeforeTheFirstContinuation()
        {
            manager.StartHost();
            yield return WaitForHost("leaving player");
            var server = manager.GetModule<RpcRequestResponseModule>(true);
            var player = manager.localPlayer;
            var first = server.GetNextId(player, 60, out _);
            var second = server.GetNextId<int>(player, -1, out _);
            var unrelated = server.GetNextId(PlayerID.Server, 60, out var keep);
            var continuation = first.ContinueWith(_ => server.FixedUpdate(), TaskContinuationOptions.ExecuteSynchronously);
            _host.GetComponent<LocalTransport>().Disconnect();
            Assert.AreEqual(TaskStatus.RanToCompletion, continuation.Status);
            AssertDisconnected(first, player);
            AssertDisconnected(second, player);
            Assert.IsFalse(unrelated.IsCompleted);
            var loopback = new RPCInfo { manager = manager, sender = PlayerID.Server, asServer = true };
            RpcRequestResponseModule.CompleteRequestWithEmptyResponse(Task.CompletedTask, loopback, keep.id, manager);
            Assert.AreEqual(TaskStatus.RanToCompletion, unrelated.Status);
        }

        [UnityTest]
        public IEnumerator RpcSessionDelayedHandlersDoNotReplyToTheNextLogin()
        {
            manager.StartHost();
            yield return WaitForHost("old handler");
            var info = ReplyInfo(true);
            var delayed = new TaskCompletionSource<int>();
            RpcRequestResponseModule.CompleteRequestWithEmptyResponse(delayed.Task, info, 501, manager);
            RpcRequestResponseModule.CompleteRequestWithResponse(delayed.Task, ReplyInfo(true, true), 502, manager);
            RpcRequestResponseModule.CompleteRequestWithResponseObject((object)delayed.Task, info, 503, manager);

            _host.GetComponent<LocalTransport>().Disconnect();
            manager.StartClient();
            yield return WaitForHost("reused player");
            Assert.AreEqual(info.sender, manager.localPlayer);

            var results = new List<uint>();
            var receiver = manager.GetModule<PlayersManager>(false);
            receiver.Subscribe<RpcResponse>((_, packet, _) => results.Add(packet.id));
            receiver.Subscribe<ImmediateRpcResponse>((_, packet, _) => results.Add(packet.response.id));
            delayed.SetResult(20);
            yield return null;
            RpcRequestResponseModule.CompleteRequestWithResponse(Task.FromResult(21), ReplyInfo(true), 504, manager);
            yield return WaitFor(manager, () => results.Contains(504), "live response after reconnect");
            CollectionAssert.AreEqual(new uint[] { 504 }, results);
        }

        [UnityTest]
        public IEnumerator RpcSessionTransferInvalidatesPendingHandlersEvenWhenTheModuleIsReused()
        {
            manager.StartHost();
            yield return WaitForHost("before handler transfer");
            var oldModule = manager.GetModule<RpcRequestResponseModule>(false);
            var delayed = new TaskCompletionSource<int>();
            RpcRequestResponseModule.CompleteRequestWithResponse(delayed.Task, ReplyInfo(false), 701, manager);
            manager.TransferToNewServer();
            yield return WaitFor(manager, () => manager.clientState == ConnectionState.Connecting, "transfer connect");
            manager.StartServer();
            yield return WaitForHost("handler transfer");
            yield return WaitFor(manager, () => !manager.isTranferingToNewServer, "handler transfer complete");
            Assert.AreSame(oldModule, manager.GetModule<RpcRequestResponseModule>(false));
            var results = new List<uint>();
            manager.GetModule<PlayersManager>(true).Subscribe<RpcResponse>((_, packet, _) => results.Add(packet.id));
            delayed.SetResult(30);
            yield return null;
            RpcRequestResponseModule.CompleteRequestWithResponse(Task.FromResult(31), ReplyInfo(false), 702, manager);
            yield return WaitFor(manager, () => results.Contains(702), "fresh response after transfer");
            CollectionAssert.AreEqual(new uint[] { 702 }, results);
        }

        [UnityTest]
        public IEnumerator RpcSessionFailedTasksRejectOnceOnBothLanesAndSuccessfulCallsStillComplete()
        {
            manager.StartHost();
            yield return WaitForHost("task rejection");
            var caller = manager.GetModule<RpcRequestResponseModule>(false);
            var receiver = manager.GetModule<PlayersManager>(false);
            var responses = new List<uint>();
            var rejections = new List<uint>();
            var immediate = new List<uint>();
            receiver.Subscribe<RpcResponse>((_, packet, _) => responses.Add(packet.id));
            receiver.Subscribe<RpcRejection>((_, packet, _) => rejections.Add(packet.id));
            receiver.Subscribe<ImmediateRpcRejection>((_, packet, _) => immediate.Add(packet.rejection.id));

            var a = caller.GetNextId(PlayerID.Server, 1, out var empty);
            var b = caller.GetNextId<int>(PlayerID.Server, 1, out var typed);
            var c = caller.GetNextId<int>(PlayerID.Server, 1, out var boxed);
            var d = caller.GetNextId<int>(PlayerID.Server, 1, out var normal);
            var failed = new TaskCompletionSource<int>();
            RpcRequestResponseModule.CompleteRequestWithEmptyResponse(failed.Task, ReplyInfo(true), empty.id, manager);
            RpcRequestResponseModule.CompleteRequestWithResponse(failed.Task, ReplyInfo(true, true), typed.id, manager);
            RpcRequestResponseModule.CompleteRequestWithResponseObject((object)failed.Task, ReplyInfo(true), boxed.id, manager);
            for (int i = 0; i < 3; i++)
                LogAssert.Expect(LogType.Error, new Regex("(?s)Error while processing RPC response: .*handler failed"));
            failed.SetException(new InvalidOperationException("handler failed"));
            RpcRequestResponseModule.CompleteRequestWithResponse(Task.FromResult(73), ReplyInfo(true), normal.id, manager);
            yield return WaitFor(manager, () => a.IsCompleted && b.IsCompleted && c.IsCompleted && d.IsCompleted,
                "faulted and successful task results");
            AssertHandlerFailed(a);
            AssertHandlerFailed(b);
            AssertHandlerFailed(c);
            Assert.AreEqual(73, d.Result);
            CollectionAssert.AreEquivalent(new[] { empty.id, boxed.id }, rejections);
            CollectionAssert.AreEqual(new[] { typed.id }, immediate);
            CollectionAssert.AreEqual(new[] { normal.id }, responses);
        }

        [UnityTest]
        public IEnumerator RpcSessionClientAndLoopbackRejectionsReachTheOriginalServer()
        {
            manager.StartHost();
            yield return WaitForHost("reply to server");
            var server = manager.GetModule<RpcRequestResponseModule>(true);
            var clientCall = server.GetNextId<int>(manager.localPlayer, 1, out var toClient);
            var localCall = server.GetNextId(PlayerID.Server, 1, out var toSelf);
            var failed = Task.FromException<int>(new InvalidOperationException("rejected handler"));
            for (var i = 0; i < 2; i++)
                LogAssert.Expect(LogType.Error, new Regex("Error while processing RPC response: .*rejected handler"));
            RpcRequestResponseModule.CompleteRequestWithResponse(failed, ReplyInfo(false, true), toClient.id, manager);
            var loopback = new RPCInfo { manager = manager, sender = PlayerID.Server, asServer = true };
            RpcRequestResponseModule.CompleteRequestWithEmptyResponse(failed, loopback, toSelf.id, manager);
            yield return WaitFor(manager, () => clientCall.IsCompleted, "client rejected server request");
            AssertHandlerFailed(localCall);
            AssertHandlerFailed(clientCall);
        }

        [UnityTest]
        public IEnumerator RpcSessionCoroutineAndCancellationSendRejectionsWithoutAnEmptySuccess()
        {
            manager.StartHost();
            yield return WaitForHost("coroutine failure");
            var caller = manager.GetModule<RpcRequestResponseModule>(false);
            var a = caller.GetNextId(PlayerID.Server, 1, out var bad);
            var b = caller.GetNextId(PlayerID.Server, 1, out var canceled);
            var c = caller.GetNextId(PlayerID.Server, 1, out var ok);
            bool disposed = false;
            IEnumerator Fail()
            {
                try
                {
                    yield return null;
                    LogAssert.Expect(LogType.Error, new Regex("Error while processing RPC (response|coroutine): .*coroutine failed"));
                    throw new InvalidOperationException("coroutine failed");
                }
                finally { disposed = true; }
            }
            RpcRequestResponseModule.CompleteRequestWithCoroutine(Fail(), ReplyInfo(true), bad.id, manager);
            LogAssert.Expect(LogType.Error, new Regex("Error while processing RPC response: .*CanceledException"));
            var source = new TaskCompletionSource<bool>();
            source.SetCanceled();
            RpcRequestResponseModule.CompleteRequestWithEmptyResponse(source.Task, ReplyInfo(true), canceled.id, manager);
            RpcRequestResponseModule.CompleteRequestWithEmptyResponse(Task.CompletedTask, ReplyInfo(true), ok.id, manager);
            yield return WaitFor(manager, () => a.IsCompleted && b.IsCompleted && c.IsCompleted, "coroutine and cancellation");
            Assert.IsTrue(disposed);
            AssertHandlerFailed(a);
            AssertHandlerFailed(b);
            Assert.AreEqual(TaskStatus.RanToCompletion, c.Status);
        }

        [UnityTest]
        public IEnumerator RpcSessionFailureCodeUsesTheExistingRejectionWireFormat()
        {
            manager.StartHost();
            yield return WaitForHost("rejection format");
            var caller = manager.GetModule<RpcRequestResponseModule>(false);
            var regular = caller.GetNextId(PlayerID.Server, 1, out var first);
            var immediate = caller.GetNextId<int>(PlayerID.Server, 1, out var second);
            var transport = _host.GetComponent<LocalTransport>();
            void Deliver<T>(T packet)
            {
                using var body = BitPackerPool.Get();
                Packer<uint>.Write(body, Utils.Hasher.GetStableHashU32<T>());
                Packer<T>.Write(body, packet);
                transport.RaiseDataReceived(manager.clientToServerConn.Value, body.ToByteData(), false);
            }
            var rejection = new RpcRejection
            {
                channel = Channel.ReliableOrdered, id = first.id, error = (RpcError)5
            };
            Deliver(rejection);
            rejection.id = second.id;
            Deliver(new ImmediateRpcRejection { rejection = rejection });
            yield return WaitFor(manager, () => regular.IsCompleted && immediate.IsCompleted, "normal and immediate rejection");
            AssertHandlerFailed(regular);
            AssertHandlerFailed(immediate);
        }

        // Calling the wrapper on a host takes the local shortcut. Send the same client
        // packet instead so the generated receiver and the real reply channel both run.
        private static void SendWovenRequest(uint method, uint request, bool? fail = null)
        {
            using var body = RPCModule.AllocStream(false);
            Packer<uint>.Write(body, request);
            if (fail.HasValue)
                Packer<bool>.Write(body, fail.Value);
            var packet = RPCModule.BuildStaticRawRPC<NetworkManagerHostSmokeTests>(method, body);
            RPCModule.SendStaticRPC(packet, new RPCSignature
            {
                type = RPCType.ServerRPC, channel = Channel.ReliableOrdered, isStatic = true
            });
        }

        [ServerRpc(requireOwnership: false, asyncTimeoutInSec: 1f)]
        private static async Task<int> RpcSessionWovenHandler(bool fail)
        {
            await Task.Yield();
            if (fail)
            {
                LogAssert.Expect(LogType.Error, new Regex("Error while processing RPC response: .*woven handler failed"));
                throw new InvalidOperationException("woven handler failed");
            }
            return 98;
        }

        [UnityTest]
        public IEnumerator RpcSessionWovenServerRpcReportsItsHandlerFailure()
        {
            manager.StartHost();
            yield return WaitForHost("woven server RPC");
            var bad = RpcRequestResponseModule.GetNextIdStatic<int>(null, RPCType.ServerRPC, 1, out var a);
            var ok = RpcRequestResponseModule.GetNextIdStatic<int>(null, RPCType.ServerRPC, 1, out var b);
            SendWovenRequest(0, a.id, true);
            SendWovenRequest(0, b.id, false);
            yield return WaitFor(manager, () => bad.IsCompleted && ok.IsCompleted, "woven Task responses");
            Assert.AreEqual(98, ok.Result);
            AssertHandlerFailed(bad);
        }

        [ServerRpc(requireOwnership: false, asyncTimeoutInSec: 1f)]
        private static Task RpcSessionThrowBeforeReturning()
        {
            LogAssert.Expect(LogType.Exception, new Regex("(?s)RpcDispatchException|synchronous handler failed"));
            throw new InvalidOperationException("synchronous handler failed");
        }

        [UnityTest]
        public IEnumerator RpcSessionWovenHandlerThrowingBeforeReturningATaskIsRejected()
        {
            manager.StartHost();
            yield return WaitForHost("synchronous handler rejection");
            var pending = RpcRequestResponseModule.GetNextIdStatic(null, RPCType.ServerRPC, 1, out var request);
            SendWovenRequest(1, request.id);
            yield return WaitFor(manager, () => pending.IsCompleted, "synchronous rejection");
            AssertHandlerFailed(pending);
        }

        [UnityTest]
        public IEnumerator RpcSessionTypedLoopbackKeepsTheOuterResultAcrossAReentrantReply()
        {
            manager.StartHost();
            yield return WaitForHost("typed loopback");
            var server = manager.GetModule<RpcRequestResponseModule>(true);
            var self = new RPCInfo { manager = manager, sender = PlayerID.Server, asServer = true };
            var first = server.GetNextId<bool>(PlayerID.Server, 1, out var a);
            var second = server.GetNextId<int>(PlayerID.Server, 1, out var b);
            var next = first.ContinueWith(_ =>
                RpcRequestResponseModule.CompleteRequestWithResponse(Task.FromResult(73), self, b.id, manager),
                TaskContinuationOptions.ExecuteSynchronously);
            RpcRequestResponseModule.CompleteRequestWithResponse(Task.FromResult(true), self, a.id, manager);
            Assert.AreEqual(TaskStatus.RanToCompletion, next.Status);
            Assert.AreEqual(TaskStatus.RanToCompletion, second.Status);
            Assert.IsTrue(first.Result);
            Assert.AreEqual(73, second.Result);
        }

        private static T ThrowForPoolTest<T>(T argument) => throw new InvalidOperationException("pooled handler failed");

        [Test]
        public void RpcSessionGenericFailureReleasesBothArrays()
        {
            var header = GenericRPCHeader.CreateGenericHeader(null, default, 1, 1);
            header.types[0] = typeof(int);
            header.values[0] = 19;
            LogAssert.Expect(LogType.Exception, new Regex("pooled handler failed"));
            Assert.Throws<BypassLoggingException>(() => RPCModule.CallStaticGeneric(
                typeof(NetworkManagerHostSmokeTests).TypeHandle, nameof(ThrowForPoolTest), header));
            AssertReturned(header.types);
            AssertReturned(header.values);

            static void AssertReturned<T>(T[] previous)
            {
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Static |
                                                            System.Reflection.BindingFlags.NonPublic;
                var pool = (List<T[]>)typeof(PreciseArrayPool<T>).GetField("_queue", flags).GetValue(null);
                Assert.AreEqual(1, pool.FindAll(array => ReferenceEquals(array, previous)).Count);
            }
        }
    }
}
