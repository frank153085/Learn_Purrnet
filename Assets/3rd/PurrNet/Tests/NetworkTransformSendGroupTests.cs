using NUnit.Framework;
using PurrNet.Modules;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformSendGroupTests
    {
        private NetworkTransformModule _module;

        [SetUp]
        public void SetUp() => _module = new NetworkTransformModule(null, null, null, default, null);

        [TearDown]
        public void TearDown() => _module.TransferToNewServer();

        private NTUnreliableSendStream Peer(ulong id, NTUnreliableSendStream leader = null)
        {
            var peer = _module.GetSendStream(new PlayerID(id, false));
            peer.pendingInitialized = true;
            peer.tickShareable = true;
            if (leader != null)
            {
                peer.tickOrigin = leader;
                _module.sendGroups.TryFollow(peer);
                Assert.AreSame(leader, peer.leader);
            }

            return peer;
        }

        [Test]
        public void RemovingLeaderTransfersOneBaselineAndPreservesSuccessorOrder()
        {
            var leader = Peer(1);
            var heir = Peer(2, leader);
            var second = Peer(3, leader);
            var third = Peer(4, leader);
            leader.slots.EnsureCapacity(1);
            leader.slots.baselines[0].hasFloor = true;
            leader.slots.baselines[0].floorTick = 23;
            var write = NTLastAdaptiveWrite.Rent();
            write.tick = 27;
            leader.slots.SetAdaptiveAt(0, write);

            _module.sendGroups.Release(new PlayerID(1, false));

            Assert.AreEqual(0, leader.followers.Count);
            Assert.IsNull(heir.leader);
            Assert.AreEqual(2, heir.followers.Count);
            Assert.AreSame(third, heir.followers[0]);
            Assert.AreSame(second, heir.followers[1]);
            Assert.AreSame(heir, third.leader);
            Assert.AreSame(heir, second.leader);
            Assert.IsTrue(heir.slots.baselines[0].hasFloor);
            Assert.AreEqual(23, heir.slots.baselines[0].floorTick);
            Assert.AreSame(write, heir.slots.adaptiveByIndex[0]);
            Assert.AreEqual(27, write.tick);
            Assert.AreEqual(1, write.refs);
            Assert.IsFalse(_module.sendGroups.TryGetValue(new PlayerID(1, false), out _));
            Assert.AreNotSame(leader, Peer(1));
        }

        [Test]
        public void SplittingPeerClearsStaleSlotsAndKeepsItsOwnAckWindow()
        {
            var leader = Peer(1);
            var peer = Peer(2, leader);
            leader.slots.EnsureCapacity(1);
            leader.slots.pendingByIndex[0] = true;
            var shared = NTLastAdaptiveWrite.Rent();
            leader.slots.SetAdaptiveAt(0, shared);
            int extra = leader.slots.baselines.Length;
            peer.slots.EnsureCapacity(extra + 1);
            peer.slots.pendingByIndex[extra] = true;
            peer.slots.baselines[extra].hasFloor = true;
            var stale = NTLastAdaptiveWrite.Rent();
            peer.slots.SetAdaptiveAt(extra, stale);
            peer.delivery.ObserveAck(5, 1);

            _module.sendGroups.Detach(peer);

            Assert.IsNull(peer.leader);
            Assert.AreEqual(0, leader.followers.Count);
            Assert.IsTrue(peer.slots.pendingByIndex[0]);
            Assert.IsFalse(peer.slots.pendingByIndex[extra]);
            Assert.IsFalse(peer.slots.baselines[extra].hasFloor);
            Assert.IsNull(peer.slots.adaptiveByIndex[extra]);
            Assert.AreEqual(0, stale.refs);
            Assert.AreSame(shared, peer.slots.adaptiveByIndex[0]);
            Assert.AreEqual(2, shared.refs);
            Assert.IsTrue(peer.delivery.hasAckWindow);
            Assert.IsFalse(leader.delivery.hasAckWindow);
            Assert.AreEqual(32, peer.followRetryTick);
        }

        [Test]
        public void OnlyFollowersWithDifferentVisibilityGetTheirOwnBaseline()
        {
            var leader = Peer(1);
            var visible = Peer(2, leader);
            var hidden = Peer(3, leader);
            var go = new UnityEngine.GameObject("Visibility split");
            go.SetActive(false);
            var nt = go.AddComponent<NetworkTransform>();
            try
            {
                nt.SetID(new NetworkID(7));
                nt.SetIsSpawned(true, false);
                Assert.IsTrue(nt.TryAddObserver(new PlayerID(1, false)));
                Assert.IsTrue(nt.TryAddObserver(new PlayerID(2, false)));

                _module.sendGroups.SplitDivergingFollowers(nt, PlayerID.Server);

                Assert.AreSame(leader, visible.leader);
                Assert.IsNull(hidden.leader);
                Assert.AreEqual(1, leader.followers.Count);
                Assert.AreSame(visible, leader.followers[0]);
            }
            finally
            {
                nt.SetIsSpawned(false, false);
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void MismatchedStateDelaysRetryAndFollowingTwiceNeverDuplicatesMembership()
        {
            var leader = Peer(1);
            var peer = Peer(2);
            peer.tickOrigin = leader;
            peer.slots.EnsureCapacity(1);
            peer.slots.pendingByIndex[0] = true;
            _module.sendGroups.TryFollow(peer);
            Assert.IsNull(peer.leader);
            Assert.AreEqual(32, peer.followRetryTick);

            peer.slots.pendingByIndex[0] = false;
            _module.sendGroups.TryFollow(peer);
            Assert.IsNull(peer.leader);
            peer.followRetryTick = 0;
            _module.sendGroups.TryFollow(peer);
            _module.sendGroups.TryFollow(peer);
            Assert.AreSame(leader, peer.leader);
            Assert.AreEqual(1, leader.followers.Count);

            _module.sendGroups.Release(new PlayerID(2, false));
            Assert.IsNull(peer.leader);
            Assert.AreEqual(0, leader.followers.Count);
            Assert.AreEqual(1, _module.sendGroups.Count);
        }

        [Test]
        public void PromotionDropsBothIndexesAndReleasesAdaptiveReferences()
        {
            var first = Peer(1);
            Peer(2, first);
            first.slots.EnsureCapacity(1);
            var write = NTLastAdaptiveWrite.Rent();
            first.slots.SetAdaptiveAt(0, write);
            _module.sendGroups.DetachAll();
            Assert.AreEqual(2, write.refs);

            _module.PromoteToServerModule();

            Assert.AreEqual(0, _module.sendGroups.Count);
            Assert.AreEqual(0, write.refs);
            var fresh = Peer(1);
            Assert.AreNotSame(first, fresh);
            Assert.IsTrue(fresh.asServer);
            Assert.IsFalse(fresh.delivery.hasAckWindow);
            Assert.AreEqual(1, fresh.delivery.nextSeq);
        }
    }
}
