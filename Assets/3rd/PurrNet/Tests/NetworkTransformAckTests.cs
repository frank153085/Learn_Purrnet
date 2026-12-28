using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformAckTests
    {
        private NetworkTransformModule _module;
        private NetworkTransform _nt;

        [SetUp]
        public void SetUp()
        {
            _module = new NetworkTransformModule(null, null, null, default, null);
            var go = new GameObject("ACK");
            go.SetActive(false);
            _nt = go.AddComponent<NetworkTransform>();
            _nt.SetID(new NetworkID(17));
        }

        [TearDown]
        public void TearDown()
        {
            _module.Unregister(_nt);
            _module.TransferToNewServer();
            Object.DestroyImmediate(_nt.gameObject);
        }

        private NTUnreliableSendStream Peer(ulong id)
        {
            var stream = _module.GetSendStream(new PlayerID(id, false));
            stream.pendingInitialized = true;
            NetworkTransformModule.AddPending(stream, _nt);
            return stream;
        }

        private (ushort seq, NTSharedEntries entries) Queue(NTUnreliableSendStream stream, ushort tick,
            bool anchor = false, bool patch = false, uint? epoch = null)
        {
            var entries = NTSharedEntries.Rent();
            entries.hasAbsolute = true;
            entries.Add(new NTUnreliableEntry
            {
                nid = _nt.registration.id, transform = _nt, life = _nt.registration.life, tick = tick,
                genEpoch = epoch ?? _nt.sendGenEpoch, revision = _nt.capturedRevision
            });
            stream.delivery.RecordSlot(tick, anchor, patch, entries);
            if (anchor && stream.asServer)
                stream.delivery.DeferAnchor(tick, entries, patch, null, null, 0);
            return (stream.delivery.Advance(), entries);
        }

        [Test]
        public void AckMaskAdoptsNewestFirstAcrossWrapAndIgnoresDuplicates()
        {
            _module.Register(_nt);
            var peer = Peer(1);
            peer.slots.TrackPrevious();
            for (int i = 1; i < ushort.MaxValue; i++)
                peer.delivery.Advance();
            var last = Queue(peer, ushort.MaxValue, anchor: true);
            var first = Queue(peer, 0, anchor: true);
            Assert.AreEqual(ushort.MaxValue, last.seq);
            Assert.AreEqual(0, first.seq);

            _module.ProcessAck(peer, first.seq, 1);
            Assert.IsTrue(peer.slots.baselines[0].has);
            Assert.AreEqual(0, peer.slots.baselines[0].tick);
            Assert.AreEqual(65536u, peer.slots.baselines[0].order);
            Assert.IsFalse(peer.slots.prevBaselines[0].has);
            Assert.IsEmpty(peer.pending);
            Assert.IsFalse(peer.slots.pendingByIndex[0]);
            Assert.IsFalse(peer.slots.ackCompleted[0]);
            Assert.AreEqual(0, last.entries.refs);
            Assert.AreEqual(0, first.entries.refs);

            NetworkTransformModule.AddPending(peer, _nt);
            _module.ProcessAck(peer, first.seq, 1);
            _module.ProcessAck(peer, last.seq, 0);
            Assert.IsTrue(peer.slots.pendingByIndex[0]);
            Assert.AreEqual(1, peer.pending.Count);
            Assert.AreEqual(65536u, peer.slots.baselines[0].order);
        }

        [Test]
        public void FloorBlocksResurrectionAndOverrideControlsCompletion()
        {
            _module.Register(_nt);
            var peer = Peer(1);
            uint epoch = _nt.sendGenEpoch + 1;
            peer.generationOverrides[_nt.registration.id] = new NTUnreliableGeneration { epoch = epoch };
            peer.slots.baselines[0].hasFloor = true;
            peer.slots.baselines[0].floorTick = 12;

            _module.ProcessAck(peer, Queue(peer, 12, epoch: epoch).seq, 0);
            Assert.IsFalse(peer.slots.baselines[0].has);
            Assert.IsTrue(peer.slots.baselines[0].hasFloor);

            _module.ProcessAck(peer, Queue(peer, 13).seq, 0);
            Assert.IsTrue(peer.slots.baselines[0].has);
            Assert.IsFalse(peer.slots.baselines[0].hasFloor);
            Assert.IsTrue(peer.slots.pendingByIndex[0]);

            _module.ProcessAck(peer, Queue(peer, 14, anchor: true, epoch: epoch).seq, 0);
            Assert.AreEqual(epoch, peer.slots.baselines[0].genEpoch);
            Assert.IsEmpty(peer.pending);
        }

        [Test]
        public void PatchAckOnlyAdoptsTheReceivingPeersAbsoluteBaseline()
        {
            _module.PromoteToServerModule();
            _module.Register(_nt);
            var left = Peer(1);
            var right = Peer(2);
            var packet = Queue(right, 9, patch: true);

            _module.ProcessAck(right, packet.seq, 0);
            Assert.IsTrue(right.slots.baselines[0].has);
            Assert.IsEmpty(right.pending);
            Assert.IsFalse(left.slots.baselines[0].has);
            Assert.IsTrue(left.slots.pendingByIndex[0]);
            Assert.IsFalse(left.delivery.hasAckWindow);
            Assert.AreEqual(0, packet.entries.refs);
        }

        [Test]
        public void ServerAckRetainsTheDeferredReferenceUntilAdoption()
        {
            _module.PromoteToServerModule();
            _module.Register(_nt);
            var peer = Peer(1);
            var packet = Queue(peer, ushort.MaxValue, anchor: true);

            _module.ProcessAck(peer, packet.seq, 0);
            _module.ProcessAck(peer, packet.seq, 0);
            Assert.AreEqual(1, packet.entries.refs);
            Assert.AreEqual(NTAnchorDecision.Acked, peer.delivery.Decide(packet.seq));
            Assert.AreEqual(1, peer.delivery.deferredAnchors.Count);
            Assert.IsFalse(peer.slots.baselines[0].has);
            Assert.IsTrue(peer.slots.pendingByIndex[0]);
            Assert.AreEqual(1f, peer.delivery.anchorAckLag);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LatePatchAckOnlyCompletesTheMatchingOptimisticBaseline(bool matches)
        {
            _module.PromoteToServerModule();
            _module.Register(_nt);
            var peer = Peer(1);
            var packet = Queue(peer, ushort.MaxValue, anchor: true, patch: true);
            var fanout = typeof(NetworkTransformModule).GetField("_fanout",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(_module);
            var process = (System.Action<PlayerID, NTUnreliableSendStream, PlayerID>)System.Delegate.CreateDelegate(
                typeof(System.Action<PlayerID, NTUnreliableSendStream, PlayerID>), fanout, "ProcessGlobalPeerAnchors");
            process(new PlayerID(1, false), peer, PlayerID.Server);
            Assert.IsTrue(peer.delivery.ring[packet.seq].optimistic);
            Assert.IsEmpty(peer.delivery.deferredAnchors);
            peer.slots.baselines[0] = new NTBaselineSlot
            {
                has = true, tick = matches ? ushort.MaxValue : (ushort)0, revision = _nt.capturedRevision
            };
            Assert.AreEqual(1, packet.entries.refs);

            _module.ProcessAck(peer, packet.seq, 0);
            Assert.AreEqual(0, packet.entries.refs);
            Assert.AreEqual(!matches, peer.slots.pendingByIndex[0]);
            Assert.AreEqual(matches ? 0 : 1, peer.pending.Count);
        }
    }
}
