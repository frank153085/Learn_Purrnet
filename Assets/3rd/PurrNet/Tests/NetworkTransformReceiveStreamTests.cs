using System;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformFeedbackTests
    {
        private sealed class FeedbackTransport : LocalTransport, ITransport
        {
            public Action<ByteData, Channel> onSend;
            public int attempts;

            void ITransport.SendToServer(ByteData data, Channel method)
            {
                attempts++;
                onSend?.Invoke(data, method);
            }
        }

        private GameObject _host;
        private FeedbackTransport _transport;
        private NetworkTransformModule _module;
        private NTUnreliableRecvStream _stream;
        private Action _flush;
        private Action<NTUnreliableRecvStream, NetworkID, ushort> _queueNack;

        [OneTimeSetUp]
        public void RegisterPackers() => NetworkManager.CallAllRegisters();

        [SetUp]
        public void SetUp()
        {
            _host = new GameObject("Transform feedback");
            _host.SetActive(false);
            _transport = _host.AddComponent<FeedbackTransport>();
            var manager = _host.AddComponent<NetworkManager>();
            manager.transport = _transport;
            var messages = new PlayersBroadcaster(new BroadcastModule(manager, false), null);
            _module = new NetworkTransformModule(manager, messages, null, default, null);
            _stream = _module.GetRecvStream(PlayerID.Server);
            var receiver = typeof(NetworkTransformModule).GetField("_receiver",
                BindingFlags.NonPublic | BindingFlags.Instance).GetValue(_module);
            _flush = (Action)Delegate.CreateDelegate(typeof(Action), receiver, "FlushAcks");
            _queueNack = (Action<NTUnreliableRecvStream, NetworkID, ushort>)Delegate.CreateDelegate(
                typeof(Action<NTUnreliableRecvStream, NetworkID, ushort>), receiver.GetType(), "SendNack");
        }

        [TearDown]
        public void TearDown()
        {
            _module.TransferToNewServer();
            UnityEngine.Object.DestroyImmediate(_host);
        }

        private static T ReadFeedback<T>(ByteData data)
        {
            using var body = BitPackerPool.Get(data);
            body.ResetPositionAndMode(true);
            Assert.AreEqual(Utils.Hasher.GetStableHashU32<T>(), Packer<uint>.Read(body));
            return Packer<T>.Read(body);
        }

        [Test]
        public void NackFailureReturnsBothListsAndRetriesOnlyOutstandingTicks()
        {
            var id = new NetworkID(8);
            var repaired = new NetworkID(9);
            var newer = new NetworkID(10);
            _stream.pendingNacks.Add(id, 3);
            _stream.pendingNacks.Add(repaired, 4);
            _stream.pendingNacks.Add(newer, ushort.MaxValue);
            ListPool<NetworkID>.Destroy(ListPool<NetworkID>.Instantiate(3));
            ListPool<ushort>.Destroy(ListPool<ushort>.Instantiate(3));
            int ids = ListPool<NetworkID>.GetCount();
            int ticks = ListPool<ushort>.GetCount();
            _transport.onSend = (_, channel) =>
            {
                Assert.AreEqual(Channel.ReliableUnordered, channel);
                _stream.pendingNacks.Remove(repaired);
                _queueNack(_stream, newer, 0);
                throw new InvalidOperationException();
            };
            Assert.Throws<InvalidOperationException>(() => _flush());
            Assert.AreEqual(ids, ListPool<NetworkID>.GetCount());
            Assert.AreEqual(ticks, ListPool<ushort>.GetCount());
            Assert.AreEqual(2, _stream.pendingNacks.Count);
            _transport.onSend = (data, _) =>
            {
                var nack = ReadFeedback<NetworkTransformUnreliableNack>(data);
                using var sentIds = nack.ids;
                using var sentTicks = nack.ticks;
                CollectionAssert.AreEquivalent(new[] { id, newer }, sentIds.list);
                Assert.AreEqual(3, sentTicks[sentIds.IndexOf(id)]);
                Assert.AreEqual(0, sentTicks[sentIds.IndexOf(newer)]);
                _queueNack(_stream, id, 7);
            };
            _flush();
            Assert.AreEqual(1, _stream.pendingNacks.Count);
            Assert.AreEqual(7, _stream.pendingNacks[id]);
            _transport.onSend = null;
            _flush();
            _flush();
            Assert.AreEqual(3, _transport.attempts);
            Assert.IsEmpty(_stream.pendingNacks);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AckFailureRetriesTheLatestWindowNextTick(bool receiveDuringSend)
        {
            _stream.acks.window.MarkReceived(ushort.MaxValue, out _);
            _stream.acks.Commit(NTUnreliable.BASELINE_ANCHOR_TICKS);
            _transport.onSend = (data, channel) =>
            {
                Assert.AreEqual(Channel.Unreliable, channel);
                if (receiveDuringSend)
                {
                    _stream.acks.window.MarkReceived(0, out _);
                    _stream.acks.Commit(1);
                }
                throw new InvalidOperationException();
            };
            Assert.Throws<InvalidOperationException>(() => _flush());
            Assert.IsTrue(_stream.acks.hasPending);
            _transport.onSend = (data, _) =>
            {
                var ack = ReadFeedback<NetworkTransformUnreliableAck>(data);
                Assert.AreEqual(receiveDuringSend ? 0 : ushort.MaxValue, ack.seq);
                Assert.AreEqual(receiveDuringSend ? 1u : 0u, ack.ackBits);
            };
            _flush();
            Assert.AreEqual(2, _transport.attempts);
            Assert.IsFalse(_stream.acks.hasPending);
            _flush();
            Assert.AreEqual(2, _transport.attempts);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FailedAckDoesNotRepeatANewerPiggybackedWindow(bool outOfOrder)
        {
            _stream.acks.window.MarkReceived(9, out _);
            _stream.acks.Commit(NTUnreliable.BASELINE_ANCHOR_TICKS);
            _transport.onSend = (_, _) =>
            {
                Assert.IsTrue(_stream.acks.window.MarkReceived((ushort)(outOfOrder ? 8 : 10), out _));
                _stream.acks.Commit(1);
                _stream.acks.TakeHeader();
                throw new InvalidOperationException();
            };
            Assert.Throws<InvalidOperationException>(() => _flush());
            Assert.IsFalse(_stream.acks.hasPending);
            _flush();
            Assert.AreEqual(1, _transport.attempts);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FailedFeedbackCannotReopenARetiredStream(bool nack)
        {
            if (nack)
                _stream.pendingNacks.Add(new NetworkID(8), 4);
            else
            {
                _stream.acks.window.MarkReceived(9, out _);
                _stream.acks.Commit(NTUnreliable.BASELINE_ANCHOR_TICKS);
            }
            _transport.onSend = (_, _) =>
            {
                _module.TransferToNewServer();
                _module.GetRecvStream(PlayerID.Server);
                throw new InvalidOperationException();
            };
            Assert.Throws<InvalidOperationException>(() => _flush());
            var fresh = _module.GetRecvStream(PlayerID.Server);
            Assert.AreNotSame(_stream, fresh);
            Assert.IsEmpty(fresh.pendingNacks);
            Assert.IsFalse(fresh.acks.hasPending);
            _flush();
            Assert.AreEqual(1, _transport.attempts);
        }
    }

    public sealed class NetworkTransformReceiveStreamTests
    {
        [OneTimeSetUp]
        public void RegisterPackers() => NetworkManager.CallAllRegisters();

        [TestCase(false)]
        [TestCase(true)]
        public void LeavingTheSceneReturnsBothDeferredBodiesOnce(bool leaveAsServer)
        {
            var module = new NetworkTransformModule(null, null, null, default, null);
            var peer = new PlayerID(17, false);
            var stream = module.GetRecvStream(peer);
            var other = module.GetRecvStream(PlayerID.Server);
            var id = new NetworkID(42);
            var spawn = BitPackerPool.Get();
            var baseline = BitPackerPool.Get();
            stream.unknownWaiting.Add(id, new NTUnknownWait { body = spawn });
            stream.baselineWaiting.Add(id, new NTUnknownWait { body = baseline });

            var leave = (Action<PlayerID, SceneID, bool>)Delegate.CreateDelegate(
                typeof(Action<PlayerID, SceneID, bool>), module, "OnPlayerUnloadedScene");
            leave(peer, default, leaveAsServer);
            leave(peer, default, leaveAsServer);

            using var a = BitPackerPool.Get();
            using var b = BitPackerPool.Get();
            using var c = BitPackerPool.Get();
            CollectionAssert.AreEquivalent(new[] { spawn, baseline }, new[] { a, b });
            Assert.AreNotSame(a, c);
            Assert.AreNotSame(b, c);
            Assert.IsEmpty(stream.unknownWaiting);
            Assert.IsEmpty(stream.baselineWaiting);
            Assert.AreEqual(leaveAsServer, ReferenceEquals(other, module.GetRecvStream(PlayerID.Server)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MalformedPacketCanBeRetransmittedWithoutAdvancingTheWindow(bool truncated)
        {
            var factory = new HierarchyFactory(null, null, null, null);
            var module = new NetworkTransformModule(null, null, null, default, factory);
            var receive = (Action<PlayerID, NetworkTransformUnreliableDelta, bool>)Delegate.CreateDelegate(
                typeof(Action<PlayerID, NetworkTransformUnreliableDelta, bool>), module, "OnUnreliableDelta");
            var sender = new PlayerID(17, false);
            var stream = module.GetRecvStream(sender);
            stream.acks.window.MarkReceived(5, out _);
            stream.acks.Commit(1);
            var saved = stream.acks;
            using var malformed = BitPackerPool.Get();
            if (!truncated)
            {
                Packer<int>.Write(malformed, 1);
                DeltaPacker<PackedInt>.Write(malformed, default, 999);
                DeltaPacker<NetworkID>.Write(malformed, default, new NetworkID(11));
            }
            var data = new NetworkTransformUnreliableDelta(default, 8, 6, malformed) { patch = true, repair = true };
            var list = ListPool<NTUnreliableEntry>.Instantiate();
            ListPool<NTUnreliableEntry>.Destroy(list);
            int pooled = ListPool<NTUnreliableEntry>.GetCount();
            receive(sender, data, true);
            Assert.AreEqual(pooled, ListPool<NTUnreliableEntry>.GetCount());
            Assert.AreEqual(saved, stream.acks);
            Assert.IsFalse(stream.ring[8].used);
            Assert.IsFalse(stream.hasPatches || stream.sendsRepairs);
            Assert.IsEmpty(stream.pendingNacks);

            using var complete = BitPackerPool.Get();
            Packer<int>.Write(complete, 0);
            data.packet = complete.ToByteData();
            receive(sender, data, true);
            Assert.AreEqual(8, stream.acks.window.latestSeq);
            Assert.AreEqual(4u, stream.acks.window.ackBits);
            Assert.IsTrue(stream.ring[8].used);
            Assert.IsTrue(stream.hasPatches && stream.sendsRepairs);
            var committed = stream.acks;
            receive(sender, data, true);
            Assert.AreEqual(committed, stream.acks);
            Assert.AreEqual(pooled, ListPool<NTUnreliableEntry>.GetCount());
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ChangingServersDropsTheOldReceiveWindowsAndReleasesTheirSlots(bool promote)
        {
            var module = new NetworkTransformModule(null, null, null, default, null);
            var peer = new PlayerID(17, false);
            var server = module.GetRecvStream(PlayerID.Server);
            var other = module.GetRecvStream(peer);
            Assert.AreNotSame(server, other);
            Assert.AreSame(server, module.GetRecvStream(PlayerID.Server));
            server.acks.window.MarkReceived(0, out _);
            server.acks.Commit(4);
            server.clock.Sample(10, 1);
            other.ring[2] = new NTUnreliableSlot { used = true, seq = 2 };

            if (promote)
                module.PromoteToServerModule();
            else
                module.TransferToNewServer();

            var fresh = module.GetRecvStream(PlayerID.Server);
            Assert.AreNotSame(server, fresh);
            Assert.AreNotSame(other, module.GetRecvStream(peer));
            Assert.IsFalse(other.ring[2].used);
            Assert.IsFalse(fresh.acks.hasPending);
            Assert.IsFalse(fresh.clock.initialized);
            Assert.IsTrue(fresh.acks.window.MarkReceived(0, out _));
        }

        [Test]
        public void SequenceWrapKeepsTheLastThirtyTwoPacketsAndRejectsDuplicates()
        {
            var window = new NTReceiveAcks.Window();
            Assert.IsTrue(window.MarkReceived(ushort.MaxValue, out long first));
            Assert.AreEqual(0, first);
            Assert.IsTrue(window.MarkReceived(31, out long next));
            Assert.AreEqual(32, next);
            Assert.AreEqual(1u << 31, window.ackBits);
            Assert.IsFalse(window.MarkReceived(ushort.MaxValue, out _));
            Assert.IsFalse(window.MarkReceived(65534, out _));
            Assert.IsTrue(window.MarkReceived(30, out long late));
            Assert.AreEqual(31, late);
            Assert.AreEqual((1u << 31) | 1u, window.ackBits);
            Assert.IsFalse(window.MarkReceived(31, out _));
            Assert.IsTrue(window.MarkReceived(64, out _));
            Assert.AreEqual(0, window.ackBits);
        }

        [Test]
        public void RollingBackATruncatedPacketPreservesThePriorAck()
        {
            var acks = new NTReceiveAcks();
            acks.window.MarkReceived(5, out _);
            acks.Commit(1);
            var saved = acks.window;
            Assert.IsTrue(acks.window.MarkReceived(8, out _));
            acks.window = saved;
            Assert.IsTrue(acks.hasPending);
            var header = acks.TakeHeader();
            Assert.AreEqual(5, header.seq);
            Assert.AreEqual(0, header.ackBits);
            Assert.IsFalse(acks.hasPending);
            Assert.IsTrue(acks.window.MarkReceived(8, out _));
        }

        [Test]
        public void TimeAndAnchorFlushesRestartAfterConsumingTheHeader()
        {
            var acks = new NTReceiveAcks();
            acks.window.MarkReceived(1, out _);
            acks.Commit(1);
            for (int i = 1; i < NTUnreliable.ACK_INTERVAL_TICKS; i++)
                Assert.IsFalse(acks.ShouldFlushAfterTick());
            Assert.IsTrue(acks.ShouldFlushAfterTick());
            acks.TakeHeader();
            Assert.IsFalse(acks.ShouldFlushAfterTick());

            acks.window.MarkReceived(2, out _);
            acks.Commit(NTUnreliable.BASELINE_ANCHOR_TICKS);
            Assert.IsFalse(acks.ShouldFlushAfterPacket());
            Assert.IsTrue(acks.ShouldFlushAfterTick());
            acks.TakeHeader();
            acks.window.MarkReceived(3, out _);
            acks.Commit(5);
            Assert.IsFalse(acks.ShouldFlushAfterTick());
        }

        [Test]
        public void BusyStreamsFlushHalfwayThroughTheWindow()
        {
            var acks = new NTReceiveAcks();
            for (ushort seq = 1; seq <= NTUnreliable.ACK_WINDOW / 2; seq++)
            {
                Assert.IsFalse(acks.ShouldFlushAfterPacket());
                acks.window.MarkReceived(seq, out _);
                acks.Commit(1);
            }

            Assert.IsTrue(acks.ShouldFlushAfterPacket());
            var header = acks.TakeHeader();
            Assert.AreEqual(16, header.seq);
            Assert.AreEqual(0x7FFFu, header.ackBits);
            Assert.IsFalse(acks.ShouldFlushAfterPacket());
            Assert.IsFalse(acks.ShouldFlushAfterTick());
        }

        [Test]
        public void TimingUsesTheWorstRecentOffsetAndRetainsItThroughSilence()
        {
            var clock = new NTReceiveClock();
            clock.UpdateVouchedTick(10, 16);
            Assert.IsFalse(clock.vouchedValid);
            clock.Sample(100, 90);
            clock.Sample(110, 96);
            clock.UpdateVouchedTick(116, 16);
            Assert.IsTrue(clock.vouchedValid);
            Assert.AreEqual(101, clock.vouchedTick);
            clock.UpdateVouchedTick(150, 16);
            Assert.AreEqual(135, clock.vouchedTick);
            clock.Sample(151, 142);
            clock.UpdateVouchedTick(152, 16);
            Assert.AreEqual(142, clock.vouchedTick);
        }

        [Test]
        public void LocalAndRemoteTickWrapDoNotInvalidateTheOffset()
        {
            var clock = new NTReceiveClock();
            clock.Sample(uint.MaxValue - 2, 65530);
            clock.UpdateVouchedTick(2, 16);
            Assert.IsTrue(clock.vouchedValid);
            Assert.AreEqual(65534, clock.vouchedTick);
            clock.Sample(4, 0);
            clock.UpdateVouchedTick(6, 16);
            Assert.AreEqual(1, clock.vouchedTick);
        }
    }
}
