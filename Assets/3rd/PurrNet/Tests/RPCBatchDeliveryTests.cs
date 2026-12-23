using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class RPCBatchDeliveryTests
    {
        private sealed class Backend : IRPCBatchBackend
        {
            private PlayerBroadcastDelegate<RPCBatchPacket> _receive;
            public bool loopback;
            public readonly Dictionary<PlayerID, int> counts = new();
            public MTUExceededBehaviour mtuExceededBehaviour => default;
            public int GetMTU(PlayerID player, Channel channel, bool asServer) => 1024;
            public void Subscribe(PlayerBroadcastDelegate<RPCBatchPacket> callback) => _receive += callback;
            public void Unsubscribe(PlayerBroadcastDelegate<RPCBatchPacket> callback) => _receive -= callback;

            public void Send(PlayerID player, RPCBatchPacket packet, Channel channel,
                MTUExceededBehaviour? mtuOverride = null)
            {
                counts.TryGetValue(player, out int count);
                counts[player] = count + (int)packet.count.value;
                if (loopback)
                    _receive(player, packet, false);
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

        [Test]
        public void BufferedTargetsKeepFirstHeaderAndOrderButReplaceOnlyTheirOwnPayload()
        {
            var received = new List<(PlayerID player, uint rpc, PlayerID sender, ulong payload)>();
            using var batch = new RPCBatch(new Backend { loopback = true }, (player, header, data, _) =>
            {
                using var scope = data.AutoScope();
                received.Add((player, header.rpcId.value, header.senderId,
                    data.packer.ReadBits((byte)data.bitLength.value)));
            });

            var module = new RPCModule(null, null, null, null, null);
            typeof(RPCModule).GetField("_unionBatch", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(module, batch);
            var replay = (Action<PlayerID, NetworkIdentity>)Delegate.CreateDelegate(
                typeof(Action<PlayerID, NetworkIdentity>), module, "SendAnyInstanceRPCs");
            var remove = (Action<NetworkIdentity>)Delegate.CreateDelegate(
                typeof(Action<NetworkIdentity>), module, "OnIdentityRemoved");
            var go = new GameObject("Buffered RPC receiver");
            go.SetActive(false);
            var identity = go.AddComponent<NetworkIdentity>();
            var id = new NetworkID(37);
            identity.SetID(id);
            identity.SetIsSpawned(true, true);
            using var stream = BitPackerPool.Get();
            var targets = new List<PlayerID> { A, B, A };
            var signature = new RPCSignature { type = RPCType.TargetRPC, bufferLast = true, targetPlayerList = targets };

            void Append(byte rpc, PlayerID sender, byte value, byte bits)
            {
                stream.ResetPosition();
                stream.WriteBits(value, bits);
                module.AppendToBufferedRPCs(new RPCPacket
                {
                    header = new NetworkIdentityRPCHeader { networkId = id, rpcId = rpc, senderId = sender },
                    data = new BitData(stream)
                }, signature);
            }

            try
            {
                Append(7, C, 31, 5);
                targets.Clear();
                Append(8, C, 2, 2);
                signature.targetPlayer = A;
                Append(9, D, 5, 3);
                Append(7, D, 1, 1);
                signature.bufferLast = false;
                Append(7, D, 0, 1);
                replay(A, identity);
                batch.Flush();
                replay(B, identity);
                batch.Flush();
                replay(C, identity);
                batch.Flush();
                CollectionAssert.AreEqual(new[] { (A, 7u, C, 1ul), (A, 9u, D, 5ul), (B, 7u, C, 31ul) }, received);

                remove(identity);
                replay(A, identity);
                batch.Flush();
                Assert.AreEqual(3, received.Count);
            }
            finally
            {
                remove(identity);
                identity.SetIsSpawned(false, true);
                Object.Destroy(go);
            }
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
