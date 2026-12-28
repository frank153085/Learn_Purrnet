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
            // Golden samples from 7dde70835. Only unused high bits of the last byte are masked.
            int id = 0;
            var position = new Vector3(1, 2, 3);
            var rotation = new Quaternion(.5f, .5f, -.5f, .5f);
            Check(id++, 42, "00-54-00-00-00-02", new SetBool { nameHash = 42, value = true });
            Check(id++, 49, "01-FF-01-00-40-7F-00", new SetFloat { paramIndexPlusOne = 256, value = 1.25f });
            Check(id++, 73, "02-54-00-00-00-E6-FF-FF-FF-01", new SetInteger { nameHash = 42, value = -13 });
            Check(id++, 17, "03-01-00", new SetTrigger { paramIndexPlusOne = 1 });
            Check(id++, 40, "04-00-00-C0-3F", new SetSpeed { speed = 1.5f });
            Check(id++, 9, "05-01", new SetAnimatePhysics { value = true });
            Check(id++, 104, "06-00-00-00-40-00-00-80-3F-00-00-40-40", new SetBodyPosition { value = position });
            Check(id++, 136, "07-00-00-00-3F-00-00-00-3F-00-00-00-3F-00-00-00-BF", new SetBodyRotation { value = rotation });
            Check(id++, 10, "08-02", new SetCullingMode { value = AnimatorCullingMode.CullCompletely });
            Check(id++, 9, "09-01", new SetFireEvents { value = true });
            Check(id++, 40, "0A-00-00-90-40", new SetPlaybackTime { value = 4.5f });
            Check(id++, 104, "0B-00-00-00-40-00-00-80-3F-00-00-40-40", new SetRootPosition { value = position });
            Check(id++, 136, "0C-00-00-00-3F-00-00-00-3F-00-00-00-3F-00-00-00-BF", new SetRootRotation { value = rotation });
            Check(id++, 9, "0D-01", new SetStabilizeFeet { value = true });
            Check(id++, 10, "0E-02", new SetUpdateMode { value = AnimatorUpdateMode.UnscaledTime });
            Check(id++, 9, "0F-01", new SetApplyRootMotion { value = true });
            Check(id++, 40, "10-00-00-80-3E", new SetFeetPivotActive { value = .25f });
            Check(id++, 9, "11-01", new SetKeepAnimatorStateOnDisable { value = true });
            Check(id++, 9, "12-01", new SetWriteDefaultValuesOnDisable { value = true });
            Check(id++, 9, "13-01", new SetLogWarnings { value = true });
            Check(id++, 9, "14-01", new SetLayersAffectMassCenter { value = true });
            Check(id++, 41, "15-54-00-00-00-00", new ResetTrigger { nameHash = 42 });
            Check(id++, 104, "16-0C-00-00-00-03-00-00-00-00-00-00-3F", new Play_STATEHASH_LAYER_NORMALIZEDTIME { stateHash = 12, layer = 3, normalizedTime = .5f });
            Check(id++, 72, "17-0C-00-00-00-03-00-00-00", new Play_STATEHASH_LAYER { stateHash = 12, layer = 3 });
            Check(id++, 40, "18-0C-00-00-00", new PLAY_STATEHASH { stateHash = 12 });
            Check(id++, 8, "19", new Rebind());
            Check(id++, 40, "1A-00-00-00-3E", new UpdateWithDelta { delta = .125f });
            Check(id++, 168, "1B-0C-00-00-00-00-00-00-3F-03-00-00-00-00-00-00-40-00-00-80-40", new CrossFade_5 { stateHash = 12, normalizedTime = .5f, layer = 3, fixedTime = 2, fixedDuration = 4 });
            Check(id++, 136, "1C-0C-00-00-00-00-00-00-3F-03-00-00-00-00-00-80-40", new CrossFade_4 { stateHash = 12, normalizedTime = .5f, layer = 3, fixedDuration = 4 });
            Check(id++, 104, "1D-0C-00-00-00-00-00-00-3F-03-00-00-00", new CrossFade_3 { stateHash = 12, normalizedTime = .5f, layer = 3 });
            Check(id++, 72, "1E-0C-00-00-00-00-00-00-3F", new CrossFade_2 { stateHash = 12, normalizedTime = .5f });
            Check(id++, 364, "1F-00-00-00-40-00-00-80-3F-00-00-40-40-00-00-00-3F-00-00-00-3F-00-00-00-3F-00-00-00-BF-04-C0-01-E0-01-E0-01-E0-01-00-00-F4-01-00-00-FA-09", new MatchTarget
            {
                matchPosition = position, matchRotation = rotation, targetBodyPart = AvatarTarget.LeftHand,
                weightMask = new MatchTargetWeightMask(Vector3.one, .5f), startNormalizedTime = .25f,
                targetNormalizedTime = .75f, completeMatch = true
            });
            Check(id++, 9, "20-01", new InterruptMatchTarget { completeMatch = true });
            Check(id++, 48, "21-06-00-00-80-3E", new SetLayerWeight { layerIndex = 3, weight = .25f });
            Check(id++, 8, "22", new WriteDefaultValues());
            Check(id++, 8, "23", new ApplyBuiltinRootMotion());
            Check(id++, 104, "24-0C-00-00-00-03-00-00-00-00-00-00-3F", new PlayInFixedTime { stateHash = 12, layer = 3, fixedTime = .5f });
            Check(id++, 142, "25-07-00-00-C0-0F-00-00-C0-0F-00-00-C0-0F-00-00-C0-2F", new SetBoneLocalRotation { bone = HumanBodyBones.Spine, rotation = rotation });
            Check(id++, 106, "26-03-00-00-00-01-00-00-FE-00-00-00-01-01", new SetIKPosition { goal = AvatarIKGoal.RightHand, position = position });
            Check(id++, 138, "27-03-00-00-FC-00-00-00-FC-00-00-00-FC-00-00-00-FC-02", new SetIKRotation { goal = AvatarIKGoal.RightHand, rotation = rotation });
            Check(id++, 104, "28-00-00-00-40-00-00-80-3F-00-00-40-40", new SetLookAtPosition { position = position });
            Check(id++, 168, "29-00-00-00-3F-00-00-80-3E-00-00-40-3F-00-00-80-3F-00-00-00-3E", new SetLookAtWeight { weight = .5f, bodyWeight = .25f, headWeight = .75f, eyesWeight = 1, clampWeight = .125f });
            Check(id++, 168, "2A-0C-00-00-00-00-00-00-40-03-00-00-00-00-00-80-40-00-00-00-3F", new CrossFadeInFixedTime { stateHash = 12, fixedTime = 2, layer = 3, fixedDuration = 4, normalizedTime = .5f });
            Check(id++, 106, "2B-03-00-00-00-01-00-00-FE-00-00-00-01-01", new SetIKHintPosition { hint = AvatarIKHint.RightElbow, position = position });
            Check(id++, 42, "2C-03-00-00-FC-00", new SetIKPositionWeight { goal = AvatarIKGoal.RightHand, value = .5f });
            Check(id++, 42, "2D-03-00-00-FA-00", new SetIKRotationWeight { goal = AvatarIKGoal.RightHand, value = .25f });
            Check(id++, 42, "2E-03-00-00-FD-00", new SetIKHintPositionWeight { hint = AvatarIKHint.RightElbow, value = .75f });
            Check(id++, 9, "2F-00", new SetRuntimeAnimatorController());
            Check(id++, 9, "30-00", new SetAvatar());
            Check(id++, 43, "31-04-00-00-FA-01", new SetTarget { targetIndex = AvatarTarget.LeftHand, targetNormalizedTime = .75f });
            Check(id++, 8, "32", new StartPlayback());
            Check(id++, 8, "33", new StopPlayback());
            Assert.AreEqual(Enum.GetValues(typeof(NetAnimatorAction)).Length, id);
        }

        private static void Check<T>(int id, int bitCount, string hex, T action) where T : struct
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
                Assert.AreEqual(bitCount, end, expected.ToString());
                var bytes = bits.ToByteData().span.ToArray();
                if ((end & 7) != 0)
                    bytes[bytes.Length - 1] &= (byte)((1 << (end & 7)) - 1);
                Assert.AreEqual(hex, BitConverter.ToString(bytes), expected.ToString());
                bits.ResetPositionAndMode(true);
                var received = default(NetAnimatorRPC);
                received.Serialize(bits);
                Assert.AreEqual(1, writes, expected.ToString());
                Assert.AreEqual(1, reads, expected.ToString());
                Assert.AreEqual(end, bits.positionInBits, expected.ToString());
                Assert.AreEqual(sent, received, expected.ToString());
                if (action is SetSpeed or SetCullingMode or SetFireEvents or SetUpdateMode or SetLogWarnings)
                    CheckAnimatorProperties(received);
            }
            finally
            {
                Packer<T>.WriteFunc = write;
                Packer<T>.ReadFunc = read;
            }
        }

        private static void CheckAnimatorProperties(NetAnimatorRPC command)
        {
            var go = new GameObject("Animator dispatch");
            try
            {
                var animator = go.AddComponent<Animator>();
                animator.speed = 1f;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animator.fireEvents = false;
                animator.updateMode = AnimatorUpdateMode.Normal;
                animator.logWarnings = false;

                command.Apply(animator);
                var type = command.type;
                Assert.AreEqual(type == NetAnimatorAction.SetSpeed ? 1.5f : 1f, animator.speed);
                Assert.AreEqual(type == NetAnimatorAction.SetCullingMode
                    ? AnimatorCullingMode.CullCompletely : AnimatorCullingMode.AlwaysAnimate, animator.cullingMode);
                Assert.AreEqual(type == NetAnimatorAction.SetFireEvents, animator.fireEvents);
                Assert.AreEqual(type == NetAnimatorAction.SetUpdateMode
                    ? AnimatorUpdateMode.UnscaledTime : AnimatorUpdateMode.Normal, animator.updateMode);
                Assert.AreEqual(type == NetAnimatorAction.SetLogWarnings, animator.logWarnings);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }
    }
}
#endif
