using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Pooling;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class HierarchyObserverEventBatchTests
    {
        private readonly List<string> _events = new();
        private GameObject _root;
        private NetworkIdentity _a, _b;
        private ObserverEventBatch _batch;

        [SetUp]
        public void SetUp()
        {
            _events.Clear();
            _root = new GameObject("Observer event tests");
            _root.SetActive(false);
            _a = CreateIdentity("A");
            _b = CreateIdentity("B");
            _batch = new ObserverEventBatch((player, _) => _events.Add($"late{player.id.value}"));
        }

        private NetworkIdentity CreateIdentity(string label)
        {
            var identity = _root.AddComponent<NetworkIdentity>();
            identity.SetIsSpawned(true, true);
            identity.onObserverAdded += player => _events.Add($"{label}{player.id.value}");
            return identity;
        }

        [TearDown]
        public void TearDown()
        {
            _a.SetIsSpawned(false, true);
            _b.SetIsSpawned(false, true);
            Object.DestroyImmediate(_root);
        }

        [Test]
        public void ReadmissionInsideAddedCallbackQueuesOnlyTheNewRelationship()
        {
            var first = new PlayerID(1, false);
            var replacement = false;
            _batch = new ObserverEventBatch((_, _) => _events.Add("late"), (player, nid) =>
            {
                _events.Add("admit");
                if (replacement) return;
                replacement = true;
                _batch.Remove(player, nid);
                _batch.Add(player, nid, false);
            });
            _batch.Add(first, _a, true);
            CollectionAssert.AreEqual(new[] { "admit", "admit" }, _events);
            _batch.Flush();
            CollectionAssert.AreEqual(new[] { "admit", "admit", "A1", "late" }, _events);
        }

        [Test]
        public void GroupsByIdentityAndSpawnerInFirstSeenOrder()
        {
            _batch.Add(new PlayerID(1, false), _a, false);
            _batch.Add(new PlayerID(2, false), _b, false);
            _batch.Add(new PlayerID(3, false), _a, false);
            _batch.Add(new PlayerID(4, false), _a, true);
            _batch.Add(new PlayerID(5, false), _a, true);
            _batch.Flush();
            _batch.Flush();

            CollectionAssert.AreEqual(new[]
            {
                "A1", "A3", "late1", "late3", "B2", "late2", "A4", "A5", "late4", "late5"
            }, _events);
        }

        [Test]
        public void DrainForDispatchesIndividuallyAndLeavesUnrelatedEventsQueued()
        {
            var removed = new PlayerID(3, false);
            _batch.Add(new PlayerID(1, false), _a, true);
            _batch.Add(new PlayerID(2, false), _b, false);
            _batch.Add(removed, _a, false);
            _batch.Add(removed, _a, true);
            _batch.Add(new PlayerID(4, false), _a, true);
            _batch.Remove(removed, _a);

            using var selected = DisposableList<NetworkIdentity>.Create();
            selected.Add(_a);
            _batch.DrainFor(selected);
            CollectionAssert.AreEqual(new[] { "A1", "late1", "A4", "late4" }, _events);

            _events.Clear();
            _batch.Flush();
            CollectionAssert.AreEqual(new[] { "B2", "late2" }, _events);
        }

        [Test]
        public void DrainDuringRemovalKeepsOtherObserversAndDefersTheNewRegistration()
        {
            var first = new PlayerID(1, false);
            var next = new PlayerID(2, false);
            bool removed = false;
            _a.onObserverAdded += player =>
            {
                if (removed || player != first) return;
                removed = true;
                _batch.Remove(player, _a);
                _batch.Add(player, _a, false);
            };
            _batch.Add(first, _a, false);
            _batch.Add(next, _a, false);
            using var selected = DisposableList<NetworkIdentity>.Create();
            selected.Add(_a);
            _batch.DrainFor(selected);
            CollectionAssert.AreEqual(new[] { "A1", "A2", "late2" }, _events);
            _events.Clear();
            _batch.Flush();
            CollectionAssert.AreEqual(new[] { "A1", "late1" }, _events);
        }

        [Test]
        public void RemovalDuringGroupedNotificationSuppressesCancelledPlayersAndReusedIdentities()
        {
            var first = new PlayerID(1, false);
            var other = new PlayerID(2, false);
            _a.onObserverAdded += _ =>
            {
                _batch.Remove(other, _a);
                _batch.Remove(_b);
                _b.SetIsSpawned(false, true);
                _b.SetIsSpawned(true, true);
                _batch.Add(other, _b, false);
                _batch.Flush();
            };
            _batch.Add(first, _a, false);
            _batch.Add(other, _a, false);
            _batch.Add(first, _b, false);
            _batch.Flush();
            CollectionAssert.AreEqual(new[] { "A1", "late1" }, _events);
            _events.Clear();
            _batch.Flush();
            CollectionAssert.AreEqual(new[] { "B2", "late2" }, _events);
        }

        [Test]
        public void LateObserverExceptionDoesNotReplayOrDropTheNextGroup()
        {
            _batch = new ObserverEventBatch((player, _) =>
            {
                if (player.id.value == 1) throw new System.InvalidOperationException("late observer");
                _events.Add($"late{player.id.value}");
            });
            _batch.Add(new PlayerID(1, false), _a, false);
            _batch.Add(new PlayerID(2, false), _b, false);
            UnityEngine.TestTools.LogAssert.Expect(LogType.Exception,
                new System.Text.RegularExpressions.Regex("InvalidOperationException: late observer"));
            _batch.Flush();
            _batch.Flush();
            CollectionAssert.AreEqual(new[] { "A1", "B2", "late2" }, _events);
        }

        [Test]
        public void RollbackAndDespawnSuppressCallbacksWhileNewEventsWaitForNextFlush()
        {
            _batch.Add(new PlayerID(1, false), _a, false);
            _batch.Add(new PlayerID(2, false), _b, false);
            _batch.Remove(_a);
            _b.SetIsSpawned(false, true);
            _batch.Flush();
            Assert.IsEmpty(_events);

            _b.SetIsSpawned(true, true);
            _a.onObserverAdded += _ => _batch.Add(new PlayerID(4, false), _b, false);
            _batch.Add(new PlayerID(3, false), _a, false);
            _batch.Flush();
            CollectionAssert.AreEqual(new[] { "A3", "late3" }, _events);
            _batch.Flush();
            CollectionAssert.AreEqual(new[] { "A3", "late3", "B4", "late4" }, _events);
        }
    }
}
