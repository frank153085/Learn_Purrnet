using System;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;

namespace PurrNet.Tests
{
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
                    var filter = new ObserverFilter(sender, signature.runLocally || signature.excludeSender,
                        owner.GetValueOrDefault(), signature.excludeOwner && owner.HasValue);
                    foreach (var observer in observers)
                    {
                        bool excluded = NetworkIdentityRpcRouting.ExcludesObserver(in signature,
                            in observer, in owner, observer == sender);
                        Assert.AreEqual(filter.ShouldSkip(observer), excluded);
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
