using System.Collections;
using NUnit.Framework;
using PurrNet.Authentication;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class NetworkLifecycleIntegrationTests
    {
        private const int Prefab = 79;

        // LocalTransport owns the server lifecycle. Supply a remote peer's events and inbound
        // packets at its transport boundary, without a second client or a real socket.
        private sealed class PeerTransport : LocalTransport, ITransport
        {
            public new event OnConnected onConnected;
            public new event OnDisconnected onDisconnected;

            public void Login(Connection connection)
            {
                onConnected?.Invoke(connection, true);
                Receive(connection, new AuthenticationRequest
                {
                    version = NetworkManager.version,
                    cookie = "transform-lifecycle-peer"
                });
            }

            public void Drop(Connection connection) =>
                onDisconnected?.Invoke(connection, DisconnectReason.Timeout, true);

            public void Receive<T>(Connection connection, T message)
            {
                using var data = BitPackerPool.Get();
                Packer<uint>.Write(data, Hasher.GetStableHashU32<T>());
                Packer<T>.Write(data, message);
                RaiseDataReceived(connection, data.ToByteData(), true);
            }
        }

        private GameObject _server;
        private PeerTransport _transport;
        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private HierarchyV2 _hierarchy;
        private SceneID _scene;
        private NetworkTransform _subject;
        private bool _background;

        private PlayerID Connect(Connection connection)
        {
            _transport.Login(connection);
            var players = _manager.GetModule<PlayersManager>(true);
            Assert.IsTrue(players.TryGetPlayer(connection, out var player));
            var scenes = _manager.GetModule<ScenePlayersModule>(true);
            if (!scenes.IsPlayerInScene(player, _scene))
                scenes.AddPlayerToScene(player, _scene);
            _transport.Receive(connection, new ClientFinishedLoadingScene { scene = _scene });
            Assert.IsTrue(scenes.IsPlayerLoadedInScene(player, _scene));
            return player;
        }

        private void Spawn(NetworkID id)
        {
            _hierarchy.ManualEarlySpawn(_subject, id);
            _hierarchy.ManualFinalizeSpawn(_subject);
            Assert.IsTrue(_hierarchy.TryGetIdentity(id, out var registered));
            Assert.AreSame(_subject, registered);
            Assert.IsFalse(_subject.isInPool);
            Assert.IsTrue(_subject.isController);
        }

        // Bypass the remote transform encoder. Admission, generation order and playback still
        // go through the receiver on the spawned identity.
        private void ReceivePose(float x, byte generation, ushort tick)
        {
            var pose = new NetworkTransformState
            {
                frame = NetworkTransformFrame.World,
                data = new NetworkTransformData((CompressedVector3)(Vector3.right * x), null, Quaternion.identity, Vector3.one)
            };
            Assert.IsTrue(_subject.TryApplyUnreliableState(pose, generation, tick, tick, null, true));
            Assert.AreEqual(((Vector3)pose.data.position).x, _subject.latestReadPosition.x);
        }

        private void Reuse(NetworkID previousId, NetworkID nextId)
        {
            var original = _subject.gameObject;
            var scene = original.scene;
            var pool = NetworkPoolManager.GetPool(_manager);
            var pair = new PoolPair(null, pool);
            _hierarchy.ManualDespawn(_subject);
            Assert.IsFalse(_hierarchy.TryGetIdentity(previousId, out _));
            Assert.IsFalse(_subject.TryGetCapturedAt(10, out _));
            _subject.ResetIdentity();
            HierarchyPool.PutBackInPool(pair, original);
            Assert.IsTrue(_subject.isInPool);
            Assert.AreEqual(1, pool.GetPooledCount(Prefab));

            using var prototype = new GameObjectPrototype
            {
                framework = DisposableList<GameObjectFrameworkPiece>.Create(1)
            };
            var pose = new LocalTransform(Vector3.right * 42f, Quaternion.identity, Vector3.one);
            prototype.framework.Add(new GameObjectFrameworkPiece(pose, new PrefabPieceID(Prefab, 0),
                nextId, 0, false, null));
            Assert.IsTrue(HierarchyPool.TryBuildPrototype(pair, prototype, null, out var reused, out _));
            Assert.AreSame(original, reused);
            Assert.AreSame(_subject, reused.GetComponent<NetworkTransform>());
            Assert.AreEqual(0, pool.GetPooledCount(Prefab));
            reused.transform.SetParent(null, false);
            if (reused.scene != scene)
                SceneManager.MoveGameObjectToScene(reused, scene);
            Spawn(nextId);
            Assert.IsNull(_subject.owner);
            Assert.IsFalse(_subject.needsAdaptiveRender);
            Assert.IsFalse(_subject.TryGetCapturedAt(10, out _));
            Assert.AreEqual(42f, _subject.position.x, 0.001f);
        }

        [UnityTest]
        public IEnumerator ServerHandsOffReconnectsAndRespawnsTheSameTransformBeforeShutdown()
        {
            _background = Application.runInBackground;
            _server = new GameObject("Transform lifecycle server");
            _server.SetActive(false);
            _transport = _server.AddComponent<PeerTransport>();
            _manager = _server.AddComponent<NetworkManager>();
            _manager.startServerFlags = _manager.startClientFlags = StartFlags.None;
            _manager.transport = _transport;
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;
            _manager.SetNetworkRules(_rules);
            _manager.SetPrefabProvider(_prefabs);
            _server.SetActive(true);
            _manager.StartServer();
            yield return null;
            Assert.IsTrue(_manager.isServer);
            Assert.IsTrue(_manager.TryGetSceneID(_server.scene, out _scene));
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(_scene, out _hierarchy));

            var first = new Connection(81);
            var second = new Connection(82);
            var player = Connect(first);
            var players = _manager.GetModule<PlayersManager>(true);
            var ownership = _manager.GetModule<GlobalOwnershipModule>(true);
            var go = new GameObject("Reusable transform");
            go.SetActive(false);
            _subject = go.AddComponent<NetworkTransform>();
            _subject.enabled = false; // No outgoing target RPCs to the simulated peer.
            _subject.PreparePrefabInfo(Prefab, 0, true, false);
            var id = new NetworkID(7901);
            Spawn(id);
            _subject.GiveOwnership(player, propagateToChildren: false);
            Assert.IsTrue(_subject.IsControlling(player, false));
            Assert.IsTrue(ownership.PlayerOwnsSomething(player));
            ReceivePose(14f, 40, 100);
            Assert.IsTrue(_subject.needsAdaptiveRender);

            _transport.Drop(first);
            Assert.IsFalse(players.TryGetPlayer(first, out _));
            Assert.AreEqual(player, _subject.owner);
            Assert.IsTrue(_subject.isController);
            Assert.IsFalse(_subject.hasConnectedOwner);
            Assert.IsFalse(_subject.needsAdaptiveRender);
            _subject.transform.position = Vector3.right * 27f;
            _subject.GatherAndCapture(10);
            Assert.IsTrue(_subject.TryGetCapturedAt(10, out _));

            Assert.AreEqual(player, Connect(second));
            Assert.IsTrue(players.TryGetConnection(player, out var connection));
            Assert.AreEqual(second, connection);
            Assert.IsFalse(_subject.isController);
            Assert.IsTrue(_subject.IsControlling(player, false));
            Assert.AreEqual(27f, _subject.position.x, 0.001f);
            ReceivePose(32f, 39, 1);

            Reuse(id, new NetworkID(7902));
            Assert.IsFalse(ownership.PlayerOwnsSomething(player));
            _subject.GiveOwnership(player, propagateToChildren: false);
            Assert.IsTrue(_subject.IsControlling(player, false));
            ReceivePose(55f, 38, 1);
            _transport.Drop(second);
            Assert.IsTrue(_subject.isController);
            Assert.AreEqual(0, _manager.playerCount);
            ReleaseSubject();
            Assert.IsFalse(ownership.PlayerOwnsSomething(player));
            _manager.StopServer();
            yield return WaitForShutdown();
            Assert.IsFalse(_manager.isServer);
        }

        private void ReleaseSubject()
        {
            if (!_subject)
                return;
            var go = _subject.gameObject;
            go.SetActive(false);
            if (_subject.isSpawned)
                _hierarchy.ManualDespawn(_subject);
            if (!_subject.isInPool)
                _subject.ResetIdentity();
            Object.DestroyImmediate(go);
        }

        private IEnumerator WaitForShutdown()
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 10;
            while (_manager.serverState != ConnectionState.Disconnected)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Server shutdown timed out.");
                yield return null;
            }
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            try
            {
                ReleaseSubject();
                if (_manager && _manager.isServer)
                    _manager.StopServer();
                if (_manager)
                    yield return WaitForShutdown();
            }
            finally
            {
                if (_prefabs) NetworkPoolManager.RemovePool(_prefabs);
                Object.Destroy(_server);
                Object.Destroy(_rules);
                Object.Destroy(_prefabs);
                Application.runInBackground = _background;
            }
            yield return null;
        }
    }
}
