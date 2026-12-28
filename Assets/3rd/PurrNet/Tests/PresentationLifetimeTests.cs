using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class PresentationLifetimeTests : NetworkAnimationServerFixture
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

#if UNITY_ANIMATION
        private NetworkAnimator CreateAnimator()
        {
            var network = CreateSubject<NetworkAnimator>();
            var animator = network.gameObject.AddComponent<Animator>();
            animator.enabled = false;
            network.SetAnimator(animator);
            Spawn(7300);
            return network;
        }

        private static NetAnimatorRPC[] ReadBatch(BitPacker payload)
        {
            using var reader = BitPackerPool.Get(new ByteData(payload.buffer, 0, payload.positionInBytes));
            using var batch = Packer<NetAnimatorActionBatch>.Read(reader);
            return batch.actions.list.ToArray();
        }

        [Test]
        public void WritesDuringRpcPreprocessingSurviveNestedFlush()
        {
            var network = CreateAnimator();
            var batches = new List<NetAnimatorRPC[]>();
            void Capture(RPCSignature signature, ref BitPacker payload)
            {
                if (signature.rpcName != "ApplyActionsOnObservers") return;
                batches.Add(ReadBatch(payload));
                if (batches.Count != 1) return;
                network.SetInteger(1, 8);
                network.FlushImmediately();
            }

            RPCModule.onPreProcessRpc += Capture;
            try
            {
                network.SetInteger(1, 4);
                network.FlushImmediately();
                Assert.AreEqual(1, batches.Count);
                network.FlushImmediately();
                network.FlushImmediately();
                Assert.AreEqual(2, batches.Count);
                Assert.AreEqual((1, 1), (batches[0].Length, batches[1].Length));
                Assert.AreEqual(4, batches[0][0]._integer.value);
                Assert.AreEqual(8, batches[1][0]._integer.value);
            }
            finally { RPCModule.onPreProcessRpc -= Capture; }
        }

        [Test]
        public void InterleavedParameterKeysKeepTheirLastWrittenOrder()
        {
            var network = CreateAnimator();
            NetAnimatorRPC[] sent = null;
            void Capture(RPCSignature signature, ref BitPacker payload)
            {
                if (signature.rpcName == "ApplyActionsOnObservers") sent = ReadBatch(payload);
            }
            RPCModule.onPreProcessRpc += Capture;
            try
            {
                for (int i = 0; i < 132; ++i)
                {
                    network.SetInteger(i % 13, i);
                    network.SetBool(i % 13, i % 2 == 0);
                }
                network.FlushImmediately();
                Assert.AreEqual(26, sent.Length);
                for (int i = 0; i < 13; ++i)
                {
                    int expected = 119 + i;
                    Assert.AreEqual(expected, sent[2 * i]._integer.value);
                    Assert.AreEqual(expected % 13, sent[2 * i]._integer.nameHash);
                    Assert.AreEqual(expected % 13, sent[2 * i + 1]._bool.nameHash);
                    Assert.AreEqual(expected % 2 == 0, sent[2 * i + 1]._bool.value);
                }
            }
            finally { RPCModule.onPreProcessRpc -= Capture; }
        }

        [Test]
        public void IkStateIsBoundedByGoalAndClearedSeparatelyFromOutgoingActions()
        {
            var network = CreateAnimator();
            var execute = typeof(NetworkAnimator).GetMethod("ExecuteBatch", Private);
            var ik = typeof(NetworkAnimator).GetField("_ik", Private).GetValue(network);
            var active = (IReadOnlyList<NetAnimatorRPC>)typeof(AnimatorIkState).GetField("_goals", Private).GetValue(ik);
            using var updates = DisposableList<NetAnimatorRPC>.Create();
            for (int i = 0; i < 32; i++)
                updates.Add(new NetAnimatorRPC(new SetIKPosition
                {
                    goal = i % 2 == 0 ? AvatarIKGoal.LeftHand : AvatarIKGoal.RightHand,
                    position = Vector3.up * i
                }));
            var batch = new NetAnimatorActionBatch { actions = updates };
            execute.Invoke(network, new object[] { batch });
            execute.Invoke(network, new object[] { batch });
            Assert.AreEqual(2, active.Count);
            Assert.AreEqual(Vector3.up * 30, active[0]._setIKPosition.position);
            Assert.AreEqual(Vector3.up * 31, active[1]._setIKPosition.position);
            Assert.AreEqual(AvatarIKGoal.LeftHand, active[0]._setIKPosition.goal);
            Assert.AreEqual(AvatarIKGoal.RightHand, active[1]._setIKPosition.goal);

            network.SetInteger(42, 17);
            network.ResetIdentity();
            Assert.IsEmpty(active);
            Spawn(7300);

            NetAnimatorRPC[] sent = null;
            void Capture(RPCSignature signature, ref BitPacker payload)
            {
                if (signature.rpcName == "ApplyActionsOnObservers") sent = ReadBatch(payload);
            }
            RPCModule.onPreProcessRpc += Capture;
            try
            {
                network.FlushImmediately();
                Assert.AreEqual(1, sent.Length);
                Assert.AreEqual(NetAnimatorAction.SetInteger, sent[0].type);
                Assert.AreEqual(42, sent[0]._integer.nameHash);
                Assert.AreEqual(17, sent[0]._integer.value);
            }
            finally { RPCModule.onPreProcessRpc -= Capture; }
        }

        [Test]
        public void UnboundAnimatorSafelyDefersReconciliation()
        {
            var network = CreateAnimator();
            network.SetAnimator(null);
            network.Reconcile();
            network.Reconcile(new PlayerID(22, false));
            network.ReconcileAnimationTime();
            network.OnTick(.05f);
        }
#endif

        private static Transform MakeBone(NetworkBones bones, int id)
        {
            var child = new GameObject("Transient bone").transform;
            child.SetParent(bones.transform, false);
            child.localPosition = Vector3.right * id;
            return child;
        }

        [Test]
        public void MissingRendererEntriesAreSkippedAndDestroyedSlotsDoNotRenumberSurvivors()
        {
            var bones = CreateSubject<NetworkBones>();
            var first = MakeBone(bones, 1);
            var second = MakeBone(bones, 2);
            var renderer = bones.gameObject.AddComponent<SkinnedMeshRenderer>();
            renderer.bones = new Transform[] { first, null, second, first };
            bones.extraBones = new[] { second };
            Spawn(7301);
            Assert.AreEqual(2, bones.boneCount);
            var rig = (NetworkBoneRig)typeof(NetworkBones).GetField("_rig", Private).GetValue(bones);
            uint key = rig[1].posKeyHash;
            Object.DestroyImmediate(first.gameObject);
            second.localPosition = Vector3.forward;
            rig.Capture();
            rig.Teleport();
            rig.Advance(.01f);
            Assert.AreEqual(2, rig.count);
            Assert.AreEqual(key, rig[1].posKeyHash);
            Assert.AreEqual(Vector3.forward, rig[1].localPosition);
            bones.ResetIdentity();
            Assert.AreEqual(0, bones.boneCount);
        }

        [Test]
        public void RangeEndCannotWrapBackIntoRig()
        {
            var bones = CreateSubject<NetworkBones>();
            bones.extraBones = new[] { MakeBone(bones, 1) };
            Spawn(7302);
            var validate = typeof(NetworkBones).GetMethod("ValidateBoneRange", Private);
            LogAssert.Expect(LogType.Error, new Regex("bone set mismatch, peer synced bones 4294967295..4294967297"));
            Assert.IsFalse((bool)validate.Invoke(bones, new object[] { new PackedUInt(uint.MaxValue), new PackedUInt(2) }));
        }

        private int _packed;
        private readonly List<(uint start, uint count, int bytes)> _parts = new();

        private bool WriteLateChange(BitPacker packer, DeltaModule module, PlayerID player, BoneInfo bone, ref PackedUInt cache)
        {
            packer.WriteBits(1, 8);
            return ++_packed == 39;
        }

        private void Forward(PlayerID player, PackedUInt start, PackedUInt count, BitPacker packer) =>
            _parts.Add((start.value, count.value, packer.positionInBytes));

        [Test]
        public void LongUnchangedPrefixDoesNotOverflowFirstChangedPacket()
        {
            var bones = CreateSubject<NetworkBones>();
            var transforms = new Transform[39];
            for (int i = 0; i < transforms.Length; i++) transforms[i] = MakeBone(bones, i);
            bones.extraBones = transforms;
            Spawn(7303);
            _packed = 0;
            _parts.Clear();
            var pack = typeof(NetworkBones).GetMethod("Pack", Private);
            var parameters = pack.GetParameters();
            Delegate Bind(int index, string name) => Delegate.CreateDelegate(parameters[index].ParameterType,
                this, GetType().GetMethod(name, Private));
            pack.Invoke(bones, new object[] { default(PlayerID), 33, null, Bind(3, nameof(Forward)), Bind(4, nameof(WriteLateChange)) });
            CollectionAssert.AreEqual(new[] { (38u, 1u, 1) }, _parts);
        }

        [Test]
        public void ControllerTransitionSeedsInterpolationFromCurrentPose()
        {
            var bones = CreateSubject<NetworkBones>();
            var bone = MakeBone(bones, 3);
            bones.extraBones = new[] { bone };
            Spawn(7304);
            var rig = (NetworkBoneRig)typeof(NetworkBones).GetField("_rig", Private).GetValue(bones);
            rig.AddPosition(0, Vector3.left);
            rig.AddPosition(0, Vector3.back);
            bone.localPosition = Vector3.forward;
            bones.TriggerOnOwnerChanged(null, new PlayerID(59, false), true, false);
            rig.Advance(.02f);
            Assert.AreEqual(Vector3.forward, bone.localPosition);
        }

        private NetworkAudioSource CreateAudio()
        {
            var network = CreateSubject<NetworkAudioSource>();
            var source = network.gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            typeof(NetworkAudioSource).GetField("_audioSource", Private).SetValue(network, source);
            Spawn(7305);
            return network;
        }

        [Test]
        public void AudioPoolResetDoesNotReplayACommandOrCarryDirtyConfiguration()
        {
            var network = CreateAudio();
            var names = new List<string>();
            void Observe(RPCSignature signature, ref BitPacker payload) => names.Add(signature.rpcName);
            RPCModule.onPreProcessRpc += Observe;
            try
            {
                network.volume = .5f;
                network.Stop();
                CollectionAssert.AreEqual(new[] { "ApplyDeltaOnObserversReliable", "ApplyPlaybackCommandOnObservers" }, names);
                Assert.AreEqual(1, network.playbackCommandsSent);
                network.loop = true;
                network.ResetIdentity();
                Spawn(7306);
                names.Clear();
                network.OnTick(.05f);
                Assert.IsEmpty(names);
                Assert.AreEqual(0, network.playbackCommandsSent);
                network.Stop();
                network.OnTick(.05f);
                CollectionAssert.AreEqual(new[] { "ApplyPlaybackCommandOnObservers" }, names);
            }
            finally { RPCModule.onPreProcessRpc -= Observe; }
        }

        [Test]
        public void AudioChangesDuringFlushAreSentOnceOnTheNextTick()
        {
            var network = CreateAudio();
            var sent = new List<AudioDirtyFlags>();
            void Observe(RPCSignature signature, ref BitPacker payload)
            {
                if (signature.rpcName != "ApplyDeltaOnObservers") return;
                using var reader = BitPackerPool.Get(new ByteData(payload.buffer, 0, payload.positionInBytes));
                sent.Add(Packer<AudioSourceDelta>.Read(reader).flags);
                if (sent.Count == 1) network.pitch = .75f;
            }
            RPCModule.onPreProcessRpc += Observe;
            try
            {
                network.volume = .5f;
                network.OnTick(.05f);
                network.OnTick(.05f);
                network.OnTick(.05f);
                CollectionAssert.AreEqual(new[] { AudioDirtyFlags.Volume, AudioDirtyFlags.Pitch }, sent);
            }
            finally { RPCModule.onPreProcessRpc -= Observe; }
        }

        [Test]
        public void StopPacketCarriesNoTimestampAndClearsThePreviousCommandsTime()
        {
            using var stop = BitPackerPool.Get();
            using var tag = BitPackerPool.Get();
            var command = new AudioPlaybackCommand { type = AudioPlaybackCommandType.Stop, time = 11f };
            command.Write(stop);
            Packer<AudioPlaybackCommandType>.Write(tag, AudioPlaybackCommandType.Stop);
            Assert.AreEqual(tag.positionInBits, stop.positionInBits);
            stop.ResetPositionAndMode(true);
            command.type = AudioPlaybackCommandType.Play;
            command.Read(stop);
            Assert.AreEqual(AudioPlaybackCommandType.Stop, command.type);
            Assert.AreEqual(0f, command.time);
        }

        [Test]
        public void MissingAudioSourceDoesNotSendOrThrow()
        {
            var network = CreateSubject<NetworkAudioSource>();
            Spawn(7307);
            network.volume = .2f;
            network.Play();
            network.Stop();
            network.OnTick(.05f);
            Assert.AreEqual(0, network.playbackCommandsSent);
        }
    }
}
