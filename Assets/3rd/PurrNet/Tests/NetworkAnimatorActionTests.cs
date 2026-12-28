#if UNITY_ANIMATION
using System;
using NUnit.Framework;
using PurrNet.Packing;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class NetworkAnimatorActionTests
    {
        [OneTimeSetUp]
        public void RegisterPackers() => NetworkManager.CallAllRegisters();

        [Test]
        public void EveryWireIdUsesItsOwnConstructorWriterAndReader()
        {
            // Keep this list independent of the enum. Reordering two existing IDs breaks old peers.
            int id = 0;
            var position = new Vector3(1, 2, 3);
            var rotation = new Quaternion(.5f, .5f, -.5f, .5f);
            Check(id++, new SetBool { nameHash = 42, value = true });
            Check(id++, new SetFloat { paramIndexPlusOne = 256, value = 1.25f });
            Check(id++, new SetInteger { nameHash = 42, value = -13 });
            Check(id++, new SetTrigger { paramIndexPlusOne = 1 });
            Check(id++, new SetSpeed { speed = 1.5f });
            Check(id++, new SetAnimatePhysics { value = true });
            Check(id++, new SetBodyPosition { value = position });
            Check(id++, new SetBodyRotation { value = rotation });
            Check(id++, new SetCullingMode { value = AnimatorCullingMode.CullCompletely });
            Check(id++, new SetFireEvents { value = true });
            Check(id++, new SetPlaybackTime { value = 4.5f });
            Check(id++, new SetRootPosition { value = position });
            Check(id++, new SetRootRotation { value = rotation });
            Check(id++, new SetStabilizeFeet { value = true });
            Check(id++, new SetUpdateMode { value = AnimatorUpdateMode.UnscaledTime });
            Check(id++, new SetApplyRootMotion { value = true });
            Check(id++, new SetFeetPivotActive { value = .25f });
            Check(id++, new SetKeepAnimatorStateOnDisable { value = true });
            Check(id++, new SetWriteDefaultValuesOnDisable { value = true });
            Check(id++, new SetLogWarnings { value = true });
            Check(id++, new SetLayersAffectMassCenter { value = true });
            Check(id++, new ResetTrigger { nameHash = 42 });
            Check(id++, new Play_STATEHASH_LAYER_NORMALIZEDTIME { stateHash = 12, layer = 3, normalizedTime = .5f });
            Check(id++, new Play_STATEHASH_LAYER { stateHash = 12, layer = 3 });
            Check(id++, new PLAY_STATEHASH { stateHash = 12 });
            Check(id++, new Rebind());
            Check(id++, new UpdateWithDelta { delta = .125f });
            Check(id++, new CrossFade_5 { stateHash = 12, normalizedTime = .5f, layer = 3, fixedTime = 2, fixedDuration = 4 });
            Check(id++, new CrossFade_4 { stateHash = 12, normalizedTime = .5f, layer = 3, fixedDuration = 4 });
            Check(id++, new CrossFade_3 { stateHash = 12, normalizedTime = .5f, layer = 3 });
            Check(id++, new CrossFade_2 { stateHash = 12, normalizedTime = .5f });
            Check(id++, new MatchTarget
            {
                matchPosition = position, matchRotation = rotation, targetBodyPart = AvatarTarget.LeftHand,
                weightMask = new MatchTargetWeightMask(Vector3.one, .5f), startNormalizedTime = .25f,
                targetNormalizedTime = .75f, completeMatch = true
            });
            Check(id++, new InterruptMatchTarget { completeMatch = true });
            Check(id++, new SetLayerWeight { layerIndex = 3, weight = .25f });
            Check(id++, new WriteDefaultValues());
            Check(id++, new ApplyBuiltinRootMotion());
            Check(id++, new PlayInFixedTime { stateHash = 12, layer = 3, fixedTime = .5f });
            Check(id++, new SetBoneLocalRotation { bone = HumanBodyBones.Spine, rotation = rotation });
            Check(id++, new SetIKPosition { goal = AvatarIKGoal.RightHand, position = position });
            Check(id++, new SetIKRotation { goal = AvatarIKGoal.RightHand, rotation = rotation });
            Check(id++, new SetLookAtPosition { position = position });
            Check(id++, new SetLookAtWeight { weight = .5f, bodyWeight = .25f, headWeight = .75f, eyesWeight = 1, clampWeight = .125f });
            Check(id++, new CrossFadeInFixedTime { stateHash = 12, fixedTime = 2, layer = 3, fixedDuration = 4, normalizedTime = .5f });
            Check(id++, new SetIKHintPosition { hint = AvatarIKHint.RightElbow, position = position });
            Check(id++, new SetIKPositionWeight { goal = AvatarIKGoal.RightHand, value = .5f });
            Check(id++, new SetIKRotationWeight { goal = AvatarIKGoal.RightHand, value = .25f });
            Check(id++, new SetIKHintPositionWeight { hint = AvatarIKHint.RightElbow, value = .75f });
            Check(id++, new SetRuntimeAnimatorController());
            Check(id++, new SetAvatar());
            Check(id++, new SetTarget { targetIndex = AvatarTarget.LeftHand, targetNormalizedTime = .75f });
            Check(id++, new StartPlayback());
            Check(id++, new StopPlayback());
            Assert.AreEqual(Enum.GetValues(typeof(NetAnimatorAction)).Length, id);
        }

        private static void Check<T>(int id, T action) where T : struct
        {
            var expected = (NetAnimatorAction)id;
            var sent = (NetAnimatorRPC)Activator.CreateInstance(typeof(NetAnimatorRPC), action);
            Assert.AreEqual(typeof(T).Name, expected.ToString());
            Assert.AreEqual(expected, sent.type);

            // Empty commands and null asset references can have identical bits. Observe the
            // selected codec as well as the value, delegating to the real generated packers.
            var write = Packer<T>.WriteFunc;
            var read = Packer<T>.ReadFunc;
            int writes = 0, reads = 0;
            using var bits = BitPackerPool.Get();
            try
            {
                Packer<T>.WriteFunc = (stream, value) =>
                {
                    writes++;
                    Assert.AreEqual(action, value, expected.ToString());
                    write(stream, value);
                };
                Packer<T>.ReadFunc = (BitPacker stream, ref T value) =>
                {
                    reads++;
                    read(stream, ref value);
                };
                sent.Serialize(bits);
                int end = bits.positionInBits;
                bits.ResetPositionAndMode(true);
                var received = default(NetAnimatorRPC);
                received.Serialize(bits);
                Assert.AreEqual(1, writes, expected.ToString());
                Assert.AreEqual(1, reads, expected.ToString());
                Assert.AreEqual(end, bits.positionInBits, expected.ToString());
                Assert.AreEqual(sent, received, expected.ToString());
            }
            finally
            {
                Packer<T>.WriteFunc = write;
                Packer<T>.ReadFunc = read;
            }
        }
    }
}
#endif
