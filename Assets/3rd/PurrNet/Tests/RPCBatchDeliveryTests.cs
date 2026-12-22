using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;

namespace PurrNet.Tests
{
    public sealed class RPCBatchDeliveryTests
    {
        private sealed class Backend : IRPCBatchBackend
        {
            public readonly Dictionary<PlayerID, int> counts = new();
            public MTUExceededBehaviour mtuExceededBehaviour => default;
            public int GetMTU(PlayerID player, Channel channel, bool asServer) => 1024;
            public void Subscribe(PlayerBroadcastDelegate<RPCBatchPacket> callback) { }
            public void Unsubscribe(PlayerBroadcastDelegate<RPCBatchPacket> callback) { }

            public void Send(PlayerID player, RPCBatchPacket packet, Channel channel,
                MTUExceededBehaviour? mtuOverride = null)
            {
                counts.TryGetValue(player, out int count);
                counts[player] = count + (int)packet.count.value;
            }
        }

        private static readonly PlayerID A = new(1, false);
        private static readonly PlayerID B = new(2, false);
        private static readonly PlayerID C = new(3, false);
        private static readonly PlayerID D = new(4, false);

        private static UnionRPCHeader Header => new()
        {
            staticRpc = new MinimalStaticHeader { typeHash = 13 },
            rpcId = 7,
            senderId = A
        };

        [OneTimeSetUp]
        public void RegisterPackers() => NetworkManager.CallAllRegisters();

        [Test]
        public void InPlaceChangesAndChannelFlushInvalidateThePreviousGroup()
        {
            var backend = new Backend();
            using var batch = new RPCBatch(backend, null);
            using var packer = BitPackerPool.Get();
            packer.WriteBits(9, 4);
            var data = new BitData(packer);
            var players = new List<PlayerID> { A, B, C };
            batch.Queue(players, Header, data, Channel.ReliableOrdered);
            batch.Queue(players, Header, data, Channel.ReliableOrdered);
            players[1] = D;
            batch.Queue(players, Header, data, Channel.ReliableOrdered);
            batch.FlushChannel(Channel.ReliableOrdered);
            Assert.AreEqual(3, backend.counts[A]);
            Assert.AreEqual(2, backend.counts[B]);
            Assert.AreEqual(3, backend.counts[C]);
            Assert.AreEqual(1, backend.counts[D]);

            players[0] = B;
            batch.Queue(players, Header, data, Channel.ReliableOrdered);
            batch.Flush();
            Assert.AreEqual(3, backend.counts[A]);
            Assert.AreEqual(3, backend.counts[B]);
            Assert.AreEqual(4, backend.counts[C]);
            Assert.AreEqual(2, backend.counts[D]);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NestedLocalFlushWaitsForTheCurrentCallback(bool immediate)
        {
            using var batch = new RPCBatch(new Backend(), null, immediate);
            using var packer = BitPackerPool.Get();
            packer.WriteBits(1, 1);
            var data = new BitData(packer);
            var calls = new List<string>();
            batch.isLocalClient = player => player == A;
            batch.deliverLocally = (count, payload, isImmediate) =>
            {
                calls.Add(isImmediate ? "immediate" : "ordinary");
                if (calls.Count != 1)
                    return;

                batch.Queue(A, Header, data, Channel.ReliableOrdered);
                batch.Flush();
                calls.Add("returned");
            };

            batch.Queue(A, Header, data, Channel.ReliableOrdered);
            batch.Flush();
            string kind = immediate ? "immediate" : "ordinary";
            CollectionAssert.AreEqual(new[] { kind, "returned", kind }, calls);
            Assert.IsFalse(batch.hasPending);
        }
    }
}
