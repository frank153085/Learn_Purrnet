using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class HierarchySpawnPacketBatcherTests
    {
        private static readonly SceneID Scene = new(7);
        private static readonly PlayerID A = new(1, false);
        private static readonly PlayerID B = new(2, false);
        private static readonly PlayerID C = new(3, false);

        private sealed class Recorder : IPlayerBroadcaster
        {
            public readonly List<string> events = new();
            public bool failSend;
            public SpawnPacketBatch last;

            private void Record<T>(string destination, T data)
            {
                if (data is SpawnPacket)
                {
                    events.Add(destination);
                    if (failSend) throw new InvalidOperationException("Test send failure");
                    return;
                }

                last = (SpawnPacketBatch)(object)data;
                events.Add($"{destination} {last.spawnPackets.Count}/{last.despawnPackets.Count}");
                if (failSend)
                    throw new InvalidOperationException("Test send failure");
            }

            public void Send<T>(PlayerID player, T data, Channel method, MTUExceededBehaviour? mtuOverride)
                => Record(player.id.value.ToString(), data);

            public void Send<T>(IReadOnlyList<PlayerID> players, T data, Channel method, MTUExceededBehaviour? mtuOverride)
            {
                var ids = new List<ulong>();
                foreach (var player in players)
                    ids.Add(player.id.value);
                Record(string.Join(",", ids), data);
            }

            public void SendToServer<T>(T data, Channel method, MTUExceededBehaviour? mtuOverride)
                => Record("server", data);

            public void SendToAll<T>(T data, Channel method, MTUExceededBehaviour? mtuOverride)
                => throw new NotSupportedException();
            public void Subscribe<T>(PlayerBroadcastDelegate<T> callback) where T : new()
                => throw new NotSupportedException();
            public void Unsubscribe<T>(PlayerBroadcastDelegate<T> callback) where T : new()
                => throw new NotSupportedException();
        }

        private Recorder _recorder;
        private SpawnPacketBatcher _batch;
        private readonly List<PlayerID> _kicked = new();

        [SetUp]
        public void SetUp()
        {
            _kicked.Clear();
            _recorder = new Recorder();
            _batch = new SpawnPacketBatcher(Scene, _recorder, (player, packets, count, failed) =>
            {
                for (int i = 0; i < count; i++)
                    Assert.AreEqual(player, packets[i].packetIdx.target);
                _recorder.events.Add($"{(failed ? "failed" : "done")}{player.id.value}");
            }, () => _recorder.events.Add("clear"), _kicked.Add);
        }

        private static SpawnPacket Spawn(PlayerID target, ulong index, byte data = 1)
        {
            var packer = BitPackerPool.Get();
            packer.WriteBits(data, 3);
            return new SpawnPacket
            {
                sceneId = Scene,
                packetIdx = new SpawnID(index, target, null),
                customData = new BitData(packer),
                prototype = new GameObjectPrototype
                {
                    rotation = Quaternion.identity,
                    framework = DisposableList<GameObjectFrameworkPiece>.Create()
                }
            };
        }

        [Test]
        public void ImmediateSendFailureReleasesOnlyOwnedData()
        {
            _recorder.failSend = true;
            var owned = Spawn(PlayerID.Server, 1);
            Assert.Throws<InvalidOperationException>(() => _batch.SendImmediate(PlayerID.Server, owned));
            Assert.IsTrue(owned.prototype.framework.isDisposed);
            var borrowed = Spawn(A, 2);
            borrowed.borrowedPrototype = true;
            try
            {
                Assert.Throws<InvalidOperationException>(() => _batch.SendImmediate(A, borrowed));
                Assert.IsFalse(borrowed.prototype.framework.isDisposed);
                CollectionAssert.AreEqual(new[] { "server", "1" }, _recorder.events);
            }
            finally
            {
                borrowed.prototype.Dispose();
            }
        }

        [Test]
        public void MixedBatchRoundTripPreservesPayloadOrderAndOmitsLocalTargets()
        {
            NetworkManager.CallAllRegisters();
            using var batch = new SpawnPacketBatch(Scene, DisposableList<SpawnPacket>.Create(),
                DisposableList<DespawnPacket>.Create());
            var pose = new LocalTransform(Vector3.zero, Quaternion.identity, Vector3.one);
            for (var i = 0; i < 2; i++)
            {
                var packet = Spawn(A, (ulong)(41 + i), (byte)(3 + i));
                packet.packetIdx.scope = B;
                packet.isAsync = packet.bypassPool = i == 1;
                packet.prototype.framework.Add(new GameObjectFrameworkPiece(pose, new PrefabPieceID(17, 0),
                    new NetworkID((uint)(21 + i)), 0, true, Array.Empty<int>()));
                batch.spawnPackets.Add(packet);
                batch.despawnPackets.Add(new DespawnPacket
                {
                    sceneId = Scene, parentId = new NetworkID((uint)(31 + i)), destroyAsync = i == 0
                });
            }

            using var writer = BitPackerPool.Get();
            Packer<SpawnPacketBatch>.Write(writer, batch);
            using var reader = BitPackerPool.Get(writer.ToByteData());
            using var received = Packer<SpawnPacketBatch>.Read(reader);
            Assert.AreEqual(writer.positionInBits, reader.positionInBits);
            Assert.AreEqual(Scene, received.sceneId);
            Assert.AreEqual(2, received.spawnPackets.Count);
            Assert.AreEqual(2, received.despawnPackets.Count);
            for (var i = 0; i < 2; i++)
            {
                var expected = batch.spawnPackets[i];
                var actual = received.spawnPackets[i];
                Assert.AreEqual(expected.packetIdx.WithTarget(default), actual.packetIdx);
                Assert.AreEqual(expected.isAsync, actual.isAsync);
                Assert.AreEqual(expected.bypassPool, actual.bypassPool);
                Assert.IsTrue(expected.customData.Equals(actual.customData));
                Assert.AreEqual(expected.prototype.framework[0].id, actual.prototype.framework[0].id);
                Assert.AreEqual(batch.despawnPackets[i], received.despawnPackets[i]);
            }
        }

        [Test]
        public void GroupsIdenticalPayloadsIgnoringTargetsAndNotifiesEachRecipientAfterSending()
        {
            var root = new NetworkID(41);
            var index = _batch.IndexForRoot(root);
            _batch.AddSpawn(A, Spawn(A, index));
            _batch.AddSpawn(B, Spawn(B, index, 2));
            _batch.AddSpawn(C, Spawn(C, _batch.IndexForRoot(root)));
            _batch.AddSpawn(PlayerID.Server, Spawn(PlayerID.Server, _batch.NextIndex()));
            _batch.Flush();

            CollectionAssert.AreEqual(new[]
            {
                "1,3 1/0", "2 1/0", "done1", "done2", "done3", "server 1/0", "done0", "clear"
            }, _recorder.events);
            Assert.AreNotEqual(index, _batch.IndexForRoot(root));
            Assert.IsTrue(_recorder.last.spawnPackets.isDisposed);
            Assert.IsTrue(_recorder.last.despawnPackets.isDisposed);
        }

        [Test]
        public void DeferredFlushHoldsDespawnsUntilTheirIdsRespawn()
        {
            var id = new NetworkID(12);
            var despawn = new DespawnPacket { sceneId = Scene, parentId = id };
            _batch.AddSpawn(A, Spawn(A, _batch.NextIndex()));
            _batch.AddDespawn(A, despawn);
            _batch.AddDespawn(B, despawn);
            _batch.RecordDespawn(id);
            _batch.DeferFlush();
            _batch.FlushDeferredSpawns();
            _batch.FlushDeferredSpawns();
            CollectionAssert.AreEqual(new[] { "1 1/0", "done1", "clear" }, _recorder.events);

            var go = new GameObject("Respawn test");
            go.SetActive(false);
            try
            {
                var identity = go.AddComponent<NetworkIdentity>();
                var spawned = new List<NetworkIdentity> { identity };
                _recorder.events.Clear();
                identity.SetID(new NetworkID(13));
                _batch.FlushIfRespawningDespawnedId(spawned);
                Assert.IsEmpty(_recorder.events);

                identity.SetID(id);
                _batch.FlushIfRespawningDespawnedId(spawned);
                CollectionAssert.AreEqual(new[] { "1,2 0/1", "clear" }, _recorder.events);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void FailedDeferredSendKeepsHeldDespawnUntilIdReuse()
        {
            var id = new NetworkID(12);
            var packet = Spawn(PlayerID.Server, 0);
            _batch.AddSpawn(PlayerID.Server, packet);
            _batch.AddDespawn(PlayerID.Server, new DespawnPacket { sceneId = Scene, parentId = id });
            _batch.RecordDespawn(id);
            _batch.DeferFlush();
            _recorder.failSend = true;
            Assert.Throws<InvalidOperationException>(() => _batch.FlushDeferredSpawns());
            Assert.IsTrue(packet.prototype.framework.isDisposed);
            CollectionAssert.AreEqual(new[] { "server 1/0", "clear" }, _recorder.events);

            _recorder.failSend = false;
            _recorder.events.Clear();
            var go = new GameObject("Reused ID");
            go.SetActive(false);
            try
            {
                var identity = go.AddComponent<NetworkIdentity>();
                identity.SetID(id);
                var respawn = new List<NetworkIdentity> { identity };
                _batch.FlushIfRespawningDespawnedId(respawn);
                _batch.FlushIfRespawningDespawnedId(respawn);
                CollectionAssert.AreEqual(new[] { "server 0/1", "done0", "clear" }, _recorder.events);
                Assert.IsTrue(_recorder.last.despawnPackets.isDisposed);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void DespawnOnlyBatchStillTravelsToTheServer()
        {
            _batch.AddDespawn(PlayerID.Server, new DespawnPacket { sceneId = Scene, parentId = new NetworkID(1) });
            _batch.Flush();
            CollectionAssert.AreEqual(new[] { "server 0/1", "done0", "clear" }, _recorder.events);
        }

        [Test]
        public void HostViewTakesOwnershipWhileBorrowedPrototypesStayWithTheCache()
        {
            var host = Spawn(PlayerID.hostView, 1);
            var borrowed = Spawn(A, 2);
            borrowed.borrowedPrototype = true;
            try
            {
                _batch.AddSpawn(PlayerID.hostView, host);
                _batch.AddSpawn(A, borrowed);
                Assert.IsTrue(_batch.TryTakeHostView(out var taken));
                using (taken)
                {
                    Assert.IsFalse(_batch.TryTakeHostView(out _));
                    _batch.Flush();
                    CollectionAssert.AreEqual(new[] { "1 1/0", "done1", "clear" }, _recorder.events);
                    Assert.IsFalse(taken.spawnPackets.isDisposed);
                    Assert.IsFalse(borrowed.prototype.framework.isDisposed);
                }
                Assert.IsTrue(host.prototype.framework.isDisposed);
            }
            finally
            {
                borrowed.prototype.Dispose();
            }
        }

        [Test]
        public void FailedGroupIsReleasedAndSuppressedUntilDeferredKick()
        {
            _recorder.failSend = true;
            _batch.AddSpawn(A, Spawn(A, 0));
            _batch.AddSpawn(B, Spawn(B, 0));
            LogAssert.Expect(LogType.Error, new Regex(@"^\[HierarchyV2\] Failed to send spawn batch.*Test send failure"));
            _batch.Flush();

            _recorder.failSend = false;
            _batch.AddSpawn(A, Spawn(A, 1));
            _batch.AddSpawn(C, Spawn(C, 1));
            _batch.Flush();
            CollectionAssert.AreEqual(new[]
            {
                "1,2 1/0", "failed1", "failed2", "clear", "3 1/0", "failed1", "done3", "clear"
            }, _recorder.events);
            Assert.IsEmpty(_kicked);
            _batch.KickFailedPlayers();
            _batch.KickFailedPlayers();
            CollectionAssert.AreEquivalent(new[] { A, B }, _kicked);
        }

        [Test]
        public void ServerSendExceptionStillReleasesPacketsAndClearsTheCache()
        {
            _recorder.failSend = true;
            var packet = Spawn(PlayerID.Server, 0);
            _batch.AddSpawn(PlayerID.Server, packet);
            Assert.Throws<InvalidOperationException>(() => _batch.Flush());
            Assert.IsTrue(packet.prototype.framework.isDisposed);
            _batch.Flush();
            CollectionAssert.AreEqual(new[] { "server 1/0", "clear", "clear" }, _recorder.events);
        }
    }
}
