using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Pooling;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class HierarchyAsyncSpawnCoordinatorTests
    {
        private static readonly SceneID Scene = new(2);
        private static readonly NetworkID Root = new(7);
        private static readonly NetworkID Child = new(8);
        private static readonly NetworkID Parent = new(9);

        private sealed class Host : IAsyncSpawnHost
        {
            public bool isServer { get; set; }
            public bool isActive { get; set; } = true;
            public readonly SpawnedIdentityRegistry registry = new();
            public readonly List<AsyncSpawnReadyPacket> replies = new();
            public readonly List<int[]> paths = new();
            public GameObject prefab;
            public GameObject instance;
            public bool parentRequested;
            public SpawnPacket completed;
            public bool flush;
            public NetworkID? firstIdentity;

            public bool TryGetIdentity(NetworkID id, out NetworkIdentity identity)
            {
                if (id == Parent)
                    parentRequested = true;
                return registry.TryGet(id, out identity);
            }

            public bool TryGetPrefabData(PrefabID id, out PrefabData data)
            {
                data = new PrefabData { prefab = prefab, prefabId = id };
                return prefab;
            }

            public void SendReady(AsyncSpawnReadyPacket packet) => replies.Add(packet);

            public void ApplyParent(NetworkIdentity identity, NetworkIdentity parent, int[] path) => paths.Add(path);

            public GameObject FinalizeInstance(GameObject result, GameObjectPrototype prototype, bool shouldActivate)
            {
                instance = result;
                return result;
            }

            public bool CompleteInstance(SpawnPacket packet, bool flushData, GameObject result,
                DisposableList<NetworkIdentity> identities)
            {
                completed = packet;
                flush = flushData;
                firstIdentity = identities[0].id;
                registry.Add(firstIdentity.Value, identities[0]);
                identities.Dispose();
                return true;
            }
        }

        private Host _host;
        private AsyncSpawnCoordinator _coordinator;
        private PendingSpawnQueue _pending;
        private NetworkIdentity _identity;
        private float _originalHold;

        [SetUp]
        public void SetUp()
        {
            _originalHold = HierarchyV2.debugHoldAsyncSpawnReadySeconds;
            HierarchyV2.debugHoldAsyncSpawnReadySeconds = 0;
            _host = new Host();
            _pending = new PendingSpawnQueue((_, _, _, _) => Assert.Fail("Stale Finish"), null);
            _coordinator = new AsyncSpawnCoordinator(_host, Scene, _host.registry, _pending);
            var go = new GameObject("Async spawn tests");
            go.SetActive(false);
            _identity = go.AddComponent<NetworkIdentity>();
            _identity.SetID(Root);
        }

        [TearDown]
        public void TearDown()
        {
            HierarchyV2.debugHoldAsyncSpawnReadySeconds = _originalHold;
            _coordinator.Clear();
            _identity.SetIsSpawned(false, true);
            Object.DestroyImmediate(_identity.gameObject);
            if (_host.instance)
                Object.DestroyImmediate(_host.instance);
            if (_host.prefab)
                Object.DestroyImmediate(_host.prefab);
        }

        private static SpawnPacket Packet(NetworkID root, NetworkID? parent = null, int childCount = 0)
        {
            var pieces = DisposableList<GameObjectFrameworkPiece>.Create();
            var local = new LocalTransform(Vector3.zero, Quaternion.identity, Vector3.one);
            pieces.Add(new GameObjectFrameworkPiece(local, new PrefabPieceID(17, 0), root, childCount, false, null));
            return new SpawnPacket
            {
                sceneId = Scene,
                packetIdx = new SpawnID(root.id, default, default),
                prototype = new GameObjectPrototype { framework = pieces, parentID = parent },
                isAsync = true
            };
        }

        private static void RequireAsyncInstantiation()
        {
            // The runtime assembly's Unity version defines do not propagate to test assemblies.
            if (!Array.Exists(typeof(UnityProxy).GetMethods(),
                    method => method.Name == "InstantiateAsyncDirectly" && method.IsGenericMethod))
                Assert.Ignore("This Unity version does not support InstantiateAsync.");
        }

        private void PreparePrefab()
        {
            RequireAsyncInstantiation();
            _host.prefab = new GameObject("Remote prefab");
            _host.prefab.SetActive(false);
            _host.prefab.AddComponent<NetworkIdentity>();
            NetworkManager.SetupPrefabInfo(_host.prefab, new PrefabID(17), false);
        }

        private void AssertNoBufferedFinish(SpawnID id)
        {
            using var identities = DisposableList<NetworkIdentity>.Create();
            var ticket = _pending.Stage(id, identities);
            Assert.AreNotEqual(0ul, ticket);
            _pending.ReplayFinish(id, ticket);
            Assert.IsTrue(_pending.Contains(id));
            Assert.IsTrue(_pending.TryRollback(id, ticket));
        }

        [Test]
        public void MissingPrefabReleasesReservationsAndDiscardsBufferedFinishAndDespawn()
        {
            RequireAsyncInstantiation();
            using var packet = Packet(Root);
            _pending.ReceiveFinish(packet.packetIdx, default);
            _pending.BufferDespawn(new DespawnPacket { parentId = Root });
            _coordinator.Begin(packet, false);

            Assert.AreEqual(1, _host.replies.Count);
            Assert.AreEqual(packet.packetIdx, _host.replies[0].packetIdx);
            Assert.IsFalse(_host.replies[0].success);
            Assert.IsFalse(_coordinator.TryParkOrphan(_identity.gameObject, new GameObjectPrototype { parentID = Root }));
            Assert.IsFalse(_pending.RemoveBufferedDespawnsFor(Root));
            Assert.IsFalse(_coordinator.TryConsumeDespawn(Root));
            AssertNoBufferedFinish(packet.packetIdx);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void FailedRootConsumesOneDespawnRegardlessOfArrivalOrder(bool despawnFirst)
        {
            using var packet = Packet(Root);
            if (despawnFirst)
                _pending.BufferDespawn(new DespawnPacket { parentId = Root });
            _coordinator.Reject(packet);

            Assert.IsFalse(_pending.RemoveBufferedDespawnsFor(Root));
            Assert.AreEqual(!despawnFirst, _coordinator.TryConsumeDespawn(Root));
            Assert.IsFalse(_coordinator.TryConsumeDespawn(Root));
            Assert.IsFalse(packet.prototype.framework.isDisposed);
            Assert.AreEqual(1, _host.replies.Count);
            Assert.AreEqual(Scene, _host.replies[0].sceneId);
            Assert.AreEqual(packet.packetIdx, _host.replies[0].packetIdx);
            Assert.IsFalse(_host.replies[0].success);
        }

        [Test]
        public void RegistrationAndCleanupForgetFailuresEvenWhenRepliesAreSuppressed()
        {
            using var packet = Packet(Root);
            _host.isServer = true;
            _coordinator.Reject(packet);
            _coordinator.OnRegistering(_identity);
            Assert.IsFalse(_coordinator.TryConsumeDespawn(Root));
            _host.isServer = false;
            _host.isActive = false;
            _coordinator.Reject(packet);
            _coordinator.Clear();
            Assert.IsFalse(_coordinator.TryConsumeDespawn(Root));
            Assert.IsEmpty(_host.replies);
        }

        [UnityTest]
        public IEnumerator HeldRepliesRespectRoleChangesAndPreserveArrivalOrder()
        {
            using var first = Packet(Root);
            using var second = Packet(Child);
            HierarchyV2.debugHoldAsyncSpawnReadySeconds = 0.01f;
            _coordinator.SendReady(first.packetIdx, true);
            _coordinator.SendReady(second.packetIdx, false);
            yield return new WaitForSecondsRealtime(0.03f);

            _host.isServer = true;
            _coordinator.FlushHeldReadies();
            Assert.IsEmpty(_host.replies);
            _host.isServer = false;
            _coordinator.FlushHeldReadies();
            _coordinator.FlushHeldReadies();
            Assert.AreEqual(2, _host.replies.Count);
            Assert.AreEqual(first.packetIdx, _host.replies[0].packetIdx);
            Assert.AreEqual(second.packetIdx, _host.replies[1].packetIdx);
            Assert.IsTrue(_host.replies[0].success);
            Assert.IsFalse(_host.replies[1].success);
        }

        [Test]
        public void OccupiedIdReleasesThePrefixOfTheReservationAndRejectsThePacket()
        {
            PreparePrefab();
            _identity.SetID(Child);
            _host.registry.Add(Child, _identity);
            using var packet = Packet(Root);
            packet.prototype.framework.Add(new GameObjectFrameworkPiece(default, default, Child, 0, false, null));
            LogAssert.Expect(LogType.Error, new Regex(@"^\[HierarchyV2\] .*already active or pending"));
            _coordinator.Begin(packet, false);
            Assert.IsFalse(_coordinator.TryParkOrphan(_identity.gameObject, new GameObjectPrototype { parentID = Root }));
            Assert.IsTrue(_host.registry.IsRegistered(Child, _identity));
            Assert.IsTrue(_coordinator.TryConsumeDespawn(Root));
            Assert.AreEqual(1, _host.replies.Count);
            Assert.IsFalse(_host.replies[0].success);
        }

        [UnityTest]
        public IEnumerator WaitingCloneOwnsItsPacketAndAttachesParkedChildrenAfterRegistration()
        {
            PreparePrefab();
            var packet = Packet(Root, Parent);
            var packer = BitPackerPool.Get();
            packer.WriteBits(5, 3);
            packet.customData = new BitData(packer);
            _coordinator.Begin(packet, true);
            packet.Dispose();

            var path = new[] { 4, 7 };
            var prototype = new GameObjectPrototype(Vector3.one, Quaternion.identity, Vector3.one,
                Root, path, default, null);
            _identity.SetID(Child);
            _identity.SetIsSpawned(true, true);
            Assert.IsTrue(_coordinator.TryParkOrphan(_identity.gameObject, prototype));
            path[0] = 99;

            float deadline = Time.realtimeSinceStartup + 5f;
            while (!_host.parentRequested && Time.realtimeSinceStartup < deadline)
                yield return null;
            Assert.IsTrue(_host.parentRequested);
            Assert.IsNull(_host.instance);
            Assert.IsEmpty(_host.paths);

            var parent = _host.prefab.GetComponent<NetworkIdentity>();
            parent.SetID(Parent);
            _host.registry.Add(Parent, parent);
            _coordinator.ResumeWaiting();
            Assert.IsTrue(_host.instance);
            Assert.IsTrue(_host.flush);
            Assert.AreEqual(Root, _host.firstIdentity);
            Assert.IsTrue(_host.completed.bypassPool);
            Assert.IsTrue(_host.completed.isAsync);
            Assert.AreEqual(3, (int)_host.completed.customData.bitLength.value);
            Assert.AreNotSame(packer, _host.completed.customData.packer);
            Assert.IsTrue(_host.completed.prototype.framework.isDisposed);
            Assert.AreSame(_host.instance.transform, _identity.transform.parent);
            Assert.AreEqual(Vector3.one, _identity.transform.localPosition);
            CollectionAssert.AreEqual(new[] { 4, 7 }, _host.paths[0]);
            Assert.IsFalse(_coordinator.TryConsumeDespawn(Root));
        }

        [UnityTest]
        public IEnumerator FailedParentPacketRejectsSpawnWaitingForANestedIdentity()
        {
            PreparePrefab();
            using var parent = Packet(Parent, childCount: 1);
            parent.prototype.framework.Add(new GameObjectFrameworkPiece(default, new PrefabPieceID(17, 1),
                Root, 0, false, new[] { 0 }));
            using var dependant = Packet(Child, Root);
            _coordinator.Begin(dependant, false);
            _coordinator.Reject(parent);

            Assert.AreEqual(2, _host.replies.Count);
            Assert.AreEqual(dependant.packetIdx, _host.replies[0].packetIdx);
            Assert.AreEqual(parent.packetIdx, _host.replies[1].packetIdx);
            Assert.IsFalse(_host.replies[0].success || _host.replies[1].success);
            Assert.IsTrue(_coordinator.TryConsumeDespawn(Parent));
            Assert.IsTrue(_coordinator.TryConsumeDespawn(Child));
            Assert.IsFalse(_coordinator.TryConsumeDespawn(Child));
            yield return null;
            Assert.IsNull(_host.instance);
            Assert.AreEqual(2, _host.replies.Count);
        }

        [UnityTest]
        public IEnumerator CancellingRootFailsItsDependantAndDiscardsBufferedFinishBeforeIdReuse()
        {
            PreparePrefab();
            using var root = Packet(Root, Parent);
            using var child = Packet(Child, Root);
            _pending.ReceiveFinish(root.packetIdx, default);
            _pending.ReceiveFinish(child.packetIdx, default);
            _coordinator.Begin(root, false);
            _coordinator.Begin(child, false);
            Assert.IsTrue(_coordinator.TryConsumeDespawn(Root));
            Assert.IsFalse(_coordinator.TryConsumeDespawn(Root));
            Assert.IsTrue(_coordinator.TryConsumeDespawn(Child));
            Assert.IsFalse(_coordinator.TryConsumeDespawn(Child));
            Assert.IsFalse(_coordinator.TryParkOrphan(_identity.gameObject, child.prototype));
            Assert.AreEqual(1, _host.replies.Count);
            Assert.AreEqual(child.packetIdx, _host.replies[0].packetIdx);
            Assert.IsFalse(_host.replies[0].success);

            AssertNoBufferedFinish(root.packetIdx);
            AssertNoBufferedFinish(child.packetIdx);

            _coordinator.Begin(root, false);
            _coordinator.Clear();
            yield return null;
            Assert.IsFalse(_coordinator.TryConsumeDespawn(Root));
            Assert.IsNull(_host.instance);
            Assert.AreEqual(1, _host.replies.Count);
        }
    }
}
