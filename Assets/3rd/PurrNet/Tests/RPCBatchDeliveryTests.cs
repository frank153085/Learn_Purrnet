using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Pooling;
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
            public Action afterSend;
            public readonly Dictionary<PlayerID, int> counts = new();
            public readonly List<bool> sends = new();
            public MTUExceededBehaviour mtuExceededBehaviour => default;
            public int GetMTU(PlayerID player, Channel channel, bool asServer) => 1024;
            public void Subscribe(PlayerBroadcastDelegate<RPCBatchPacket> callback) => _receive += callback;
            public void Unsubscribe(PlayerBroadcastDelegate<RPCBatchPacket> callback) => _receive -= callback;

            public void Send(PlayerID player, RPCBatchPacket packet, Channel channel,
                MTUExceededBehaviour? mtuOverride = null)
            {
                sends.Add(false);
                counts.TryGetValue(player, out int count);
                counts[player] = count + (int)packet.count.value;
                afterSend?.Invoke();
                if (loopback)
                    _receive(player, packet, false);
            }

            public void Send(PlayerID player, ImmediateRPCBatchPacket packet, Channel channel,
                MTUExceededBehaviour? mtuOverride = null) => sends.Add(true);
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
        public void DeltaMasksPreserveEveryHeaderKindAcrossAlignedAndShortReads()
        {
            var identity = new MinimalIdentityHeader { networkId = new NetworkID(91, A), sceneId = new SceneID(5) };
            var headers = new[]
            {
                default(UnionRPCHeader), Header,
                new UnionRPCHeader { identityRpc = identity, senderId = A, targetId = B, rpcId = 90 },
                new UnionRPCHeader { identityRpc = identity, moduleRpc = new MinimalModuleHeader { childId = 4 },
                    senderId = new PlayerID(1, true), rpcId = 3 },
                new UnionRPCHeader { staticRpc = Header.staticRpc, identityRpc = identity, targetId = C, rpcId = 5 },
                new UnionRPCHeader { staticRpc = Header.staticRpc, senderId = new PlayerID(1, true), rpcId = 7 },
                new UnionRPCHeader { identityRpc = identity, senderId = A, targetId = new PlayerID(2, true), rpcId = 90 }
            };
            foreach (var previous in headers)
            foreach (var next in headers)
            for (byte prefix = 0; prefix < 8; ++prefix)
            {
                using var bits = BitPackerPool.Get();
                if (prefix > 0) bits.WriteBits(0, prefix);
                Assert.AreEqual(!previous.Equals(next), UnionRPCHeaderPacking.WriteDelta(bits, previous, next));
                int end = bits.positionInBits;
                bits.ResetPositionAndMode(true);
                if (prefix > 0) bits.ReadBits(prefix);
                var decoded = Header;
                UnionRPCHeaderPacking.ReadDelta(bits, previous, ref decoded);
                Assert.AreEqual(next, decoded);
                Assert.AreEqual(end, bits.positionInBits);
            }
        }

        private static RPCModule WithBatches(RPCBatch regular, RPCBatch immediate = null)
        {
            var module = new RPCModule(null, null, null, null, null);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var dispatch = new RPCDispatch();
            dispatch.Bind(regular, immediate);
            typeof(RPCModule).GetField("_dispatch", flags).SetValue(module, dispatch);
            return module;
        }

        [Test]
        public void SplittingTheLastTwoMembersPreservesBothStreamsAcrossChannelFlushAndReuse()
        {
            var backend = new Backend();
            using var batch = new RPCBatch(backend, null);
            using var packer = BitPackerPool.Get();
            packer.WriteBits(11, 4);
            var data = new BitData(packer);
            // Two recipients take the direct path. Start with three, then detach C and A.
            var recipients = new List<PlayerID> { A, B, C };
            for (int round = 1; round <= 3; round++)
            {
                batch.Queue(recipients, Header, data, Channel.ReliableOrdered);
                batch.Queue(recipients, Header, data, Channel.Unreliable);
                batch.Queue(C, Header, data, Channel.ReliableOrdered);
                batch.Queue(A, Header, data, Channel.ReliableOrdered);
                batch.FlushChannel(Channel.ReliableOrdered);
                Assert.AreEqual(3 * round - 1, backend.counts[A]);
                Assert.AreEqual(2 * round - 1, backend.counts[B]);
                Assert.AreEqual(3 * round - 1, backend.counts[C]);
                Assert.IsTrue(batch.hasPending);
                batch.Flush();
                Assert.AreEqual(3 * round, backend.counts[A]);
                Assert.AreEqual(2 * round, backend.counts[B]);
                Assert.AreEqual(3 * round, backend.counts[C]);
                Assert.IsFalse(batch.hasPending);
            }
        }

        [Test]
        public void OrdinaryFlushPrecedesImmediateAndForcesOnlyOneTransportSend()
        {
            var backend = new Backend();
            using var regular = new RPCBatch(backend, null);
            using var immediate = new RPCBatch(backend, null, true);
            var module = WithBatches(regular, immediate);
            using var payload = BitPackerPool.Get();
            payload.WriteBits(3, 2);
            var packet = new RPCPacket
            {
                header = new NetworkIdentityRPCHeader { networkId = new NetworkID(13), rpcId = 7, senderId = A },
                data = new BitData(payload)
            };
            module.BatchToServer(packet, Channel.Unreliable, immediate: true);
            module.BatchToServer(packet, Channel.ReliableOrdered, immediate: true);
            Assert.IsTrue(module.hasPendingBatchedRPCs);
            module.FlushBatchedRPCs();
            CollectionAssert.AreEqual(new[] { false, true }, backend.sends);
            Assert.IsFalse(module.hasPendingBatchedRPCs);
            Assert.IsTrue(module.FlushImmediateRPCs());
            Assert.IsFalse(module.FlushImmediateRPCs());

            module.BatchToServer(packet, Channel.Unreliable, immediate: true);
            Assert.IsTrue(module.FlushImmediateRPCs());
            Assert.IsFalse(module.FlushImmediateRPCs());
            CollectionAssert.AreEqual(new[] { false, true, true }, backend.sends);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ServerChangeClearsQueuedWorkAndTheImmediateSendFlag(bool promote)
        {
            var backend = new Backend();
            using var regular = new RPCBatch(backend, null);
            using var immediate = new RPCBatch(backend, null, true);
            var module = WithBatches(regular, immediate);
            using var packer = BitPackerPool.Get();
            packer.WriteBits(1, 1);
            var data = new BitData(packer);
            regular.Queue(A, Header, data, Channel.ReliableOrdered);
            immediate.Queue(B, Header, data, Channel.Unreliable);
            module.MarkImmediateContentPending();
            if (promote)
                module.PromoteToServerModule();
            else
                module.TransferToNewServer();
            Assert.IsFalse(module.hasPendingBatchedRPCs);
            Assert.IsFalse(module.FlushImmediateRPCs());
            Assert.IsEmpty(backend.sends);
        }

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
        public void PacketBatchesCaptureEachTargetAndKeepPooledAndFilteredRecipientsDistinct()
        {
            var received = new List<UnionRPCHeader>();
            var backend = new Backend { loopback = true };
            using var batch = new RPCBatch(backend, (_, header, _, _) => received.Add(header));
            var module = WithBatches(batch);
            using var stream = BitPackerPool.Get();
            stream.WriteBits(1, 1);
            var data = new BitData(stream);
            var child = new ChildRPCPacket
            {
                header = new NetworkModuleRPCHeader { networkId = new NetworkID(7), childId = 3, rpcId = 4, targetId = B },
                data = data
            };
            var first = new UnionRPCHeader(child.header);
            module.BatchToTarget(A, child, Channel.ReliableOrdered);
            child.targetPlayerId = C;
            using var targets = DisposableList<PlayerID>.Create();
            targets.Add(A);
            module.BatchToTargets(targets, child, Channel.ReliableOrdered);
            var broadcast = new StaticRPCPacket { header = new StaticRPCHeader { typeHash = 12, rpcId = 5 }, data = data };
            module.BatchToTargets(new[] { A, B }, broadcast, Channel.ReliableOrdered,
                new ObserverFilter(B, true, default, false));
            var normal = new RPCPacket { header = new NetworkIdentityRPCHeader { networkId = new NetworkID(8) }, data = data };
            module.BatchToTarget(A, normal, Channel.ReliableOrdered);
            batch.Flush();
            CollectionAssert.AreEqual(new[] { first, new UnionRPCHeader(child.header),
                new UnionRPCHeader(broadcast.header), new UnionRPCHeader(normal.header) }, received);
            Assert.IsFalse(backend.counts.ContainsKey(B));
        }

        [Test]
        public void StaticReplayIncludesObserversAndMatchingTargetsButSkipsServerCalls()
        {
            var backend = new Backend { loopback = true };
            var received = new List<(PlayerID player, uint rpc)>();
            using var batch = new RPCBatch(backend, (player, header, _, _) => received.Add((player, header.rpcId.value)));
            var module = WithBatches(batch);
            var buffer = (RPCReplayBuffer)typeof(RPCModule).GetField("_replay",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(module);
            var replay = (Action<PlayerID>)Delegate.CreateDelegate(typeof(Action<PlayerID>), module, "SendAnyStaticRPCs");
            using var stream = BitPackerPool.Get();
            stream.WriteBits(1, 1);
            void Append(byte id, RPCType type) => buffer.Append(new StaticRPCPacket
            {
                header = new StaticRPCHeader { typeHash = 13, rpcId = id },
                data = new BitData(stream)
            }, new RPCSignature { type = type, targetPlayer = A, bufferLast = true });

            try
            {
                Append(1, RPCType.ObserversRPC);
                Append(2, RPCType.TargetRPC);
                Append(3, RPCType.ServerRPC);
                replay(A);
                batch.Flush();
                replay(B);
                batch.Flush();
                CollectionAssert.AreEqual(new[] { (A, 1u), (A, 2u), (B, 1u) }, received);
            }
            finally { buffer.Clear(); }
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

            var module = WithBatches(batch);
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

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void ResetDuringSendCannotReleaseAReplacementBatch(bool shared, bool channelOnly)
        {
            var backend = new Backend();
            using var batch = new RPCBatch(backend, null);
            using var packer = BitPackerPool.Get();
            packer.WriteBits(1, 1);
            var data = new BitData(packer);
            if (shared)
                batch.Queue(new[] { A, B, C }, Header, data, Channel.ReliableOrdered);
            else
                batch.Queue(A, Header, data, Channel.ReliableOrdered);
            backend.afterSend = () =>
            {
                backend.afterSend = null;
                batch.Clear();
                batch.Queue(D, Header, data, Channel.ReliableOrdered);
            };

            if (channelOnly) batch.FlushChannel(Channel.ReliableOrdered);
            else batch.Flush();

            Assert.AreEqual(1, backend.sends.Count);
            Assert.IsTrue(batch.hasPending);
            batch.Flush();
            Assert.AreEqual(1, backend.counts[D]);
            Assert.IsFalse(batch.hasPending);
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
