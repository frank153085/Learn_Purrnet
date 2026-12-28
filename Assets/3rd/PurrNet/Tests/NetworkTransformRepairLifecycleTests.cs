using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformRepairLifecycleTests
    {
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;

        private static NTRepairCache Repairs(NetworkTransformModule module) =>
            (NTRepairCache)typeof(NetworkTransformModule).GetField("_repairs", Private).GetValue(module);

        [Test]
        public void ClearingSharedRepairsReturnsEveryArrayOnce()
        {
            var repairs = new NTRepairCache();
            var originals = new HashSet<byte[]>();
            for (ushort i = 1; i <= 2; ++i)
            {
                var entries = new List<NTUnreliableEntry>();
                repairs.Store(entries, i, new byte[] { (byte)i });
                Assert.IsTrue(repairs.TryGet(new NTDeferredAnchor { entries = entries, tick = i }, out var packet));
                Assert.IsTrue(originals.Add(packet.data));
            }
            repairs.Clear();
            repairs.Clear();
            Assert.IsTrue(originals.Remove(repairs.Copy(new byte[1])));
            Assert.IsTrue(originals.Remove(repairs.Copy(new byte[1])));
            Assert.IsEmpty(originals);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PrivateRepairReturnsOnLeaveOrMigrationAndOldAckCannotConfirmTheNewSession(bool migrate)
        {
            var module = new NetworkTransformModule(null, null, null, default, null);
            var id = new PlayerID(75, false);
            var peer = module.GetSendStream(id);
            var cache = Repairs(module);
            var bytes = cache.Copy(new byte[] { 1 });
            var entries = NTSharedEntries.Rent();
            peer.delivery.RecordSlot(8, true, false, entries);
            peer.delivery.DeferAnchor(8, entries, false, null, bytes, 1);
            peer.delivery.Advance();
            peer.delivery.RecordSlot(9, false, false, null);
            ushort oldSeq = peer.delivery.Advance();
            if (migrate)
                module.TransferToNewServer();
            else
                module.ReleaseSendStream(id);

            Assert.AreEqual(0, entries.refs);
            Assert.IsEmpty(peer.delivery.deferredAnchors);
            Assert.AreSame(bytes, cache.Copy(new byte[1]));
            Assert.AreNotSame(bytes, cache.Copy(new byte[1]));
            var next = module.GetSendStream(id);
            next.delivery.RecordSlot(1, false, false, null);
            ushort first = next.delivery.Advance();
            module.ProcessAck(next, oldSeq, 1);
            Assert.IsFalse(next.delivery.hasAckWindow);
            Assert.IsFalse(next.delivery.ring[first].acked);
            module.ProcessAck(next, first, 0);
            Assert.IsTrue(next.delivery.ring[first].acked);
            module.TransferToNewServer();
        }

        [Test]
        public void SilentPeerDropsExpiredPrivateAnchorsAcrossTickWrap()
        {
            var module = new NetworkTransformModule(null, null, null, default, null);
            var id = new PlayerID(8, false);
            var stream = module.GetSendStream(id);
            var cache = Repairs(module);
            var bytes = cache.Copy(new byte[] { 0x71 });
            var entries = NTSharedEntries.Rent();
            const ushort sent = 65532;
            stream.delivery.RecordSlot(sent, true, false, null);
            stream.delivery.DeferAnchor(sent, entries, false, null, bytes, 1);
            stream.delivery.Advance();
            var fanout = typeof(NetworkTransformModule).GetField("_fanout", Private).GetValue(module);
            var process = (Action<PlayerID, NTUnreliableSendStream, PlayerID>)Delegate.CreateDelegate(
                typeof(Action<PlayerID, NTUnreliableSendStream, PlayerID>), fanout, "ProcessGlobalPeerAnchors");
            var tick = typeof(NetworkTransformModule).GetField("_currentTick", Private);
            ushort expiration = unchecked((ushort)(sent + NTUnreliable.MAX_BASELINE_AGE));
            tick.SetValue(module, (ushort)(expiration - 1));
            process(id, stream, PlayerID.Server);
            Assert.AreEqual(1, stream.delivery.deferredAnchors.Count);
            tick.SetValue(module, expiration);
            process(id, stream, PlayerID.Server);
            Assert.IsEmpty(stream.delivery.deferredAnchors);
            Assert.AreEqual(0, entries.refs);
            module.TransferToNewServer();
            Assert.AreSame(bytes, cache.Copy(new byte[1]));
            Assert.AreNotSame(bytes, cache.Copy(new byte[1]));
        }

        [Test]
        public void DisabledFactoryDoesNotKeepTheOldSceneModule()
        {
            var scenes = new ScenesModule(null, null);
            var players = new ScenePlayersModule(null, scenes, null);
            NetworkManager.CallAllRegisters();
            var broadcaster = new PlayersBroadcaster(null, null);
            var factory = new NetworkTransformFactory(scenes, players, broadcaster, null, null);
            var load = (Action<SceneID, bool>)Delegate.CreateDelegate(typeof(Action<SceneID, bool>),
                factory, "OnPreSceneLoaded");
            var scene = new SceneID(13);
            load(scene, false);
            Assert.IsTrue(factory.TryGetModule(scene, out var original));
            factory.Disable(false);
            Assert.IsFalse(factory.TryGetModule(scene, out _));
            load(scene, false);
            Assert.IsTrue(factory.TryGetModule(scene, out var fresh));
            Assert.AreNotSame(original, fresh);
            factory.Disable(false);
        }
    }

    public sealed partial class NetworkLifecycleIntegrationTests
    {
        [UnityTest]
        public IEnumerator NetworkTransformHostObserverCannotStandInForAHiddenRemotePeer()
        {
            yield return StartServer(30);
            var host = Connect(new Connection(93), "host");
            var visible = Connect(new Connection(94), "visible");
            var hidden = Connect(new Connection(95), "hidden");
            // Model the local role while PeerTransport supplies the three server-side connections.
            _manager.InternalRegisterClientModules();
            var local = _manager.GetModule<PlayersManager>(false);
            typeof(PlayersManager).GetProperty(nameof(PlayersManager.localPlayerId)).SetValue(local, host);
            Assert.AreEqual(host, _manager.localPlayer);
            Assert.IsFalse(_manager.keepsHostView);

            var go = new GameObject("Host observer");
            go.SetActive(false);
            _subject = go.AddComponent<NetworkTransform>();
            _subject.enabled = false;
            _subject.adaptiveSync = false;
            _subject.PreparePrefabInfo(Prefab, 0, true, false);
            Spawn(new NetworkID(7915));
            _subject.TryAddObserver(host);
            _subject.TryAddObserver(visible);
            _subject.TryRemoveObserver(hidden);
            CollectionAssert.AreEquivalent(new[] { host, visible }, _subject.observers);

            var module = _subject.registration.server;
            var left = module.GetSendStream(visible);
            var right = module.GetSendStream(hidden);
            var before = right.delivery.nextSeq;
            typeof(TickManager).GetProperty(nameof(TickManager.localTick)).SetValue(_manager.tickModule, 4u);
            go.transform.position = Vector3.right;
            ((Action)Delegate.CreateDelegate(typeof(Action), _subject, "RefreshLatestData"))();
            module.PostFixedUpdate();
            Assert.IsNotEmpty(left.delivery.deferredAnchors);
            Assert.AreEqual(before, right.delivery.nextSeq, "The hidden peer received the shared pose.");
            Assert.IsEmpty(right.delivery.deferredAnchors);
        }

        [UnityTest]
        public IEnumerator NetworkTransformOnlyRepairsThePeerMissingTheSharedAnchor()
        {
            yield return StartServer(30);
            var first = Connect(new Connection(91), "first");
            var second = Connect(new Connection(92), "second");
            var go = new GameObject("Shared anchor");
            go.SetActive(false);
            _subject = go.AddComponent<NetworkTransform>();
            _subject.enabled = false;
            _subject.adaptiveSync = false;
            _subject.PreparePrefabInfo(Prefab, 0, true, false);
            Spawn(new NetworkID(7914));
            _subject.TryAddObserver(first);
            _subject.TryAddObserver(second);
            var module = _subject.registration.server;
            var refresh = (Action)Delegate.CreateDelegate(typeof(Action), _subject, "RefreshLatestData");
            var tick = typeof(TickManager).GetProperty(nameof(TickManager.localTick));

            // Advance the sender deterministically so the second ACK can report exactly one loss.
            void Send(uint at)
            {
                tick.SetValue(_manager.tickModule, at);
                go.transform.position = Vector3.right * at;
                refresh();
                module.PostFixedUpdate();
            }

            Send(4);
            var left = module.GetSendStream(first);
            var right = module.GetSendStream(second);
            foreach (var peer in new[] { left, right })
            {
                Assert.IsTrue(peer.delivery.deferredAnchors[0].patch);
                module.ProcessAck(peer, peer.delivery.deferredAnchors[0].seq, 0);
            }

            Send(5);
            Assert.AreEqual(0, left.slots.overrideCount);
            Assert.AreEqual(0, right.slots.overrideCount);
            Send(8);
            var shared = right.delivery.deferredAnchors[0];
            Assert.IsFalse(shared.patch);
            Assert.AreSame(left.delivery.deferredAnchors[0].entries, shared.entries);
            Assert.AreEqual(8, shared.tick);
            Send(9);
            module.ProcessAck(left, (ushort)(left.delivery.nextSeq - 1), 1);
            module.ProcessAck(right, (ushort)(right.delivery.nextSeq - 1), 0);
            Send(10);
            Assert.IsEmpty(left.delivery.deferredAnchors);
            Assert.AreEqual(1, right.delivery.deferredAnchors.Count);
            var repair = right.delivery.deferredAnchors[0];
            Assert.IsTrue(repair.repaired);
            Assert.AreNotEqual(shared.seq, repair.seq);
            Assert.AreEqual(shared.order, repair.order);
            Assert.AreSame(shared.entries, repair.entries);
            Assert.AreEqual(shared.tick, repair.tick);
            module.ProcessAck(right, repair.seq, 0);

            Assert.IsTrue(_subject.TryRemoveObserver(second));
            module.InvalidateSendBaseline(second, _subject, false);
            var leftNext = left.delivery.nextSeq;
            var rightNext = right.delivery.nextSeq;
            Send(11);
            Assert.IsEmpty(right.delivery.deferredAnchors);
            Assert.AreEqual(leftNext + 1, left.delivery.nextSeq);
            Assert.AreEqual(rightNext, right.delivery.nextSeq);
        }

        [UnityTest]
        public IEnumerator NetworkTransformRepairResumesDeltasAfterMissingAnchor()
        {
            yield return StartServer(30);
            var connection = new Connection(88);
            var owner = Connect(connection);
            var go = new GameObject("Repair baseline");
            go.SetActive(false);
            _subject = go.AddComponent<NetworkTransform>();
            _subject.enabled = false;
            _subject.PreparePrefabInfo(Prefab, 0, true, false);
            _subject.adaptiveSync = false;
            var target = new NetworkID(7913);
            Spawn(target);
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

            void Deliver(ushort tick, ushort seq, BitPacker body, bool repair = false)
            {
                using var packet = BitPackerPool.Get();
                Packer<int>.Write(packet, 1);
                DeltaPacker<PackedInt>.Write(packet, default, body.positionInBits);
                DeltaPacker<NetworkID>.Write(packet, default, target);
                packet.WriteBitsFrom(body, 0, body.positionInBits);
                receive(PlayerID.Server, new NetworkTransformUnreliableDelta(_scene, seq, tick, packet)
                    { repair = repair }, false);
            }

            try
            {
                using var initial = BitPackerPool.Get();
                using var anchor = BitPackerPool.Get();
                using var delta = BitPackerPool.Get();
                Capture(7, 9);
                initial.WriteBit(true);
                Packer<byte>.Write(initial, 40);
                _subject.WriteAbsoluteState(initial);
                var baseline = Capture(8, 12);
                anchor.WriteBit(true);
                Packer<byte>.Write(anchor, 40);
                _subject.WriteAbsoluteState(anchor);
                Capture(9, 21);
                delta.WriteBit(false);
                delta.WriteBit(false);
                delta.WriteBits(0, NTUnreliable.DISTANCE_BITS);
                _subject.WriteDeltaState(delta, baseline, NTUnreliable.GetDeltaPrediction(baseline, default, 1));
                _subject.GiveOwnership(owner, propagateToChildren: false);
                Deliver(7, 1, initial);
                Deliver(9, 3, delta);
                Assert.AreEqual(9, stream.pendingNacks[target]);
                Assert.IsFalse(_subject.unreliableRecvHistory.TryGet(9, out _, out _, out _));
                stream.pendingNacks.Clear();
                Deliver(8, 4, anchor, true);
                Assert.IsTrue(_subject.unreliableRecvHistory.TryGet(8, out _, out _, out _));
                Deliver(9, 5, delta);
                Assert.IsEmpty(stream.pendingNacks);
                Assert.IsTrue(_subject.unreliableRecvHistory.TryGet(9, out _, out _, out var gen));
                Assert.AreEqual(40, gen);
                Assert.AreEqual(21, _subject.latestReadPosition.x, 0.01f);
            }
            finally
            {
                module.TransferToNewServer();
                _transport.Drop(connection);
            }
        }
    }
}
