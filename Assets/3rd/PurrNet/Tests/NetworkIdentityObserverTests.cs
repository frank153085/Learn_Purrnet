using NUnit.Framework;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class NetworkIdentityObserverTests
    {
        private static readonly PlayerID A = new(1, false);
        private static readonly PlayerID B = new(2, false);
        private static readonly PlayerID C = new(3, false);
        private NetworkIdentity _identity;

        [SetUp]
        public void SetUp()
        {
            var go = new GameObject("Observer test");
            go.SetActive(false);
            _identity = go.AddComponent<NetworkIdentity>();
        }

        [TearDown]
        public void TearDown()
        {
            if (!_identity)
                return;
            _identity.ClearObservers();
            Object.DestroyImmediate(_identity.gameObject);
        }

        [Test]
        public void MembershipOwnsOrderingAndVersionAcrossAPendingTransition()
        {
            var observers = new IdentityObservers(1);
            var active = observers.active;
            Assert.IsTrue(observers.TryActivate(A, false, 4));
            Assert.IsTrue(observers.TryActivate(B, false, 0));
            Assert.IsFalse(observers.TryActivate(B, false, 0));
            Assert.IsTrue(observers.TryDeactivate(A, true));
            Assert.IsTrue(observers.ContainsOrPending(A));
            Assert.IsFalse(observers.Contains(A));
            Assert.IsFalse(observers.TryActivate(A, false, 0));
            Assert.IsTrue(observers.TryActivate(A, true, 0));
            Assert.IsFalse(observers.TryActivate(A, true, 0));
            Assert.IsNull(observers.pending);
            CollectionAssert.AreEqual(new[] { B, A }, active);
            Assert.AreEqual(4, observers.version);
        }

        [Test]
        public void WaitingForAssetsLeavesBothActiveAndPendingRelationshipsUntouched()
        {
            Assert.AreEqual(1, Modules.VisilityV2.ApplyAdmission(A, _identity, Modules.VisilityV2.Admission.Allow));
            _identity.TryAddObserver(B);
            _identity.TryMoveObserverToPending(B);
            int version = _identity.observersVersion;
            foreach (var player in new[] { A, B, C })
                Assert.AreEqual(0, Modules.VisilityV2.ApplyAdmission(player, _identity, Modules.VisilityV2.Admission.Wait));
            Assert.AreEqual(version, _identity.observersVersion);
            CollectionAssert.AreEqual(new[] { A }, _identity.observers);
            CollectionAssert.AreEqual(new[] { B }, _identity.pendingObservers);
            Assert.AreEqual(-1, Modules.VisilityV2.ApplyAdmission(B, _identity, Modules.VisilityV2.Admission.Remove));
            Assert.IsFalse(_identity.hasPendingObservers);
        }

        [Test]
        public void PendingPlayerIsExcludedFromSendsAndPromotedAtTheEnd()
        {
            var active = _identity.observers;
            Assert.IsTrue(_identity.TryAddObserver(A));
            Assert.IsTrue(_identity.TryAddObserver(B));
            Assert.IsTrue(_identity.TryAddObserver(C));
            Assert.IsFalse(_identity.TryAddObserver(new PlayerID(2, true)));
            Assert.AreEqual(3, _identity.observersVersion);

            Assert.IsTrue(_identity.TryMoveObserverToPending(B));
            Assert.IsFalse(_identity.TryMoveObserverToPending(B));
            Assert.IsFalse(_identity.IsObserver(B));
            Assert.IsTrue(_identity.IsObserverOrPending(B));
            Assert.IsFalse(_identity.TryAddObserver(B));
            CollectionAssert.AreEqual(new[] { A, C }, active);
            CollectionAssert.AreEqual(new[] { B }, _identity.pendingObservers);
            Assert.AreEqual(4, _identity.observersVersion);

            Assert.IsTrue(_identity.TryPromotePendingObserver(B));
            Assert.IsFalse(_identity.TryPromotePendingObserver(B));
            Assert.IsTrue(_identity.IsObserver(B));
            Assert.IsFalse(_identity.pendingObserverStorageAllocated);
            CollectionAssert.AreEqual(new[] { A, C, B }, active);
            Assert.AreEqual(5, _identity.observersVersion);
        }

        [Test]
        public void RemovingPendingPlayersReleasesTheLastLeaseWithoutAdvancingVersion()
        {
            Assert.IsFalse(_identity.pendingObserverStorageAllocated);
            _identity.TryAddObserver(A);
            _identity.TryAddObserver(B);
            _identity.TryMoveObserverToPending(A);
            _identity.TryMoveObserverToPending(B);
            var version = _identity.observersVersion;
            var pending = _identity.pendingObservers;

            Assert.IsTrue(_identity.TryRemoveObserver(A));
            Assert.IsFalse(_identity.TryRemovePendingObserver(A));
            Assert.IsTrue(_identity.hasPendingObservers);
            Assert.AreSame(pending, _identity.pendingObservers);
            CollectionAssert.AreEqual(new[] { B }, pending);

            Assert.IsTrue(_identity.TryRemovePendingObserver(B));
            Assert.IsFalse(_identity.TryRemoveObserver(B));
            Assert.IsFalse(_identity.pendingObserverStorageAllocated);
            Assert.IsFalse(_identity.hasPendingObservers);
            Assert.IsFalse(_identity.IsObserverOrPending(B));
            Assert.AreEqual(version, _identity.observersVersion);
        }

        [Test]
        public void ClearingAllObserversAlwaysAdvancesVersionAndKeepsSiblingMutes()
        {
            _identity.TryAddObserver(A);
            _identity.TryAddObserver(B);
            _identity.TryMoveObserverToPending(A);
            _identity.SetMutedObserver(B, true);
            _identity.SetMutedObserver(B, true);
            var version = _identity.observersVersion;

            _identity.ClearObservers();
            Assert.IsEmpty(_identity.observers);
            Assert.IsFalse(_identity.IsObserver(B));
            Assert.IsFalse(_identity.IsObserverOrPending(A));
            Assert.IsFalse(_identity.pendingObserverStorageAllocated);
            Assert.IsTrue(_identity.TryRemoveMutedObserver(B));
            Assert.IsFalse(_identity.TryRemoveMutedObserver(B));

            _identity.ClearObservers();
            Assert.AreEqual(version + 2, _identity.observersVersion);
        }

        [Test]
        public void PoolResetRemovesMutesAndPreservesExistingCollectionViews()
        {
            var whitelist = _identity.whitelist;
            var blacklist = _identity.blacklist;
            _identity.SetMutedObserver(A, true);
            _identity.SetMutedObserver(B, true);
            _identity.SetMutedObserver(B, false);
            Assert.IsFalse(_identity.TryRemoveMutedObserver(B));

            _identity.ResetIdentity();
            Assert.IsFalse(_identity.TryRemoveMutedObserver(A));
            Assert.AreSame(whitelist, _identity.whitelist);
            Assert.AreSame(blacklist, _identity.blacklist);
        }

        [Test]
        public void VisibilityOverridesChangeOnlyTheAffectedSiblingUntilTheLastObserverLeaves()
        {
            var go = _identity.gameObject;
            var sibling = go.AddComponent<NetworkIdentity>();
            var visibility = new Modules.VisilityV2(go.AddComponent<NetworkManager>());
            var allow = (Collections.PurrHashSet<PlayerID>)_identity.whitelist;
            var deny = (Collections.PurrHashSet<PlayerID>)_identity.blacklist;
            var events = new System.Collections.Generic.List<string>();
            visibility.visibilityChanged += (_, _, visible) => events.Add(visible ? "show" : "hide");
            visibility.observerChanged += (_, member, added) =>
            {
                Assert.AreSame(_identity, member);
                events.Add(added ? "add" : "remove");
            };

            deny.Add(A);
            allow.Add(A);
            visibility.RefreshVisibilityForGameObject(A, _identity);
            Assert.IsTrue(_identity.IsObserver(A));
            Assert.IsTrue(sibling.IsObserver(A));
            allow.Remove(A);
            visibility.RefreshVisibilityForGameObject(A, _identity);
            visibility.RefreshVisibilityForGameObject(A, _identity);
            Assert.IsFalse(_identity.IsObserver(A));
            allow.Add(A);
            visibility.RefreshVisibilityForGameObject(A, _identity);
            allow.Remove(A);
            ((Collections.PurrHashSet<PlayerID>)sibling.blacklist).Add(A);
            visibility.RefreshVisibilityForGameObject(A, _identity);
            CollectionAssert.AreEqual(new[] { "show", "remove", "add", "hide" }, events);
        }

        [Test]
        public void VisibilityOverridesAreIndependentOfMembership()
        {
            var observers = new IdentityObservers(4);
            observers.whitelist.Add(A);
            observers.blacklist.Add(A);
            observers.SetMuted(B, true);
            observers.Clear();
            Assert.IsTrue(observers.whitelist.Contains(A));
            Assert.IsTrue(observers.blacklist.Contains(A));

            observers.ResetOverrides();
            Assert.IsEmpty(observers.whitelist);
            Assert.IsEmpty(observers.blacklist);
            Assert.IsFalse(observers.TryRemoveMuted(B));
            Assert.AreEqual(1, observers.version);
        }

        [Test]
        public void DestroyReleasesPendingStorageWithoutAnExplicitClear()
        {
            _identity.gameObject.SetActive(true);
            _identity.TryAddObserver(A);
            _identity.TryMoveObserverToPending(A);
            Assert.IsTrue(_identity.pendingObserverStorageAllocated);

            Object.DestroyImmediate(_identity.gameObject);

            Assert.IsFalse(_identity.pendingObserverStorageAllocated);
        }
    }
}
