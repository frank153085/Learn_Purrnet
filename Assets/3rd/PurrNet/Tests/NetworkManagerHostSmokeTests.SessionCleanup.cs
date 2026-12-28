using System;
using System.Collections;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed partial class NetworkManagerHostSmokeTests
    {
        [Test]
        public void RpcTimeoutAndLocalFailuresRetireOnlyTheirOwnRequests()
        {
            var requests = new RpcRequestResponseModule(manager, null, false);
            var expired = requests.GetNextId<int>(PlayerID.Server, -1, out var timeout);
            var unsent = requests.GetNextId(PlayerID.Server, 60, out var local);
            var denied = requests.GetNextId(PlayerID.Server, 60, out var rejection);
            requests.FixedUpdate();
            Assert.IsFalse(timeout.IsPending());
            Assert.IsInstanceOf<TimeoutException>(expired.Exception.GetBaseException());
            Assert.AreEqual(2, requests.pendingRequestCount);

            local.FinishSend(RpcError.Unknown, "SendItem");
            local.FailSend(new Exception("duplicate failure"));
            Assert.IsInstanceOf<InvalidOperationException>(unsent.Exception.GetBaseException());
            StringAssert.Contains("SendItem", unsent.Exception.GetBaseException().Message);
            Assert.IsTrue(rejection.IsPending());
            rejection.FinishSend(RpcError.RequireOwnership, "SetOwner");
            var error = (RpcRejectedException)denied.Exception.GetBaseException();
            Assert.AreEqual(RpcError.RequireOwnership, error.error);
            Assert.AreEqual(0, requests.pendingRequestCount);
        }

        [UnityTest]
        public IEnumerator ClientDeltaDropsTheOldServerBaselineOnlyAfterTransferLogin()
        {
            manager.StartHost();
            yield return WaitForHost("initial delta session");
            const uint key = 0x7243;
            var client = manager.GetModule<DeltaModule>(false);
            bool Write()
            {
                using var bits = BitPackerPool.Get();
                return client.Write<int>(bits, PlayerID.Server, key, 42);
            }

            Assert.IsTrue(Write());
            client.PrepareFanoutKey<int>(key, 42).ValidateAck(client.GetPlayerSlot(PlayerID.Server), 1);
            Assert.IsFalse(Write());
            manager.TransferToNewServer();
            yield return WaitFor(manager, () => manager.clientState == ConnectionState.Connecting, "pending transfer");
            Assert.IsFalse(Write(), "An unsuccessful login must still be able to reuse the old session.");
            manager.StartServer();
            yield return WaitForHost("new delta session");
            yield return WaitFor(manager, () => !manager.isTranferingToNewServer, "transfer completed");
            Assert.AreSame(client, manager.GetModule<DeltaModule>(false));
            Assert.IsTrue(Write(), "The new server has never acknowledged this value.");
        }
    }
}
