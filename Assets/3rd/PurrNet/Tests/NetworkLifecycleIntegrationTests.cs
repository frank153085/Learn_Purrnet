using System;
using System.Collections;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Authentication;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using PurrNet.Utils;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed partial class NetworkLifecycleIntegrationTests
    {
        private const int Prefab = 79;

        // LocalTransport owns the server lifecycle. Supply a remote peer's events and inbound
        // packets at its transport boundary, without a second client or a real socket.
        private sealed class PeerTransport : LocalTransport, ITransport
        {
            public new event OnConnected onConnected;
            public new event OnDisconnected onDisconnected;

            public Action<Connection, ByteData, Channel> sent;

            void ITransport.SendToClient(Connection target, ByteData data, Channel channel)
            {
                sent?.Invoke(target, data, channel);
                SendToClient(target, data, channel);
            }

            public void Login(Connection connection, string cookie = "transform-lifecycle-peer")
            {
                onConnected?.Invoke(connection, true);
                Receive(connection, new AuthenticationRequest
                {
                    version = NetworkManager.version,
                    cookie = cookie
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

        private PlayerID Connect(Connection connection, string cookie = "transform-lifecycle-peer")
        {
            _transport.Login(connection, cookie);
            var players = _manager.GetModule<PlayersManager>(true);
            Assert.IsTrue(players.TryGetPlayer(connection, out var player));
            var scenes = _manager.GetModule<ScenePlayersModule>(true);
            if (!scenes.IsPlayerInScene(player, _scene))
                scenes.AddPlayerToScene(player, _scene);
            _transport.Receive(connection, new ClientFinishedLoadingScene { scene = _scene });
            Assert.IsTrue(scenes.IsPlayerLoadedInScene(player, _scene));
            return player;
        }

        [UnityTest]
        public IEnumerator RpcSessionRelayPreservesFailureOriginRequestAndLane()
        {
            yield return StartServer(30);
            var origin = new Connection(87);
            var handler = new Connection(88);
            _transport.Login(origin, "rpc-origin");
            _transport.Login(handler, "rpc-handler");
            var players = _manager.GetModule<PlayersManager>(true);
            Assert.IsTrue(players.TryGetPlayer(origin, out var caller));
            Assert.IsTrue(players.TryGetPlayer(handler, out var callee));
            Assert.AreNotEqual(caller, callee);
            var replies = new System.Collections.Generic.List<(Connection target, Channel channel, RpcRejection rejection, bool immediate)>();
            _transport.sent = (target, bytes, channel) =>
            {
                using var packet = BitPackerPool.Get(bytes);
                packet.ResetPositionAndMode(true);
                var type = Packer<uint>.Read(packet);
                if (type == Hasher.GetStableHashU32<RpcRejection>())
                    replies.Add((target, channel, Packer<RpcRejection>.Read(packet), false));
                if (type == Hasher.GetStableHashU32<ImmediateRpcRejection>())
                    replies.Add((target, channel, Packer<ImmediateRpcRejection>.Read(packet).rejection, true));
            };
            var rejection = new RpcRejection
            {
                sender = caller, forward = caller, error = RpcError.HandlerFailed,
                id = 151, channel = Channel.ReliableUnordered
            };
            _transport.Receive(handler, rejection);
            rejection.id = 152;
            _transport.Receive(handler, new ImmediateRpcRejection { rejection = rejection });
            _transport.sent = null;
            Assert.AreEqual(2, replies.Count);
            for (int i = 0; i < replies.Count; i++)
            {
                var reply = replies[i];
                Assert.AreEqual(origin, reply.target);
                Assert.AreEqual(callee, reply.rejection.sender);
                Assert.AreEqual((uint)(151 + i), (uint)reply.rejection.id);
                Assert.AreEqual(RpcError.HandlerFailed, reply.rejection.error);
                Assert.AreEqual(Channel.ReliableUnordered, reply.channel);
                Assert.AreEqual(i == 1, reply.immediate);
            }
            _transport.Drop(handler);
            _transport.Drop(origin);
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

        private IEnumerator StartServer(int? tickRate = null)
        {
            _background = Application.runInBackground;
            _server = new GameObject("Transform lifecycle server");
            _server.SetActive(false);
            _transport = _server.AddComponent<PeerTransport>();
            _manager = _server.AddComponent<NetworkManager>();
            if (tickRate.HasValue)
                _manager.tickRate = tickRate.Value;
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
        }

#if UNITY_EDITOR
        [UnityTest]
        public IEnumerator NonAdaptiveReceiveBuffersStayBoundedAcrossStrategyChangesAndPoolReuse()
        {
            yield return StartServer(30);
            var connection = new Connection(83);
            var player = Connect(connection);
            var go = new GameObject("Buffered transform");
            go.SetActive(false);
            _subject = go.AddComponent<NetworkTransform>();
            _subject.enabled = false;
            _subject.PreparePrefabInfo(Prefab, 0, true, false);
            using (var serialized = new UnityEditor.SerializedObject(_subject))
            {
                serialized.FindProperty("_buffer.minBufferSize").intValue = 11;
                serialized.FindProperty("_buffer.maxBufferSize").intValue = 16;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            _subject.adaptiveSync = false;
            var id = new NetworkID(7903);
            Spawn(id);
            ReceiveBurst(connection, player, id, 1);
            _subject.adaptiveSync = true;
            Assert.AreEqual(2, _subject.ticksBehind);
            _subject.adaptiveSync = false;
            var nextId = new NetworkID(7904);
            Reuse(id, nextId);
            Assert.AreEqual(0, _subject.ticksBehind);
            ReceiveBurst(connection, player, nextId, 33);
            _transport.Drop(connection);
        }

        private void ReceiveBurst(Connection connection, PlayerID player, NetworkID id, ushort first)
        {
            // Encode one absolute pose, then send it with distinct sequence numbers through the transport.
            using var body = BitPackerPool.Get();
            body.WriteBit(true);
            Packer<byte>.Write(body, 40);
            _subject.WriteAbsoluteState(body);
            using var packet = BitPackerPool.Get();
            Packer<int>.Write(packet, 1);
            DeltaPacker<PackedInt>.Write(packet, default, body.positionInBits);
            DeltaPacker<NetworkID>.Write(packet, default, id);
            packet.WriteBitsWithoutConsumingIt(body, body.positionInBits);
            _subject.GiveOwnership(player, propagateToChildren: false);
            for (ushort i = 0; i < 32; i++)
            {
                ushort tick = (ushort)(first + i);
                _transport.Receive(connection, new NetworkTransformUnreliableDelta(_scene, tick, tick, packet));
                int expected = i < 16 ? i + 1 : 12 + (i - 16) % 5;
                Assert.AreEqual(expected, _subject.ticksBehind, $"packet {tick}");
            }
        }
#endif

        private sealed class RetiringCoordinates : INetworkTransformPositionTransform
        {
            public Action onRead;

            public double3 ToAbsolute(NetworkTransform self, Vector3 local) => new double3(local.x, local.y, local.z);

            public Vector3 ToLocal(NetworkTransform self, double3 absolute)
            {
                var callback = onRead;
                onRead = null;
                callback?.Invoke();
                return new Vector3((float)absolute.x, (float)absolute.y, (float)absolute.z);
            }
        }

        [UnityTest]
        public IEnumerator RetiringDuringDecodeStopsBeforeTheNextUnknownObject()
            => RetireWhileReading(false);

        [UnityTest]
        public IEnumerator RetiringDuringReplayReturnsTheBorrowedBodiesOnceAfterTheCallback()
            => RetireWhileReading(true);

        private IEnumerator RetireWhileReading(bool replay)
        {
            yield return StartServer();
            var connection = new Connection(84);
            var player = Connect(connection);
            var coordinates = new RetiringCoordinates();
            var go = new GameObject("Changing server during pose conversion");
            go.SetActive(false);
            _subject = go.AddComponent<NetworkTransform>();
            _subject.enabled = false;
            _subject.PreparePrefabInfo(Prefab, 0, true, false);
            _subject.adaptiveSync = false;
            _subject.SetPositionTransform(coordinates);
            var original = new NetworkID(7905);
            var target = replay ? new NetworkID(7906) : original;
            var unknown = new NetworkID(7907);
            Spawn(original);

            // Client receive semantics against the real scene: an unknown ID waits for spawn.
            var module = new NetworkTransformModule(null, null, null, _scene, _manager.GetModule<HierarchyFactory>(true));
            var stream = module.GetRecvStream(PlayerID.Server);
            var receive = (Action<PlayerID, NetworkTransformUnreliableDelta, bool>)Delegate.CreateDelegate(
                typeof(Action<PlayerID, NetworkTransformUnreliableDelta, bool>), module, "OnUnreliableDelta");
            using var body = BitPackerPool.Get();
            body.WriteBit(true);
            Packer<byte>.Write(body, 40);
            _subject.WriteAbsoluteState(body);
            using var packet = BitPackerPool.Get();
            Packer<int>.Write(packet, 2);
            PackedInt length = body.positionInBits;
            DeltaPacker<PackedInt>.Write(packet, default, length);
            DeltaPacker<NetworkID>.Write(packet, default, target);
            packet.WriteBitsWithoutConsumingIt(body, body.positionInBits);
            DeltaPacker<PackedInt>.Write(packet, length, length);
            DeltaPacker<NetworkID>.Write(packet, target, unknown);
            packet.WriteBitsWithoutConsumingIt(body, body.positionInBits);
            var data = new NetworkTransformUnreliableDelta(_scene, 3, 3, packet);

            BitPacker first = null, second = null;
            if (replay)
            {
                receive(default, data, false);
                first = stream.unknownWaiting[target].body;
                second = stream.unknownWaiting[unknown].body;
                Reuse(original, target);
                _subject.SetPositionTransform(coordinates);
            }
            _subject.GiveOwnership(player, propagateToChildren: false);
            Assert.IsFalse(_subject.isController);
            NTUnreliableRecvStream fresh = null;
            coordinates.onRead = () =>
            {
                module.TransferToNewServer();
                fresh = module.GetRecvStream(PlayerID.Server);
                if (!replay) return;
                Assert.Greater(first.positionInBits, 0, "The current body is still borrowed.");
                Assert.Greater(second.positionInBits, 0);
            };

            if (replay)
            {
                var receiver = typeof(NetworkTransformModule).GetField("_receiver",
                    BindingFlags.NonPublic | BindingFlags.Instance).GetValue(module);
                var flush = (Action)Delegate.CreateDelegate(typeof(Action), receiver, "FlushAcks");
                flush();
                using var a = BitPackerPool.Get();
                using var b = BitPackerPool.Get();
                using var c = BitPackerPool.Get();
                CollectionAssert.AreEquivalent(new[] { first, second }, new[] { a, b });
                Assert.AreNotSame(a, c);
                Assert.AreNotSame(b, c);
            }
            else receive(default, data, false);

            Assert.IsNotNull(fresh, "The converter must interrupt the receive path.");
            Assert.AreSame(fresh, module.GetRecvStream(PlayerID.Server));
            Assert.IsFalse(fresh.acks.hasPending);
            Assert.IsEmpty(fresh.unknownWaiting);
            Assert.IsEmpty(stream.unknownWaiting);
            Assert.IsFalse(stream.ring[data.seq].used);
            Assert.IsFalse(_subject.unreliableRecvHistory?.TryGet(data.tick, out _, out _, out _) ?? false);
            _transport.Drop(connection);
        }

        [UnityTest]
        public IEnumerator NetworkTransformHandoffKeepsLivePlaybackUntilTheOwnerForcesSync()
        {
            yield return StartServer(30);
            var owner = Connect(new Connection(93));
            var go = new GameObject("Owner handoff");
            go.SetActive(false);
            _subject = go.AddComponent<NetworkTransform>();
            _subject.enabled = false;
            _subject.PreparePrefabInfo(Prefab, 0, true, false);
            Spawn(new NetworkID(7915));
            _subject.GiveOwnership(owner, propagateToChildren: false);
            ReceivePose(14f, 40, 100);

            var epoch = _subject.sendGenEpoch;
            var received = _subject.latestReadPosition;
            Assert.AreEqual(14f, received.x, 0.001f);
            var rendered = go.transform.position;
            var pose = new NetworkTransformState
            {
                frame = NetworkTransformFrame.World,
                data = new NetworkTransformData((CompressedVector3)(Vector3.right * 8f), null, Quaternion.identity, Vector3.one)
            };
            _subject.ApplyOwnerState(PlayerID.Server, pose, 41, force: true);
            _subject.ApplyOwnerState(owner, pose, 40, force: true);
            Assert.AreEqual(received, _subject.latestReadPosition);
            Assert.AreEqual(epoch, _subject.sendGenEpoch);

            _subject.ApplyOwnerState(owner, pose, 41, force: false);
            Assert.AreEqual(8f, _subject.latestReadPosition.x, 0.001f);
            Assert.AreEqual(rendered, go.transform.position);
            Assert.IsTrue(_subject.needsAdaptiveRender);
            Assert.AreEqual(epoch, _subject.sendGenEpoch);

            _subject.ApplyOwnerState(owner, pose, 42, force: true);
            Assert.AreEqual(epoch + 1, _subject.sendGenEpoch);
            Assert.AreEqual(8f, go.transform.position.x, 0.001f);
            Assert.IsFalse(_subject.needsAdaptiveRender);
        }

        [UnityTest]
        public IEnumerator ServerHandsOffReconnectsAndRespawnsTheSameTransformBeforeShutdown()
        {
            yield return StartServer();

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
            Assert.IsFalse(_subject.hasConnectedOwner);
            Assert.IsFalse(_subject.HasRemoteController);
            Assert.IsFalse(_subject.IsControlling(player, false));
            if (!_subject.IsObserver(player))
                Assert.IsTrue(_subject.TryAddObserver(player));
            long sharedBefore = NetworkTransformModule.sharedPacketCount;
            double deadline = Time.realtimeSinceStartupAsDouble + 5;
            while (NetworkTransformModule.sharedPacketCount == sharedBefore)
            {
                Assert.Less(Time.realtimeSinceStartupAsDouble, deadline, "Reused transform never entered the shared stream.");
                yield return null;
            }
            var peer = _subject.registration.server.GetSendStream(player);
            Assert.IsNotNull(peer.shared);
            Assert.IsNotNull(peer.shared.GetAdaptive(_subject));
            Assert.IsTrue(_subject.isController);
            Assert.IsFalse(_subject.HasRemoteController);
            Assert.IsFalse(_subject.IsControlling(player, false));
            _subject.GiveOwnership(player, propagateToChildren: false);
            Assert.IsTrue(_subject.HasRemoteController);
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
