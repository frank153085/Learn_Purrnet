using System.Collections;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformHandoffTests
    {
        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private NetworkTransform _subject;
        private PlayerID _first;
        private PlayerID _second;
        private bool _runInBackground;

        [UnitySetUp]
        public IEnumerator StartServer()
        {
            _runInBackground = Application.runInBackground;
            var host = new GameObject("Transform handoff server");
            host.SetActive(false);
            var transport = host.AddComponent<LocalTransport>();
            _manager = host.AddComponent<NetworkManager>();
            _manager.startServerFlags = _manager.startClientFlags = StartFlags.None;
            _manager.transport = transport;
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;
            _manager.SetNetworkRules(_rules);
            _manager.SetPrefabProvider(_prefabs);
            host.SetActive(true);
            _manager.StartServer();
            yield return null;

            Assert.IsTrue(_manager.isServer);
            Assert.IsTrue(_manager.TryGetSceneID(host.scene, out var scene));
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(scene, out var hierarchy));
            var players = _manager.GetModule<PlayersManager>(true);
            var scenes = _manager.GetModule<ScenePlayersModule>(true);
            _first = players.CreateBot();
            _second = players.CreateBot();
            scenes.AddPlayerToScene(_first, scene);
            scenes.AddPlayerToScene(_second, scene);
            Assert.IsTrue(scenes.IsPlayerLoadedInScene(_first, scene));
            Assert.IsTrue(scenes.IsPlayerLoadedInScene(_second, scene));

            var go = new GameObject("Transform under test");
            go.SetActive(false);
            _subject = go.AddComponent<NetworkTransform>();
            // Keep ownership callbacks synchronous without sending target RPCs to the bots.
            _subject.enabled = false;
            _subject.SetID(new NetworkID(7101));
            _subject.SetIdentity(_manager, hierarchy, scene, true, false);
            _subject.TriggerEarlySpawnEvent(true);
            _subject.TriggerSpawnEvent(true);
            Assert.IsTrue(_subject.isController);
            Assert.IsTrue(_subject.hasSyncStrategy);
        }

        [UnityTearDown]
        public IEnumerator StopServer()
        {
            try
            {
                if (_subject)
                {
                    var root = _subject.gameObject;
                    root.SetActive(false);
                    _subject.TriggerDespawnEvent(true);
                    _subject.ResetIdentity();
                    Object.DestroyImmediate(root);
                }

                if (_manager && _manager.isServer)
                    _manager.StopServer();
                yield return null;
            }
            finally
            {
                if (_prefabs) NetworkPoolManager.RemovePool(_prefabs);
                if (_manager) Object.Destroy(_manager.gameObject);
                Object.Destroy(_rules);
                Object.Destroy(_prefabs);
                Application.runInBackground = _runInBackground;
            }
            yield return null;
        }

        private void GiveTo(PlayerID player)
        {
            var previous = _subject.owner;
            _subject.SetOwnerForRole(true, player);
            _subject.TriggerOnOwnerChanged(previous, player, true, false);
        }

        private static NetworkTransformState At(float x) => new()
        {
            frame = NetworkTransformFrame.World,
            data = new NetworkTransformData((CompressedVector3)(Vector3.right * x), null,
                Quaternion.identity, Vector3.one)
        };

        private bool Receive(float x, byte generation, ushort tick) =>
            _subject.TryApplyUnreliableState(At(x), generation, tick, tick, null, true);

        private sealed class OffsetCoordinates : INetworkTransformPositionTransform
        {
            private readonly double _origin;

            public OffsetCoordinates(double origin) => _origin = origin;

            public double3 ToAbsolute(NetworkTransform self, Vector3 local) =>
                new double3(local.x + _origin, local.y, local.z);

            public Vector3 ToLocal(NetworkTransform self, double3 absolute) =>
                new Vector3((float)(absolute.x - _origin), (float)absolute.y, (float)absolute.z);
        }

        [Test]
        public void ChangingCoordinatesRefreshesTheCaptureAndSameTickEncoding()
        {
            var previous = NetworkTransform.defaultPositionTransform;
            try
            {
                NetworkTransform.defaultPositionTransform = null;
                _subject.transform.position = Vector3.right * 7;
                _subject.transform.rotation = Quaternion.Euler(10, 20, 30);
                _subject.transform.localScale = new Vector3(2, 3, 4);
                var rotation = _subject.transform.rotation;
                var scale = _subject.transform.localScale;
                var custom = new OffsetCoordinates(100);
                _subject.SetPositionTransform(custom);
                _subject.ForceSync();
                _subject.GatherAndCapture(10);
                Assert.AreEqual(107d, _subject.capturedState.data.absolutePosition.Value.x);
                Assert.IsNull(_subject.capturedState.data.position);
                uint epoch = _subject.sendGenEpoch;
                _subject.SetPositionTransform(custom);
                Assert.AreEqual(epoch, _subject.sendGenEpoch);

                var cache = _subject.unreliableEncodeCache = new NTEncodeCache();
                cache.BeginTick(10);
                var original = cache.GetAbsolute(_subject);
                original.ResetPositionAndMode(true);
                var absolute = _subject.ReadAbsoluteState(original);
                Assert.AreEqual(107d, absolute.data.absolutePosition.Value.x);
                _subject.SetPositionTransform(null);
                Assert.AreEqual(epoch + 1, _subject.sendGenEpoch);
                Assert.IsNull(_subject.positionTransform);
                Assert.IsNull(_subject.capturedState.data.absolutePosition);
                Assert.IsFalse(_subject.TryGetCapturedAt(10, out _));
                Assert.AreEqual(((Vector3)At(7).data.position).x, _subject.latestReadPosition.x);
                Assert.DoesNotThrow(() => _subject.ForceSync());
                cache.BeginTick(10);
                var encoded = cache.GetAbsolute(_subject);
                encoded.ResetPositionAndMode(true);
                var decoded = _subject.ReadAbsoluteState(encoded);
                Assert.AreEqual(At(7).data.position, decoded.data.position);
                Assert.IsNull(decoded.data.absolutePosition);
                Assert.AreEqual(absolute.data.rotation, decoded.data.rotation);
                Assert.AreEqual(absolute.data.scale, decoded.data.scale);

                uint revision = _subject.capturedRevision;
                _subject.GatherAndCapture(11);
                Assert.AreNotEqual(revision, _subject.capturedRevision, "the shared queue sees the frame change");
                Assert.IsTrue(_subject.TryGetCapturedAt(11, out var next));
                Assert.AreEqual(decoded, next);

                NetworkTransform.defaultPositionTransform = new OffsetCoordinates(200);
                _subject.SetPositionTransform(custom);
                Assert.AreEqual(107d, _subject.capturedState.data.absolutePosition.Value.x);
                _subject.SetPositionTransform(null);
                Assert.AreSame(NetworkTransform.defaultPositionTransform, _subject.positionTransform);
                Assert.AreEqual(207d, _subject.capturedState.data.absolutePosition.Value.x);
                Assert.AreEqual(7f, _subject.latestReadPosition.x);
                Assert.AreEqual(7f, _subject.transform.position.x);
                Assert.AreEqual(rotation, _subject.transform.rotation);
                Assert.AreEqual(scale, _subject.transform.localScale);
            }
            finally
            {
                NetworkTransform.defaultPositionTransform = previous;
            }
        }

        [Test]
        public void ReparentingUsesLocalCoordinatesUntilTheParentIsRemoved()
        {
            var parent = new GameObject("Coordinate parent");
            parent.transform.position = Vector3.right * 10;
            _subject.gameObject.SetActive(true);
            _subject.transform.position = Vector3.right * 17;
            _subject.SetPositionTransform(new OffsetCoordinates(100));
            _subject.StartIgnoringParentChanges();
            try
            {
                _subject.transform.SetParent(parent.transform, true);
                _subject.GatherAndCapture(10);
                Assert.AreEqual(NetworkTransformFrame.LocalStatic, _subject.capturedState.frame);
                Assert.AreEqual(At(7).data.position, _subject.capturedState.data.position);
                Assert.IsNull(_subject.capturedState.data.absolutePosition);

                _subject.transform.SetParent(null, true);
                _subject.GatherAndCapture(11);
                Assert.AreEqual(NetworkTransformFrame.World, _subject.capturedState.frame);
                Assert.AreEqual(117d, _subject.capturedState.data.absolutePosition.Value.x);
                Assert.AreEqual(17f, _subject.transform.position.x);
            }
            finally
            {
                _subject.transform.SetParent(null, true);
                _subject.StopIgnoringParentChanges();
                Object.DestroyImmediate(parent);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RemovingCoordinatesDropsOldSamplesButNotPacketOrder(bool adaptive)
        {
            _subject.adaptiveSync = adaptive;
            _subject.SetPositionTransform(new OffsetCoordinates(100));
            GiveTo(_first);
            var pose = At(0);
            pose.data.position = null;
            pose.data.absolutePosition = new double3(114, 0, 0);
            Assert.IsTrue(_subject.TryApplyUnreliableState(pose, 40, 10, 10, null, true));
            Assert.AreEqual(14f, _subject.latestReadPosition.x);
            Assert.IsTrue(adaptive ? _subject.needsAdaptiveRender : _subject.ticksBehind > 0);
            _subject.SetPositionTransform(null);
            Assert.IsFalse(_subject.needsAdaptiveRender);
            Assert.AreEqual(0, _subject.ticksBehind);
            Assert.IsTrue(Receive(98, 40, 9));
            Assert.AreEqual(_subject.transform.position.x, _subject.latestReadPosition.x);
            Assert.IsTrue(Receive(23, 40, 11));
            Assert.AreEqual(((Vector3)At(23).data.position).x, _subject.latestReadPosition.x);
        }

        [Test]
        public void ServerTakeoverIgnoresLatePosesAndReconnectStartsFromTheLocalPose()
        {
            GiveTo(_first);
            uint epoch = _subject.sendGenEpoch;
            Assert.IsTrue(Receive(14, 40, 100));
            Assert.IsTrue(_subject.needsAdaptiveRender);
            Assert.AreEqual(((Vector3)At(14).data.position).x, _subject.latestReadPosition.x);

            _subject.TriggerOnOwnerDisconnected(_first);
            Assert.IsTrue(_subject.isController);
            Assert.IsFalse(_subject.HasRemoteController);
            Assert.IsFalse(_subject.IsControlling(_first, false));
            Assert.AreEqual(epoch + 1, _subject.sendGenEpoch);
            Assert.IsFalse(_subject.needsAdaptiveRender);

            _subject.transform.position = Vector3.right * 27;
            _subject.GatherAndCapture(10);
            Assert.IsTrue(Receive(98, 40, 101));
            Assert.IsTrue(_subject.TryApplyTargetedState(At(99), true, 40));
            Assert.AreEqual(((Vector3)At(14).data.position).x, _subject.latestReadPosition.x);
            Assert.AreEqual(27f, _subject.transform.position.x);
            Assert.AreEqual(At(27).data.position, _subject.capturedState.data.position);

            _subject.TriggerOnOwnerReconnected(_first, true);
            Assert.IsFalse(_subject.isController);
            Assert.IsTrue(_subject.HasRemoteController);
            Assert.IsTrue(_subject.IsControlling(_first, false));
            Assert.AreEqual(epoch + 2, _subject.sendGenEpoch);
            Assert.AreEqual(27f, _subject.position.x);
            Assert.IsFalse(_subject.TryTickAdaptiveRender(102, 0, false, out _));
            Assert.IsTrue(_subject.TryGetCapturedAt(10, out var previous));
            Assert.AreEqual(At(27).data.position, previous.data.position);
            Assert.IsTrue(Receive(32, 39, 1));
            Assert.AreEqual(((Vector3)At(32).data.position).x, _subject.latestReadPosition.x);
        }

        [Test]
        public void NewGenerationStopsOldPlaybackEvenWhileItsParentIsMissing()
        {
            GiveTo(_first);
            Assert.IsTrue(Receive(2, 255, 100));
            Assert.IsTrue(_subject.needsAdaptiveRender);
            var next = At(23);
            next.frame = NetworkTransformFrame.LocalIdentity;
            next.parentId = new NetworkID(9);
            Assert.IsFalse(_subject.TryApplyUnreliableState(next, 0, 1, 1, null, true));
            Assert.IsFalse(_subject.needsAdaptiveRender);
            Assert.AreEqual(2, _subject.latestReadPosition.x, .001);
            Assert.IsTrue(Receive(23, 0, 1));
            Assert.IsTrue(_subject.TryTickAdaptiveRender(101, 2, true, out var rendered));
            Assert.AreEqual(23, rendered.data.position.Value.x.value, .001);
        }

        [Test]
        public void SwitchingBetweenRemoteOwnersResetsPlaybackAndPacketOrder()
        {
            GiveTo(_first);
            Assert.IsTrue(Receive(10, 10, 100));
            Assert.IsTrue(_subject.needsAdaptiveRender);
            uint epoch = _subject.sendGenEpoch;

            GiveTo(_second);
            Assert.IsFalse(_subject.isController);
            Assert.IsFalse(_subject.IsControlling(_first, false));
            Assert.IsTrue(_subject.IsControlling(_second, false));
            Assert.AreEqual(epoch + 1, _subject.sendGenEpoch);
            Assert.IsFalse(_subject.needsAdaptiveRender);
            Assert.IsTrue(Receive(20, 9, 5));
            Assert.AreEqual(((Vector3)At(20).data.position).x, _subject.latestReadPosition.x);
            Assert.IsFalse(Receive(88, 8, 500));
            Assert.IsTrue(Receive(77, 9, 4));
            Assert.IsFalse(_subject.TryApplyTargetedState(At(66), true, 9));
            Assert.AreEqual(((Vector3)At(20).data.position).x, _subject.latestReadPosition.x);
            Assert.IsTrue(Receive(21, 9, 6));
            Assert.AreEqual(((Vector3)At(21).data.position).x, _subject.latestReadPosition.x);
        }

        [Test]
        public void GenerationWrapPreservesEpochAndSendHistoryUntilDespawn()
        {
            _subject.GatherAndCapture(ushort.MaxValue);
            GiveTo(_first);
            byte generation = _subject.sendGen;
            uint epoch = _subject.sendGenEpoch;
            for (int i = 0; i < 128; i++)
            {
                _subject.TriggerOnOwnerDisconnected(_first);
                _subject.TriggerOnOwnerReconnected(_first, true);
            }

            Assert.AreEqual(generation, _subject.sendGen);
            Assert.AreEqual(epoch + 256, _subject.sendGenEpoch);
            Assert.IsTrue(_subject.TryGetCapturedAt(ushort.MaxValue, out _));
            _subject.TriggerDespawnEvent(true);
            Assert.IsFalse(_subject.TryGetCapturedAt(ushort.MaxValue, out _));
        }
    }
}
