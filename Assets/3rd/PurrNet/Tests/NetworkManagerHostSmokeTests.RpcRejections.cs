using System.Collections;
using System.Threading.Tasks;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed partial class NetworkManagerHostSmokeTests
    {
        private static void AssertRejectedWith(Task call, RpcError expected)
        {
            Assert.IsTrue(call.IsFaulted, $"Expected rejection, got {call.Status}");
            var failure = call.Exception.GetBaseException();
            Assert.IsInstanceOf<RpcRejectedException>(failure, failure.ToString());
            Assert.AreEqual(expected, ((RpcRejectedException)failure).error);
        }

        [UnityTest]
        public IEnumerator RpcRejectionRegularValidationEndsPlayerRequest() => CheckPlayerDenial(false);

        [UnityTest]
        public IEnumerator RpcRejectionImmediateValidationEndsPlayerRequest() => CheckPlayerDenial(true);

        private IEnumerator CheckPlayerDenial(bool immediate)
        {
            manager.StartHost();
            yield return WaitForHost("target validation");
            var target = new PlayerID(77, false);
            var client = manager.GetModule<RpcRequestResponseModule>(false);
            var call = client.GetNextId<int>(target, 60, out var request);
            var receiver = manager.GetModule<PlayersManager>(false);
            int regular = 0, urgent = 0;
            RpcRejection denial = default;
            receiver.Subscribe<RpcRejection>((_, packet, _) => { regular++; denial = packet; });
            receiver.Subscribe<ImmediateRpcRejection>((_, packet, _) => { urgent++; denial = packet.rejection; });

            var go = new GameObject("Rejected target");
            go.SetActive(false);
            var identity = go.AddComponent<NetworkIdentity>();
            try
            {
                identity.skipSceneAutoSpawning = true;
                identity.SetIdentity(manager, null, default, true, false);
                var signature = new RPCSignature
                {
                    type = RPCType.TargetRPC, immediate = immediate,
                    channel = immediate ? Channel.Unreliable : Channel.ReliableOrdered
                };
                var info = new RPCInfo
                {
                    manager = manager, sender = manager.localPlayer, asServer = true,
                    compileTimeSignature = signature, receivedImmediate = immediate
                };
                var packet = new RPCPacket { targetPlayerId = target };
                Assert.IsFalse(identity.IsObserver(target));
                Assert.IsFalse(identity.ValidateIncomingRPC(info, signature, packet, true, request.id, true));
                // The host fixture waits at most 10 seconds, well before the 60 second RPC timeout.
                yield return WaitFor(manager, () => call.IsCompleted && regular + urgent > 0, "direct denial");
                Assert.AreEqual(immediate ? 0 : 1, regular);
                Assert.AreEqual(immediate ? 1 : 0, urgent);
                Assert.AreEqual(request.id, (uint)denial.id);
                Assert.AreEqual(signature.channel, denial.channel);
                Assert.IsNull(denial.sender);
                Assert.IsNull(denial.forward);
                AssertRejectedWith(call, RpcError.NotObserver);
            }
            finally
            {
                identity.ResetIdentity();
                Object.DestroyImmediate(go);
            }
        }

        [UnityTest]
        public IEnumerator RpcRejectionRelaysAndSuccessesRequireTheRightPlayerAndDestination()
        {
            manager.StartHost();
            yield return WaitForHost("relay validation");
            var target = new PlayerID(77, false);
            var wrong = new PlayerID(78, false);
            var caller = manager.localPlayer;
            var requests = manager.GetModule<RpcRequestResponseModule>(false);
            var result = requests.GetNextId(target, 60, out var a);
            var failure = requests.GetNextId(target, 60, out var b);
            var server = manager.GetModule<PlayersManager>(true);
            var receiver = manager.GetModule<PlayersManager>(false);
            int received = 0;
            receiver.Subscribe<RpcResponse>((_, _, _) => received++);
            receiver.Subscribe<ImmediateRpcResponse>((_, _, _) => received++);
            receiver.Subscribe<RpcRejection>((_, _, _) => received++);
            receiver.Subscribe<ImmediateRpcRejection>((_, _, _) => received++);

            var response = new RpcResponse { id = a.id, data = ByteData.empty };
            server.Send(caller, response);
            response.sender = wrong;
            response.forward = caller;
            server.Send(caller, new ImmediateRpcResponse { response = response });
            response.sender = target;
            response.forward = wrong;
            server.Send(caller, response);

            var rejection = new RpcRejection { id = b.id, error = RpcError.HandlerFailed };
            server.Send(caller, rejection);
            rejection.error = RpcError.NotObserver;
            rejection.sender = wrong;
            rejection.forward = caller;
            server.Send(caller, new ImmediateRpcRejection { rejection = rejection });
            rejection.sender = target;
            rejection.forward = wrong;
            server.Send(caller, rejection);
            yield return WaitFor(manager, () => received == 6, "wrong sources delivered");
            Assert.IsFalse(result.IsCompleted);
            Assert.IsFalse(failure.IsCompleted);

            response.forward = caller;
            rejection.forward = caller;
            rejection.error = RpcError.HandlerFailed;
            server.Send(caller, response);
            server.Send(caller, new ImmediateRpcRejection { rejection = rejection });
            yield return WaitFor(manager, () => received == 8, "correct relays");
            Assert.AreEqual(TaskStatus.RanToCompletion, result.Status);
            AssertRejectedWith(failure, RpcError.HandlerFailed);

            // Late packets for consumed IDs must not replace the first terminal result.
            rejection.id = a.id;
            response.id = b.id;
            server.Send(caller, rejection);
            server.Send(caller, response);
            yield return WaitFor(manager, () => received == 10, "late relays");
            Assert.AreEqual(TaskStatus.RanToCompletion, result.Status);
            AssertRejectedWith(failure, RpcError.HandlerFailed);
        }

        [UnityTest]
        public IEnumerator RpcRejectionClientCannotFinishServerLoopbackRequests()
        {
            manager.StartHost();
            yield return WaitForHost("server loopback");
            var requests = manager.GetModule<RpcRequestResponseModule>(true);
            var rejected = requests.GetNextId(PlayerID.Server, 60, out var a);
            var success = requests.GetNextId(PlayerID.Server, 60, out var b);
            var server = manager.GetModule<PlayersManager>(true);
            var client = manager.GetModule<PlayersManager>(false);
            int received = 0;
            server.Subscribe<RpcRejection>((_, _, _) => received++);
            server.Subscribe<ImmediateRpcResponse>((_, _, _) => received++);
            client.SendToServer(new RpcRejection { id = a.id, sender = PlayerID.Server, error = RpcError.NotObserver });
            client.SendToServer(new ImmediateRpcResponse
            {
                response = new RpcResponse { id = b.id, sender = PlayerID.Server, data = ByteData.empty }
            });
            yield return WaitFor(manager, () => received == 2, "client packets delivered");
            Assert.IsFalse(rejected.IsCompleted);
            Assert.IsFalse(success.IsCompleted);

            requests.SendRejection(PlayerID.Server, a.id, RpcError.RequireOwnership, Channel.ReliableOrdered);
            var info = new RPCInfo { manager = manager, sender = PlayerID.Server, asServer = true };
            RpcRequestResponseModule.CompleteRequestWithEmptyResponse(Task.CompletedTask, info, b.id, manager);
            AssertRejectedWith(rejected, RpcError.RequireOwnership);
            Assert.AreEqual(TaskStatus.RanToCompletion, success.Status);
        }

        [UnityTest]
        public IEnumerator RpcRejectionOldDirectDenialCannotFinishANewPlayerRequest()
        {
            manager.StartHost();
            yield return WaitForHost("initial target request");
            var target = new PlayerID(77, false);
            var old = manager.GetModule<RpcRequestResponseModule>(false).GetNextId(target, 60, out var previous);
            _host.GetComponent<LocalTransport>().Disconnect();
            AssertDisconnected(old, target);
            manager.StartClient();
            yield return WaitForHost("new target request");
            var current = manager.GetModule<RpcRequestResponseModule>(false).GetNextId(target, 60, out var next);
            Assert.AreNotEqual(previous.id, next.id);
            int received = 0;
            var receiver = manager.GetModule<PlayersManager>(false);
            receiver.Subscribe<RpcRejection>((_, _, _) => received++);
            receiver.Subscribe<ImmediateRpcRejection>((_, _, _) => received++);
            var server = manager.GetModule<RpcRequestResponseModule>(true);
            server.SendRejection(manager.localPlayer, previous.id, RpcError.NotObserver, Channel.ReliableOrdered);
            server.SendRejection(manager.localPlayer, previous.id, RpcError.NotObserver, Channel.Unreliable, true);
            yield return WaitFor(manager, () => received == 2, "stale direct denials");
            Assert.IsFalse(current.IsCompleted);
            server.SendRejection(manager.localPlayer, next.id, RpcError.ServerRequired, Channel.ReliableOrdered);
            yield return WaitFor(manager, () => received == 3, "fresh direct denial");
            AssertRejectedWith(current, RpcError.ServerRequired);
            AssertDisconnected(old, target);
        }
    }
}
