using System;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;

namespace PurrNet.Tests
{
    public sealed class StaticRpcRoutingTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void ServerCallsUseTheClientRoleUnlessTheHostAlreadyRanThem(bool runLocally)
        {
            var signature = new RPCSignature { type = RPCType.ServerRPC, runLocally = runLocally };
            Assert.AreEqual(StaticRpcRoute.Skip, StaticRpcRouting.Select(signature, true, false));
            Assert.AreEqual(StaticRpcRoute.ToServer, StaticRpcRouting.Select(signature, false, true));
            Assert.AreEqual(runLocally ? StaticRpcRoute.Skip : StaticRpcRoute.HostClientToServer,
                StaticRpcRouting.Select(signature, true, true));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ExplicitObserversTakePrecedenceAndClientsAlwaysRelay(bool isClient)
        {
            var local = new PlayerID(81, false);
            var signature = new RPCSignature { type = RPCType.ObserversRPC, targetPlayer = local,
                targetPlayerList = new[] { local }, excludeSender = true };
            Assert.AreEqual(StaticRpcRoute.ToServer, StaticRpcRouting.Select(signature, false, true));
            Assert.AreEqual(StaticRpcRoute.SingleTarget, StaticRpcRouting.Select(signature, true, isClient));
            signature.targetPlayer = null;
            Assert.AreEqual(StaticRpcRoute.ObserverGroup, StaticRpcRouting.Select(signature, true, isClient));
            signature.targetPlayerList = Array.Empty<PlayerID>();
            Assert.AreEqual(StaticRpcRoute.ObserverGroup, StaticRpcRouting.Select(signature, true, isClient));
            signature.targetPlayerList = null;
            Assert.AreEqual(StaticRpcRoute.AllObservers, StaticRpcRouting.Select(signature, true, isClient));
        }

        [TestCase(false, false, false)]
        [TestCase(false, true, true)]
        [TestCase(true, false, true)]
        [TestCase(true, true, true)]
        public void AllObserversSkipOnlyTheSenderWhenRequested(bool local, bool exclude, bool skipped)
        {
            var sender = new PlayerID(81, false);
            var signature = new RPCSignature { type = RPCType.ObserversRPC, runLocally = local, excludeSender = exclude };
            var filter = StaticRpcRouting.AllObserversFilter(signature, sender);
            Assert.AreEqual(skipped, filter.ShouldSkip(sender));
            Assert.IsFalse(filter.ShouldSkip(new PlayerID(82, false)));
        }

        [Test]
        public void StaticAndInstanceAdmissionShareRulesButOnlyInstancesRequireAnObserver()
        {
            var rules = UnityEngine.ScriptableObject.CreateInstance<NetworkRules>();
            var root = new UnityEngine.GameObject("RPC admission");
            root.SetActive(false);
            try
            {
                var identity = root.AddComponent<NetworkIdentity>();
                var other = new PlayerID(32, false);
                var signature = new RPCSignature { requireServer = true, requireOwnership = true };
                Assert.IsTrue(RpcAdmission.RequiresServer(signature, null));
                Assert.IsTrue(RpcAdmission.RequiresOwner(signature, null));
                Assert.AreEqual(RpcError.None, RpcAdmission.CheckTarget(other, rules));
                Assert.AreEqual(RpcError.NotObserver, RpcAdmission.CheckTarget(other, rules, identity));
                identity.TryAddObserver(other);
                Assert.AreEqual(RpcError.None, RpcAdmission.CheckTarget(other, rules, identity));
                Assert.AreEqual(rules.CanTargetServerWithTargetRpc() ? RpcError.None : RpcError.TargetServerNotAllowed,
                    RpcAdmission.CheckTarget(PlayerID.Server, rules, identity));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(rules);
            }
        }

        [Test]
        public void OnlyAnExplicitServerTargetUsesTheHostClient()
        {
            var signature = new RPCSignature { type = RPCType.TargetRPC, targetPlayer = PlayerID.Server };
            Assert.AreEqual(StaticRpcRoute.ForwardTargets, StaticRpcRouting.Select(signature, false, true));
            Assert.AreEqual(StaticRpcRoute.SingleTarget, StaticRpcRouting.Select(signature, true, false));
            Assert.AreEqual(StaticRpcRoute.HostServerTarget, StaticRpcRouting.Select(signature, true, true));
            signature.targetPlayer = new PlayerID(81, false);
            signature.targetPlayerList = new[] { PlayerID.Server };
            Assert.AreEqual(StaticRpcRoute.SingleTarget, StaticRpcRouting.Select(signature, true, true));
            signature.targetPlayer = null;
            Assert.AreEqual(StaticRpcRoute.Targets, StaticRpcRouting.Select(signature, true, true));
            signature.type = (RPCType)99;
            Assert.Throws<ArgumentOutOfRangeException>(() => StaticRpcRouting.Select(signature, true, true));
        }
    }

    public sealed class NetworkIdentityRpcRoutingTests
    {
        [Test]
        public void RequestsUseTheSendingSideOnHostsAndDedicatedPeers()
        {
            foreach (var type in new[] { RPCType.ServerRPC, RPCType.TargetRPC, RPCType.ObserversRPC })
            {
                Assert.IsFalse(NetworkIdentityRpcRouting.RequestAsServer(type, true, false));
                Assert.IsTrue(NetworkIdentityRpcRouting.RequestAsServer(type, false, true));
                Assert.AreEqual(type != RPCType.ServerRPC, NetworkIdentityRpcRouting.RequestAsServer(type, true, true));
            }

            Assert.Throws<ArgumentOutOfRangeException>(() =>
                NetworkIdentityRpcRouting.RequestAsServer((RPCType)99, false, false));
        }

        [Test]
        public void OnlyReliableRemoteCallsLogSendFailures()
        {
            foreach (Channel channel in Enum.GetValues(typeof(Channel)))
            {
                var signature = new RPCSignature { channel = channel };
                bool reliable = channel == Channel.ReliableOrdered || channel == Channel.ReliableUnordered;
                Assert.AreEqual(reliable, NetworkIdentityRpcRouting.ShouldLogSendFailure(in signature));

                signature.runLocally = true;
                Assert.IsFalse(NetworkIdentityRpcRouting.ShouldLogSendFailure(in signature));
            }
        }

        [Test]
        public void ForwardingExclusionsMatchBatchFilteringForSenderAndOwner()
        {
            var sender = new PlayerID(1, false);
            var other = new PlayerID(2, false);
            var observers = new[] { sender, other, PlayerID.Server };
            var owners = new PlayerID?[] { null, sender, other, PlayerID.Server };

            for (int flags = 0; flags < 8; ++flags)
            {
                var signature = new RPCSignature
                {
                    runLocally = (flags & 1) != 0,
                    excludeSender = (flags & 2) != 0,
                    excludeOwner = (flags & 4) != 0
                };
                foreach (var owner in owners)
                {
                    var filter = new ObserverFilter(in signature, sender, owner);
                    var ownerOnly = new ObserverFilter(in signature, sender, owner, true);
                    foreach (var observer in observers)
                    {
                        bool excluded = (observer == sender && (flags & 3) != 0)
                                     || (observer == owner && flags >= 4);
                        Assert.AreEqual(excluded, filter.ShouldSkip(observer));
                        if (owner.HasValue)
                            Assert.AreEqual(excluded || observer != owner, ownerOnly.ShouldSkip(observer));
                    }
                }
            }
        }

        [Test]
        public void OwnerOnlyTargetingFiltersThePooledCopyAndPreservesDuplicates()
        {
            var owner = new PlayerID(1, false);
            var other = new PlayerID(2, false);
            var original = new List<PlayerID> { other, owner, other, owner };
            var signature = new RPCSignature { targetPlayerList = original };

            using var targets = signature.GetTargets();
            NetworkIdentityRpcRouting.RetainOwner(targets, owner);
            CollectionAssert.AreEqual(new[] { owner, owner }, targets.list);
            CollectionAssert.AreEqual(new[] { other, owner, other, owner }, original);

            NetworkIdentityRpcRouting.RetainOwner(targets, other);
            Assert.AreEqual(0, targets.Count);
        }
    }
}
