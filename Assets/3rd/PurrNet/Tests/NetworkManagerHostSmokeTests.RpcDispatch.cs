using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed partial class NetworkManagerHostSmokeTests
    {
        [Test]
        public void RpcDispatchThrowingTargetsReturnTheSnapshotWithoutPartialReplay()
        {
            static IEnumerable<PlayerID> Targets()
            {
                yield return new PlayerID(1, false);
                throw new InvalidOperationException("failed target enumeration");
            }

            var signature = new RPCSignature
            {
                type = RPCType.TargetRPC, bufferLast = true, targetPlayerEnumerable = Targets()
            };
            ListPool<PlayerID>.Destroy(ListPool<PlayerID>.Instantiate());
            int previous = ListPool<PlayerID>.GetCount();
            var replay = RPCReplayBuffer.Create();
            Assert.Throws<InvalidOperationException>(() => replay.Append(default(RPCPacket), signature));
            Assert.IsFalse(replay.hasIdentityCalls);
            Assert.AreEqual(previous, ListPool<PlayerID>.GetCount());
        }

        [UnityTest]
        public IEnumerator RpcDispatchClearDuringLocalDeliveryRetiresOnlyTheOldBatches()
        {
            manager.StartHost();
            yield return WaitForHost("local RPC clear");
            var players = manager.GetModule<PlayersManager>(true);
            using var source = BitPackerPool.Get();
            source.WriteBits(5, 3);
            var bits = new BitData(source);
            foreach (bool immediate in new[] { false, true })
            {
                var order = new List<uint>();
                RPCBatch batch = null;
                void Queue(PlayerID target, uint id) => batch.Queue(target, new UnionRPCHeader
                {
                    staticRpc = new MinimalStaticHeader { typeHash = 13 },
                    rpcId = id,
                    senderId = PlayerID.Server
                }, bits, immediate ? Channel.Unreliable : Channel.ReliableOrdered);

                batch = new RPCBatch(players, (player, header, body, server) =>
                {
                    order.Add(header.rpcId.value);
                    if (header.rpcId.value != 1) return;
                    batch.Clear();
                    Queue(manager.localPlayer, 4);
                    batch.Flush();
                }, subscribeToReceives: false, sendAsImmediate: immediate);

                using (batch)
                {
                    batch.isLocalClient = _ => true;
                    batch.deliverLocally = (count, body, lane) =>
                        batch.ProcessReceivedBatch(PlayerID.Server, count, body, false);
                    Queue(manager.localPlayer, 1);
                    Queue(manager.localPlayer, 2);
                    Queue(new PlayerID(22, false), 3);
                    batch.Flush();
                    CollectionAssert.AreEqual(new uint[] { 1, 4 }, order);
                    Assert.IsFalse(batch.hasPending);
                }
            }
        }

        [UnityTest]
        public IEnumerator RpcDispatchImmediateSoloEntryDrainsItsLocalCopyExactlyOnce()
        {
            manager.StartHost();
            yield return WaitForHost("local RPC above MTU");
            var players = manager.GetModule<PlayersManager>(true);
            // A recipient without a transport connection uses the finite fallback MTU.
            var target = new PlayerID(22, false);
            using var source = BitPackerPool.Get();
            source.WriteBytes(new byte[players.GetMTU(target, Channel.Unreliable, true)]);
            using var immediate = new RPCBatch(players, null, subscribeToReceives: false, sendAsImmediate: true);
            var dispatch = new RPCDispatch();
            dispatch.Bind(null, immediate);
            int copies = 0;
            immediate.isLocalClient = player => player == target;
            immediate.deliverLocally = (count, data, lane) => copies += (int)count.value;
            immediate.onImmediateAutoFlush = () => dispatch.MarkImmediateContentPending();
            immediate.Queue(target, new UnionRPCHeader { staticRpc = new MinimalStaticHeader { typeHash = 13 } },
                new BitData(source), Channel.Unreliable, MTUBehaviour.Fragment);
            Assert.AreEqual(0, copies);
            Assert.IsTrue(dispatch.hasPending);
            Assert.IsTrue(dispatch.FlushImmediate());
            Assert.IsFalse(dispatch.hasPending);
            Assert.IsFalse(dispatch.FlushImmediate());
            Assert.AreEqual(1, copies);
        }

        [UnityTest]
        public IEnumerator RpcDispatchNestedHostBatchesKeepTheirOwnDeliveryMode()
        {
            manager.StartHost();
            yield return WaitForHost("nested RPC batches");
            var server = manager.GetModule<RPCModule>(true);
            var client = manager.GetModule<RPCModule>(false);
            var nested = (Action<PlayerID, ImmediateRPCBatchPacket, bool>)Delegate.CreateDelegate(
                typeof(Action<PlayerID, ImmediateRPCBatchPacket, bool>), client, "OnImmediateBatchReceived");
            using var source = BitPackerPool.Get();
            source.WriteBits(1, 1);
            var message = RPCModule.BuildStaticRawRPC<RPCPacket>(251, source);
            var seen = new List<bool>();
            Action<StaticRPCPacket, RPCInfo, bool> handler = (packet, info, asServer) =>
            {
                seen.Add(info.receivedImmediate);
                if (seen.Count != 1) return;
                server.BatchToTarget(manager.localPlayer, message, Channel.ReliableOrdered);
                server.FlushBatchedRPCs();
                nested(PlayerID.Server, new ImmediateRPCBatchPacket { count = 0, data = message.data }, false);
            };

            // Exercise the normal decoder and handler lookup without adding a new woven RPC.
            var handlers = (IDictionary)typeof(RPCModule)
                .GetField("_rpcHandlers", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            var key = new RPCKey(typeof(RPCPacket), 251);
            var handlerType = handlers.GetType().GetGenericArguments()[1];
            handlers.Add(key, Delegate.CreateDelegate(handlerType, handler.Target, handler.Method));
            try
            {
                server.BatchToTarget(manager.localPlayer, message, Channel.Unreliable, immediate: true);
                server.BatchToTarget(manager.localPlayer, message, Channel.Unreliable, immediate: true);
                Assert.IsTrue(server.FlushImmediateRPCs());
                CollectionAssert.AreEqual(new[] { true, false, true }, seen);
            }
            finally
            {
                handlers.Remove(key);
            }
        }

        [UnityTest]
        public IEnumerator RpcDispatchShutdownReleasesReplayAfterSceneRemoval()
        {
            manager.StartHost();
            yield return WaitForHost("RPC replay");
            var replay = (RPCReplayBuffer)typeof(RPCModule)
                .GetField("_replay", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(manager.GetModule<RPCModule>(true));
            using var source = BitPackerPool.Get();
            source.WriteBits(5, 3);
            var bits = new BitData(source);
            var scene = new SceneID(12);
            var id = new NetworkID(91);
            var signature = new RPCSignature { type = RPCType.ObserversRPC, bufferLast = true };
            var instance = new RPCPacket
            {
                header = new NetworkIdentityRPCHeader { sceneId = scene, networkId = id, rpcId = 7 }, data = bits
            };
            var child = new ChildRPCPacket
            {
                header = new NetworkModuleRPCHeader { sceneId = scene, networkId = id, childId = 1, rpcId = 7 },
                data = bits
            };
            replay.Append(instance, signature);
            replay.Append(child, signature);
            replay.Append(new StaticRPCPacket { header = new StaticRPCHeader { typeHash = 13, rpcId = 7 }, data = bits },
                signature);
            Assert.IsTrue(replay.TryGetInstances(scene, id, out var instances));
            Assert.IsTrue(replay.TryGetChildren(scene, id, out var children));
            var instanceStream = instances[0].stream;
            var childStream = children[0].stream;
            replay.RemoveScene(scene);
            Assert.IsFalse(replay.hasIdentityCalls);
            Assert.AreEqual(0, instanceStream.positionInBits);
            Assert.AreEqual(0, childStream.positionInBits);
            Assert.AreEqual(3, replay.GetStatic(0).stream.positionInBits);

            replay.Append(instance, signature);
            replay.Append(child, signature);
            Assert.IsTrue(replay.hasIdentityCalls);
            manager.StopClient();
            manager.StopServer();
            yield return WaitFor(manager, () => !replay.hasIdentityCalls && replay.staticCount == 0, "RPC shutdown");
        }
    }
}
