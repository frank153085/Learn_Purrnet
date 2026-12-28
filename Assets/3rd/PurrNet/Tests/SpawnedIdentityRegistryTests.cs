using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class SpawnedIdentityRegistryTests
    {
        private GameObject _root;
        private SpawnedIdentityRegistry _registry;

        [SetUp]
        public void SetUp()
        {
            _root = new GameObject("Registry tests");
            _root.SetActive(false);
            _registry = new SpawnedIdentityRegistry();
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_root);

        private NetworkIdentity Create(NetworkID id)
        {
            var identity = _root.AddComponent<NetworkIdentity>();
            identity.SetID(id);
            return identity;
        }

        [Test]
        public void AllocationKeepsScopeAndOnlyAdvancesPastNewerObservedIds()
        {
            var player = new PlayerID(6, false);
            Assert.AreEqual(new NetworkID(0, player), _registry.Reserve(player, 3));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => _registry.Reserve(player, 0));
            Assert.AreEqual(new NetworkID(3, player), _registry.Reserve(player));
            _registry.Observe(new NetworkID(7));
            _registry.Observe(new NetworkID(2));
            Assert.AreEqual(new NetworkID(8), _registry.Reserve(default));
            _registry.ResetAllocation();
            Assert.AreEqual(new NetworkID(0), _registry.Reserve(default));
        }

        [Test]
        public void DestroyingOneInstanceDoesNotBlockItsReplacementWithTheSameId()
        {
            var id = new NetworkID(10);
            var first = Create(id);
            var replacement = Create(id);
            _registry.Add(id, first);
            Assert.IsTrue(_registry.TryBeginDestroy(id, first));
            Assert.IsFalse(_registry.TryBeginDestroy(id, first));
            _registry.Remove(id, first);
            _registry.Add(id, replacement);
            Assert.IsTrue(_registry.TryBeginDestroy(id, replacement));
            _registry.EndDestroy(first);
            Assert.IsFalse(_registry.TryBeginDestroy(id, replacement));
            _registry.EndDestroy(replacement);
            Assert.IsFalse(_registry.TryBeginDestroy(id, first));
            Assert.IsTrue(_registry.TryBeginDestroy(id, replacement));
            _registry.EndDestroy(replacement);
        }

        [Test]
        public void FailedRegistrationDoesNotRemoveTheOriginalOwner()
        {
            var id = new NetworkID(10);
            var original = Create(id);
            var duplicate = Create(id);
            _registry.Add(id, original);
            Assert.Throws<System.ArgumentException>(() => _registry.Add(id, duplicate));

            Assert.IsFalse(_registry.Rollback(duplicate));
            Assert.IsTrue(_registry.TryGet(id, out var registered));
            Assert.AreSame(original, registered);
            Assert.AreSame(original, _registry.ordered[0]);
            Assert.IsNull(_registry.ordered[1]);

            Assert.IsTrue(_registry.Rollback(original));
            Assert.IsFalse(_registry.Contains(id));
            Assert.IsFalse(_registry.Rollback(original));
        }

        [Test]
        public void CompactionPreservesOrderAndIndicesIncludingDestroyedObjects()
        {
            var identities = new NetworkIdentity[64];
            for (int i = 0; i < identities.Length; i++)
            {
                var id = new NetworkID((ulong)i + 1);
                identities[i] = Create(id);
                _registry.Add(id, identities[i]);
            }

            Object.DestroyImmediate(identities[35]);
            for (int i = 0; i < identities.Length; i += 2)
                _registry.Remove(identities[i].id.Value, identities[i]);

            // Exactly half empty is still below the compaction threshold.
            Assert.AreEqual(64, _registry.ordered.Count);
            _registry.Remove(identities[1].id.Value, identities[1]);
            Assert.AreEqual(31, _registry.ordered.Count);
            for (int i = 0; i < 31; i++)
                Assert.AreSame(identities[2 * i + 3], _registry.ordered[i]);

            _registry.Remove(new NetworkID(36), identities[35]);
            Assert.IsNull(_registry.ordered[16]);
            Assert.IsFalse(_registry.Contains(new NetworkID(36)));
        }
    }
}
