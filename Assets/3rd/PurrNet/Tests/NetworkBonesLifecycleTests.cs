using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public abstract class NetworkAnimationServerFixture
    {
        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private NetworkIdentity _subject;
        private HierarchyV2 _hierarchy;
        private SceneID _scene;
        private bool _runInBackground;

        [UnitySetUp]
        public IEnumerator StartServer()
        {
            _runInBackground = Application.runInBackground;
            var host = new GameObject("Animation server");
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
            Assert.IsTrue(_manager.TryGetSceneID(host.scene, out _scene));
            Assert.IsTrue(_manager.GetModule<HierarchyFactory>(true).TryGetHierarchy(_scene, out _hierarchy));
        }

        protected T CreateSubject<T>() where T : NetworkIdentity
        {
            var subject = new GameObject(typeof(T).Name).AddComponent<T>();
            _subject = subject;
            return subject;
        }

        protected void Spawn(ulong id)
        {
            _subject.SetID(new NetworkID(id));
            _subject.SetIdentity(_manager, _hierarchy, _scene, true, false);
            _subject.TriggerEarlySpawnEvent(true);
            _subject.TriggerSpawnEvent(true);
        }

        private void DestroySubject()
        {
            if (!_subject)
                return;

            var root = _subject.gameObject;
            root.SetActive(false);
            _subject.ResetIdentity();
            // A pooled identity can intercept deferred Destroy and survive into the next scene scan.
            Object.DestroyImmediate(root);
            _subject = null;
        }

        [UnityTearDown]
        public IEnumerator StopServer()
        {
            try
            {
                // Release update subscriptions while the server modules are still available.
                DestroySubject();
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
    }

    public sealed class NetworkBonesLifecycleTests : NetworkAnimationServerFixture
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly List<BoneInfo> _written = new();
        private readonly List<(uint start, uint count, int bytes)> _parts = new();
        private NetworkBones _bones;

        private Transform Child(float x)
        {
            var child = new GameObject("Bone").transform;
            child.SetParent(_bones.transform, false);
            child.localPosition = Vector3.right * x;
            return child;
        }

        // Capture the actual inputs to the delta writer without inspecting the backing arrays.
        private bool Write(BitPacker packer, DeltaModule module, PlayerID player, BoneInfo info, ref PackedUInt cache)
        {
            _written.Add(info);
            packer.WriteBits(1, 8);
            return true;
        }

        private void Forward(PlayerID player, PackedUInt start, PackedUInt count, BitPacker packer) =>
            _parts.Add((start.value, count.value, packer.positionInBytes));

        private void CheckPackedOrder(params Transform[] expected)
        {
            _written.Clear();
            _parts.Clear();
            var pack = typeof(NetworkBones).GetMethod("Pack", Private);
            var parameters = pack.GetParameters();
            Delegate Bind(int index, string name) => Delegate.CreateDelegate(parameters[index].ParameterType,
                this, GetType().GetMethod(name, Private));
            pack.Invoke(_bones, new object[] { default(PlayerID), 33, null, Bind(3, nameof(Forward)), Bind(4, nameof(Write)) });
            Assert.AreEqual(expected.Length, _bones.boneCount);
            Assert.AreEqual(expected.Length, _written.Count);
            for (int i = 0; i < expected.Length; i++)
            {
                var info = _written[i];
                Assert.AreEqual(expected[i].localPosition, info.localPosition);
                Assert.AreEqual(expected[i].localScale, info.localScale);
                Assert.AreEqual(expected[i].localRotation, info.localRotation);
                var key = new NetworkBoneID(_bones.sceneId, _bones.id.Value, i, BoneInfoType.Position);
                Assert.AreEqual(DeltaModule.GetKeyHash(key), info.posKeyHash);
            }
        }

        [Test]
        public void RenderersPrecedeUniqueExtrasAndRespawnRebuildsThePackedOrderAndKeys()
        {
            _bones = CreateSubject<NetworkBones>();
            var a = Child(1);
            var b = Child(2);
            var c = Child(3);
            var d = Child(4);
            var e = Child(5);
            var first = Child(0).gameObject.AddComponent<SkinnedMeshRenderer>();
            first.bones = new[] { b, a, b };
            var second = Child(0).gameObject.AddComponent<SkinnedMeshRenderer>();
            second.bones = new[] { a, c };
            second.gameObject.SetActive(false);
            _bones.extraBones = new[] { c, null, e, b, e, d };
            Spawn(7201);
            CheckPackedOrder(b, a, c, e, d);
            CollectionAssert.AreEqual(new[] { (0u, 2u, 2), (2u, 2u, 2), (4u, 1u, 1) }, _parts);

            _bones.ResetIdentity();
            first.bones = new[] { d };
            second.bones = Array.Empty<Transform>();
            _bones.extraBones = new[] { d, a };
            Spawn(7202);
            CheckPackedOrder(d, a);
            CollectionAssert.AreEqual(new[] { (0u, 2u, 2) }, _parts);
        }

        [Test]
        public void ReenableSeedsEveryInterpolationChannelFromTheCurrentLocalPose()
        {
            _bones = CreateSubject<NetworkBones>();
            var bone = Child(1);
            _bones.extraBones = new[] { bone };
            Spawn(7203);
            _bones.enabled = false;
            bone.localPosition = Vector3.up * 4;
            bone.localRotation = Quaternion.Euler(20, 30, 40);
            bone.localScale = new Vector3(2, 3, 4);
            var rotation = bone.localRotation;
            _bones.enabled = true;
            bone.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            bone.localScale = Vector3.one;
            typeof(NetworkBones).GetMethod("UpdateVisuals", Private).Invoke(_bones, null);
            Assert.AreEqual(Vector3.up * 4, bone.localPosition);
            Assert.Less(Quaternion.Angle(rotation, bone.localRotation), 0.1f);
            Assert.AreEqual(new Vector3(2, 3, 4), bone.localScale);
        }

        [Test]
        public void InvalidRangeLogsOnceForTheComponentEvenAfterPoolReset()
        {
            _bones = CreateSubject<NetworkBones>();
            _bones.extraBones = new[] { Child(1) };
            Spawn(7204);
            var validate = typeof(NetworkBones).GetMethod("ValidateBoneRange", Private);
            bool Accepts(uint start, uint count) => (bool)validate.Invoke(_bones,
                new object[] { new PackedUInt(start), new PackedUInt(count) });

            Assert.IsTrue(Accepts(0, 1));
            Assert.IsTrue(Accepts(1, 0));
            LogAssert.Expect(LogType.Error, new Regex("bone set mismatch, peer synced bones 1..2 but only 1"));
            Assert.IsFalse(Accepts(1, 1));
            Assert.IsFalse(Accepts(0, 2));
            _bones.ResetIdentity();
            Spawn(7205);
            Assert.IsFalse(Accepts(1, 1));
            LogAssert.NoUnexpectedReceived();
        }
    }
}
