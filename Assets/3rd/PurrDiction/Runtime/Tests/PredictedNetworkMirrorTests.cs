using System;
using System.Collections;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Prediction.Tests
{
    public sealed class PredictedNetworkMirrorTests
    {
        // Keep the real network role and hierarchy, without starting a prediction world.
        [DontPack]
        private sealed class MirrorManager : PredictionManager
        {
            protected override void OnEarlySpawn() { }
            protected override void OnSpawned() { }
            protected override void OnDespawned() { }
        }

        private bool _background;
        private NetworkManager _manager;
        private NetworkPrefabs _prefabs;
        private NetworkRules _rules;
        private HierarchyV2 _server;
        private MirrorManager _prediction;
        private PredictedNetworkMirror _mirror;
        private PiecePrototype _prototype;
        private InstanceDetails _record;
        private GameObject _piece;
        private NetworkIdentity _first, _second;
        private PlayerID _observer;

        [UnitySetUp]
        public IEnumerator StartServer()
        {
            _background = Application.runInBackground;
            var server = new GameObject("Mirror server");
            server.SetActive(false);
            var transport = server.AddComponent<LocalTransport>();
            _manager = server.AddComponent<NetworkManager>();
            _manager.startServerFlags = _manager.startClientFlags = StartFlags.None;
            _manager.transport = transport;
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;
            _manager.SetNetworkRules(_rules);
            _manager.SetPrefabProvider(_prefabs);
            server.SetActive(true);
            _manager.StartServer();
            yield return null;
            Assert.IsTrue(_manager.TryGetSceneID(server.scene, out var scene));
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(scene, out _server));

            var world = new GameObject("Mirror manager");
            world.SetActive(false);
            _prediction = world.AddComponent<MirrorManager>();
            _server.ManualEarlySpawn(_prediction, _server.ReserveNetworkID());
            _server.ManualFinalizeSpawn(_prediction);
            _mirror = new PredictedNetworkMirror(_prediction, null);
            _observer = _manager.GetModule<PlayersManager>(true).CreateBot();
            _mirror.AddHostPlayer(_observer);

            _piece = new GameObject("Mirrored piece");
            _piece.SetActive(false);
            _piece.AddComponent<PredictedGameObject>();
            _first = _piece.AddComponent<NetworkIdentity>();
            _second = _piece.AddComponent<NetworkIdentity>();
            _prototype = PiecePrototype.Build(_piece);
            Assert.AreEqual(2, _prototype.networkIdentityCount);
            Assert.IsTrue(_mirror.TryReserveBlock(_prototype, out var firstId));
            _record = new InstanceDetails(1, new PredictedObjectID(21), Vector3.zero, Quaternion.identity, null)
                .WithNetworkId(firstId);
        }

        [UnityTearDown]
        public IEnumerator StopServer()
        {
            try
            {
                _mirror?.Clear();
                if (_first && _first.isSpawned) _server.ManualDespawn(_first);
                if (_second && _second.isSpawned) _server.ManualDespawn(_second);
                if (_prediction && _prediction.isSpawned) _server.ManualDespawn(_prediction);
                if (_piece) Object.DestroyImmediate(_piece);
                if (_prediction) Object.DestroyImmediate(_prediction.gameObject);
                if (_manager && _manager.isServer) _manager.StopServer();
                yield return null;
            }
            finally
            {
                if (_prefabs) NetworkPoolManager.RemovePool(_prefabs);
                if (_manager) Object.Destroy(_manager.gameObject);
                Object.Destroy(_rules);
                Object.Destroy(_prefabs);
                Application.runInBackground = _background;
            }
            yield return null;
        }

        private void Materialize() => _mirror.OnPieceMaterialized(_record, _piece, _prototype, null);

        private void AssertNoPiece()
        {
            Assert.IsFalse(_mirror.IsSpawned(_record.instanceId));
            Assert.IsFalse(_mirror.IsObserving(_observer, _record.instanceId));
            Assert.IsFalse(_first.isSpawned || _second.isSpawned);
            Assert.IsFalse(_server.TryGetIdentity(_record.networkId.Value, out _));
            Assert.IsFalse(_server.TryGetIdentity(new NetworkID(_record.networkId.Value, 1), out _));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CallbackRetiringFirstComponentCancelsPieceAndAllowsReuse(bool fromSecond)
        {
            (fromSecond ? _second : _first).QueueOnSpawned(() => _server.ManualDespawn(_first));
            Materialize();
            AssertNoPiece();
            Materialize();
            Assert.IsTrue(_mirror.IsSpawned(_record.instanceId));
            Assert.IsTrue(_mirror.IsObserving(_observer, _record.instanceId));
            Assert.IsTrue(_first.isFullySpawned && _second.isFullySpawned);
            _mirror.OnPieceUnmaterialized(_record.instanceId, false);
            AssertNoPiece();
        }

        [Test]
        public void RemovingPieceDuringFinalizationCancelsUnpublishedRegistration()
        {
            _first.QueueOnSpawned(() => _mirror.OnPieceUnmaterialized(_record.instanceId, true));
            Materialize();
            AssertNoPiece();
        }

        [Test]
        public void FailingListenerLogsAndContinuesThroughPublicationAndRemoval()
        {
            int notifications = 0;
            void Fail(NetworkIdentity identity)
            {
                if (identity == _second) throw new InvalidOperationException("second listener");
            }

            void Count(NetworkIdentity identity)
            {
                if (identity == _second) notifications++;
            }

            _server.onIdentityAdded += Fail;
            _server.onIdentityAdded += Count;
            try
            {
                LogAssert.Expect(LogType.Exception, new Regex("InvalidOperationException: second listener"));
                Materialize();
            }
            finally
            {
                _server.onIdentityAdded -= Count;
                _server.onIdentityAdded -= Fail;
            }
            Assert.AreEqual(1, notifications);
            Assert.IsTrue(_first.isFullySpawned && _second.isFullySpawned);
            Assert.IsTrue(_mirror.IsSpawned(_record.instanceId));
            Assert.IsTrue(_mirror.IsObserving(_observer, _record.instanceId));
            _mirror.OnPieceUnmaterialized(_record.instanceId, false);
            AssertNoPiece();
        }

        [Test]
        public void BridgeFailureBeforeSecondFinalizationReleasesBothRegistrations()
        {
            Assert.IsTrue(HierarchyNetworkBridge.TryCreate(_prediction, out var bridge));
            _mirror.SetBridge(new FailingBridge(bridge, _second));
            var failure = Assert.Throws<InvalidOperationException>(Materialize);
            Assert.AreEqual("bridge unavailable", failure.Message);
            AssertNoPiece();
        }

        private sealed class FailingBridge : IPredictedNetworkBridge
        {
            private readonly IPredictedNetworkBridge _target;
            private readonly NetworkIdentity _unavailable;

            public FailingBridge(IPredictedNetworkBridge target, NetworkIdentity unavailable)
            {
                _target = target;
                _unavailable = unavailable;
            }

            public void FinalizeSpawn(NetworkIdentity identity)
            {
                if (identity == _unavailable) throw new InvalidOperationException("bridge unavailable");
                _target.FinalizeSpawn(identity);
            }

            public event IdentityAction onIdentityRemoved
            {
                add => _target.onIdentityRemoved += value;
                remove => _target.onIdentityRemoved -= value;
            }
            public bool IsRegistered(NetworkIdentity identity, NetworkID id) => _target.IsRegistered(identity, id);
            public void EarlySpawn(NetworkIdentity identity, NetworkID id) => _target.EarlySpawn(identity, id);
            public void Despawn(NetworkIdentity identity) => _target.Despawn(identity);
            public void SetOwner(NetworkIdentity identity, PlayerID? owner) => _target.SetOwner(identity, owner);
            public void AddObserver(NetworkIdentity identity, PlayerID player) => _target.AddObserver(identity, player);
            public void RemoveObserver(NetworkIdentity identity, PlayerID player) => _target.RemoveObserver(identity, player);
            public NetworkID ReserveNetworkIds(int count) => _target.ReserveNetworkIds(count);
            public void AcknowledgeSpawns() => _target.AcknowledgeSpawns();
        }

        [Test]
        public void RollbackPreservesSameInstanceRegisteredAgainUnderTheSameId()
        {
            var id = _record.networkId.Value;
            void Replace(NetworkIdentity identity)
            {
                if (identity != _first) return;
                _server.onIdentityRemoved -= Replace;
                _server.ManualEarlySpawn(identity, id);
                _server.ManualFinalizeSpawn(identity);
            }

            _server.onIdentityRemoved += Replace;
            _first.QueueOnSpawned(() => _server.ManualDespawn(_first));
            try { Materialize(); }
            finally { _server.onIdentityRemoved -= Replace; }
            Assert.IsFalse(_mirror.IsSpawned(_record.instanceId));
            Assert.IsFalse(_mirror.IsObserving(_observer, _record.instanceId));
            _mirror.Clear();
            Assert.IsTrue(_server.TryGetIdentity(id, out var current));
            Assert.AreSame(_first, current);
            Assert.IsTrue(_first.isFullySpawned);
            Assert.IsFalse(_second.isSpawned);
        }
    }
}
