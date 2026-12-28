using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformDeferredPoseTests
    {
        private NTUnknownWait _wait;

        [SetUp]
        public void SetUp() => _wait = new NTUnknownWait();

        [TearDown]
        public void TearDown() => _wait?.body?.Dispose();

        // Distinct bit patterns at both ends catch stale offsets after compaction.
        private void Remember(ushort tick, long order, bool absolute, byte value, int length = 19)
        {
            using var packet = BitPackerPool.Get();
            packet.WriteBits(0, 3);
            packet.WriteBits(value, 8);
            packet.AdvanceBits(length - 16);
            packet.WriteBits(value, 8);
            packet.ResetPositionAndMode(true);
            packet.SetBitPosition(3);
            _wait.Remember(packet, new NTReceiveSample
            {
                tick = tick, order = order, absolute = absolute, length = length
            });
            Assert.LessOrEqual(_wait.body.positionInBits, NTUnknownWait.MAX_BITS);
            Assert.LessOrEqual(_wait.entries.Count, NTUnknownWait.MAX_ENTRIES);
        }

        private void CheckValues(params byte[] values)
        {
            Assert.AreEqual(values.Length, _wait.entries.Count);
            using var reader = BitPackerPool.Get(_wait.body.ToByteData());
            for (int i = 0; i < values.Length; ++i)
            {
                var entry = _wait.entries[i];
                reader.SetBitPosition(entry.start);
                Assert.AreEqual(values[i], reader.ReadBits(8));
                reader.SetBitPosition(entry.start + entry.length - 8);
                Assert.AreEqual(values[i], reader.ReadBits(8));
            }
        }

        [Test]
        public void SpawnWaitSkipsArrivalFlushAndRepairWaitExpiresAfterEightRetries()
        {
            Remember(1, 1, true, 1);
            Assert.IsTrue(_wait.AwaitSpawn());
            for (int i = 0; i < 900; ++i)
                Assert.IsTrue(_wait.AwaitSpawn());
            Assert.IsFalse(_wait.AwaitSpawn());

            Remember(2, 2, false, 2);
            for (int i = 0; i < 8; ++i)
                Assert.IsTrue(_wait.AwaitRepair());
            Assert.IsFalse(_wait.AwaitRepair());
        }

        [TestCase(10, 11)]
        [TestCase(65535, 0)]
        [TestCase(11, 11)]
        public void LateAbsoluteKeepsNewerDeltaAndIgnoresEarlierPackets(int older, int newer)
        {
            Remember((ushort)older, -2, true, 10);
            Remember((ushort)newer, 1, false, 13);
            Remember((ushort)newer, 0, true, 12);
            Remember((ushort)older, -1, true, 11);
            Remember((ushort)older, -3, false, 9);
            CheckValues(12, 13);
            Assert.IsTrue(_wait.entries[0].absolute);
            Assert.AreEqual(0, _wait.entries[0].order);
        }

        [Test]
        public void EntryLimitProtectsLateAnchorAndNewestDeltasAcrossWrap()
        {
            for (ushort i = 0; i < 13; ++i)
                Remember(i, i, false, (byte)i);
            Remember(ushort.MaxValue, -1, true, 99);
            Remember(1, 1, false, 1);
            CheckValues(99, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12);
        }

        [Test]
        public void BitLimitCompactsUnalignedBodiesAndKeepsTheirOffsetsReadable()
        {
            Remember(12, 2, false, 12, 6201);
            Remember(10, 0, true, 10, 6020);
            Remember(11, 1, false, 11, 6500);
            CheckValues(10, 12);
            Remember(13, 3, false, 13, 6500);
            CheckValues(10, 13);
            Remember(15, 5, false, 15);
            Remember(14, 4, true, 14, 6500);
            CheckValues(14, 15);
            Remember(16, 6, true, 16, NTUnknownWait.MAX_BITS);
            Remember(17, 7, false, 17);
            CheckValues(16);
        }

        internal static Action Flush(NetworkTransformModule module)
        {
            var receiver = typeof(NetworkTransformModule).GetField("_receiver",
                BindingFlags.NonPublic | BindingFlags.Instance).GetValue(module);
            return (Action)Delegate.CreateDelegate(typeof(Action), receiver, "FlushAcks");
        }

        [Test]
        public void IgnoredOldSamplesDoNotPostponeExpiryAndTheBodyReturnsOnce()
        {
            var module = new NetworkTransformModule(null, null, null, default,
                new HierarchyFactory(null, null, null, null));
            var stream = module.GetRecvStream(PlayerID.Server);
            var id = new NetworkID(42);
            Remember(15, 1, true, 15);
            stream.unknownWaiting.Add(id, _wait);
            var original = _wait.body;
            try
            {
                var flush = Flush(module);
                flush();
                for (int i = 0; i < 900; ++i) flush();
                Assert.IsTrue(stream.unknownWaiting.ContainsKey(id));
                Remember(14, 0, true, 14);
                flush();
                Assert.IsEmpty(stream.unknownWaiting);
                flush();
                using var first = BitPackerPool.Get();
                using var second = BitPackerPool.Get();
                Assert.AreSame(original, first);
                Assert.AreNotSame(original, second);
            }
            finally
            {
                module.TransferToNewServer();
                _wait = null;
            }
        }
    }

    public sealed partial class NetworkLifecycleIntegrationTests
    {
        [UnityTest]
        public IEnumerator DeferredPoseInOrderReachesTheEncodedPosition() => ReceiveBeforeSpawn(false);

        [UnityTest]
        public IEnumerator DeferredPoseOutOfOrderReachesTheEncodedPosition() => ReceiveBeforeSpawn(true);

        private IEnumerator ReceiveBeforeSpawn(bool reversed)
        {
            yield return StartServer(30);
            var connection = new Connection(89);
            var owner = Connect(connection);
            var go = new GameObject("Deferred pose");
            go.SetActive(false);
            _subject = go.AddComponent<NetworkTransform>();
            _subject.enabled = false;
            _subject.PreparePrefabInfo(Prefab, 0, true, false);
            _subject.adaptiveSync = false;
            var original = new NetworkID(7911);
            var target = new NetworkID(7912);
            Spawn(original);

            var module = new NetworkTransformModule(null, null, null, _scene, _manager.GetModule<HierarchyFactory>(true));
            var stream = module.GetRecvStream(PlayerID.Server);
            var receive = (Action<PlayerID, NetworkTransformUnreliableDelta, bool>)Delegate.CreateDelegate(
                typeof(Action<PlayerID, NetworkTransformUnreliableDelta, bool>), module, "OnUnreliableDelta");
            var refresh = (Action)Delegate.CreateDelegate(typeof(Action), _subject, "RefreshCurrentState");

            NetworkTransformState Capture(ushort tick, float x)
            {
                go.transform.position = Vector3.right * x;
                refresh();
                _subject.CaptureUnreliableState(tick);
                Assert.IsTrue(_subject.TryGetCapturedAt(tick, out var state));
                return state;
            }

            void Deliver(ushort tick, ushort seq, BitPacker body)
            {
                using var packet = BitPackerPool.Get();
                Packer<int>.Write(packet, 1);
                DeltaPacker<PackedInt>.Write(packet, default, body.positionInBits);
                DeltaPacker<NetworkID>.Write(packet, default, target);
                packet.WriteBitsFrom(body, 0, body.positionInBits);
                receive(PlayerID.Server, new NetworkTransformUnreliableDelta(_scene, seq, tick, packet), false);
            }

            try
            {
                using var older = BitPackerPool.Get();
                using var anchor = BitPackerPool.Get();
                using var delta = BitPackerPool.Get();
                Capture(65535, 10);
                older.WriteBit(true);
                Packer<byte>.Write(older, 40);
                _subject.WriteAbsoluteState(older);
                var baseline = Capture(0, 20);
                anchor.WriteBit(true);
                Packer<byte>.Write(anchor, 40);
                _subject.WriteAbsoluteState(anchor);
                Capture(1, 23);
                delta.WriteBit(false);
                delta.WriteBit(false);
                delta.WriteBits(0, NTUnreliable.DISTANCE_BITS);
                _subject.WriteDeltaState(delta, baseline, NTUnreliable.GetDeltaPrediction(baseline, default, 1));

                if (reversed)
                {
                    Deliver(1, 0, delta);
                    Deliver(0, 65535, anchor);
                    Deliver(65535, 65534, older);
                }
                else
                {
                    Deliver(65535, 65534, older);
                    Deliver(0, 65535, anchor);
                    Deliver(1, 0, delta);
                }
                Assert.AreEqual(3u, stream.acks.window.ackBits);
                Assert.AreEqual(2, stream.unknownWaiting[target].entries.Count);
                stream.acks.TakeHeader();

                Reuse(original, target);
                _subject.GiveOwnership(owner, propagateToChildren: false);
                Assert.IsFalse(_subject.isController);
                NetworkTransformDeferredPoseTests.Flush(module)();
                Assert.IsEmpty(stream.unknownWaiting);
                Assert.IsTrue(_subject.unreliableRecvHistory.TryGet(1, out _, out _, out var gen));
                Assert.AreEqual(40, gen);
                Assert.AreEqual(23, _subject.latestReadPosition.x, 0.01f);
                var update = (Action)Delegate.CreateDelegate(typeof(Action), _subject, "UpdateNT");
                double deadline = Time.realtimeSinceStartupAsDouble + 3;
                while (_subject.ticksBehind > 0)
                {
                    Assert.Less(Time.realtimeSinceStartupAsDouble, deadline);
                    update();
                    yield return null;
                }
                Assert.AreEqual(23, go.transform.position.x, 0.01f);
            }
            finally
            {
                module.TransferToNewServer();
                _transport.Drop(connection);
            }
        }
    }
}
