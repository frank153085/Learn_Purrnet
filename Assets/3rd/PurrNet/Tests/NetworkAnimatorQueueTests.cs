#if UNITY_ANIMATION
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class NetworkAnimatorQueueTests : NetworkAnimationServerFixture
    {
        private NetworkAnimator _network;

        private void SpawnAnimator()
        {
            _network = CreateSubject<NetworkAnimator>();
            var animator = _network.gameObject.AddComponent<Animator>();
            animator.enabled = false;
            _network.SetAnimator(animator);
            Spawn(7210);
        }

        // Inspect the generated outgoing RPC before transport delivery. The original packer's
        // cursor and the queue's pooled storage stay under the sender's ownership.
        private List<NetAnimatorRPC> Flush(params NetAnimatorAction[] expected)
        {
            var sent = new List<NetAnimatorRPC>();
            int batches = 0;
            void Capture(RPCSignature signature, ref BitPacker payload)
            {
                if (signature.rpcName != "ApplyActionsOnObservers")
                    return;

                batches++;
                using var reader = BitPackerPool.Get(new ByteData(payload.buffer, 0, payload.positionInBytes));
                using var batch = Packer<NetAnimatorActionBatch>.Read(reader);
                for (int i = 0; i < batch.actions.Count; i++)
                    sent.Add(batch.actions[i]);
            }

            RPCModule.onPreProcessRpc += Capture;
            try
            {
                _network.FlushImmediately();
            }
            finally
            {
                RPCModule.onPreProcessRpc -= Capture;
            }

            Assert.AreEqual(expected.Length == 0 ? 0 : 1, batches);
            CollectionAssert.AreEqual(expected, sent.ConvertAll(action => action.type));
            return sent;
        }

        [Test]
        public void NestedFlushCannotConsumeNextBatchOrMutateTheSendingBatch()
        {
            var queue = new AnimatorCommandQueue();
            try
            {
                queue.ReplaceLastOrAppend(new NetAnimatorRPC(new SetInteger { nameHash = 1, value = 11 }));
                Assert.IsTrue(queue.TryBeginSend(out var current));
                using (current)
                {
                    queue.ReplaceLastOrAppend(new NetAnimatorRPC(new SetInteger { nameHash = 1, value = 22 }));
                    Assert.IsFalse(queue.TryBeginSend(out _));
                    Assert.AreEqual(1, current.actions.Count);
                    Assert.AreEqual(11, current.actions[0]._integer.value);
                    queue.EndSend();
                }
                Assert.IsTrue(queue.TryBeginSend(out var next));
                using (next)
                {
                    Assert.AreEqual(1, next.actions.Count);
                    Assert.AreEqual(22, next.actions[0]._integer.value);
                    queue.EndSend();
                }
                Assert.IsFalse(queue.TryBeginSend(out _));
            }
            finally
            {
                queue.Dispose();
            }
        }

        [Test]
        public void OnlyIkCommandsWaitForTheAnimatorCallback()
        {
            var ik = AnimatorIkState.Create();
            Assert.IsFalse(ik.Remember(new NetAnimatorRPC(new SetSpeed { speed = 2f })));
            Assert.IsTrue(ik.Remember(new NetAnimatorRPC(new SetIKPosition { goal = AvatarIKGoal.LeftFoot })));
            Assert.IsTrue(ik.Remember(new NetAnimatorRPC(new SetBodyRotation { value = Quaternion.identity })));
            Assert.IsTrue(ik.Remember(new NetAnimatorRPC(new SetBoneLocalRotation { bone = HumanBodyBones.Head })));
        }

        [Test]
        public void TargetedAndBroadcastSnapshotsShareOneCatchUpWhenTheAnimatorIsEnabled()
        {
            SpawnAnimator();
            var target = new PlayerID(22, false);
            _network.TryAddObserver(target);
            var routes = new List<string>();
            void Capture(RPCSignature signature, ref BitPacker payload) => routes.Add(signature.rpcName);
            RPCModule.onPreProcessRpc += Capture;
            try
            {
                _network.Reconcile(target);
                _network.Reconcile();
                _network.OnTick(.05f);
                CollectionAssert.AreEqual(new[] { "ReconcileState", "ApplyActionsOnObservers" }, routes);

                routes.Clear();
                _network.GetComponent<Animator>().enabled = true;
                _network.OnTick(.05f);
                _network.OnTick(.05f);
                CollectionAssert.AreEqual(new[] { "ApplyActionsOnObservers" }, routes);
            }
            finally
            {
                RPCModule.onPreProcessRpc -= Capture;
            }
        }

        [Test]
        public void BatchKeepsTheLastWritePerTypeAndKeyInOrderOfLastOccurrence()
        {
            SpawnAnimator();
            _network.SetFloat(10, 1f);
            _network.SetFloat(10, 2f);
            _network.SetFloat(11, 3f);
            _network.SetBool(10, true);
            _network.SetInteger(10, 4);
            _network.SetLayerWeight(1, 0.25f);
            _network.speed = 0.5f;
            _network.SetBool(10, false);
            _network.SetFloat(10, 7f);
            _network.SetLayerWeight(2, 0.5f);
            _network.SetLayerWeight(1, 0.75f);
            _network.SetInteger(10, 8);
            _network.speed = 2f;

            var sent = Flush(NetAnimatorAction.SetFloat, NetAnimatorAction.SetBool, NetAnimatorAction.SetFloat,
                NetAnimatorAction.SetLayerWeight, NetAnimatorAction.SetLayerWeight, NetAnimatorAction.SetInteger,
                NetAnimatorAction.SetSpeed);
            Assert.AreEqual(11, sent[0]._float.nameHash);
            Assert.AreEqual(3f, sent[0]._float.value);
            Assert.IsFalse(sent[1]._bool.value);
            Assert.AreEqual(10, sent[2]._float.nameHash);
            Assert.AreEqual(7f, sent[2]._float.value);
            Assert.AreEqual(2, sent[3]._setLayerWeight.layerIndex.value);
            Assert.AreEqual(1, sent[4]._setLayerWeight.layerIndex.value);
            Assert.AreEqual(0.75f, sent[4]._setLayerWeight.weight);
            Assert.AreEqual(8, sent[5]._integer.value);
            Flush();
        }

        [Test]
        public void OnlyAdjacentDuplicateResetsCollapseButRepeatedSetsCollapseAcrossTheBatch()
        {
            SpawnAnimator();
            _network.SetTrigger(1);
            _network.ResetTrigger(1);
            _network.ResetTrigger(1);
            _network.SetTrigger(2);
            _network.ResetTrigger(1);
            _network.SetTrigger(1);
            _network.SetTrigger(1);
            var sent = Flush(NetAnimatorAction.ResetTrigger, NetAnimatorAction.SetTrigger,
                NetAnimatorAction.ResetTrigger, NetAnimatorAction.SetTrigger);
            Assert.AreEqual(1, sent[0]._resetTrigger.nameHash);
            Assert.AreEqual(2, sent[1]._trigger.nameHash);
            Assert.AreEqual(1, sent[2]._resetTrigger.nameHash);
            Assert.AreEqual(1, sent[3]._trigger.nameHash);
        }

        [Test]
        public void RebindingTheAnimatorAndClearingItsControllerKeepPendingActions()
        {
            SpawnAnimator();
            _network.SetBool(10, true);
            var replacement = new GameObject("Replacement");
            replacement.transform.SetParent(_network.transform, false);
            var animator = replacement.AddComponent<Animator>();
            animator.enabled = false;
            _network.SetAnimator(animator);
            _network.runtimeAnimatorController = null;
            _network.runtimeAnimatorController = null;
            _network.SetFloat(15, 4f);
            _network.runtimeAnimatorController = null;
            Flush(NetAnimatorAction.SetBool, NetAnimatorAction.SetRuntimeAnimatorController,
                NetAnimatorAction.SetFloat, NetAnimatorAction.SetRuntimeAnimatorController);
        }

        [Test]
        public void PoolResetRetainsPendingActionsUntilAFlushOrNonControllerTick()
        {
            SpawnAnimator();
            _network.SetInteger(1, 5);
            _network.ResetIdentity();
            Spawn(7211);
            var sent = Flush(NetAnimatorAction.SetInteger);
            Assert.AreEqual(5, sent[0]._integer.value);

            _network.SetInteger(2, 7);
            _network.ResetIdentity();
            _network.OnTick(0.02f);
            Spawn(7212);
            Flush();
            _network.SetInteger(3, 9);
            sent = Flush(NetAnimatorAction.SetInteger);
            Assert.AreEqual(9, sent[0]._integer.value);
        }
    }
}
#endif
