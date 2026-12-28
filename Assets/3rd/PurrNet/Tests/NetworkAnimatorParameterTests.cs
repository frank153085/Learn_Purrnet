#if UNITY_EDITOR && UNITY_ANIMATION
using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Packing;
using PurrNet.Pooling;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class NetworkAnimatorParameterTests
    {
        private readonly List<string> _paths = new();
        private NetworkAnimator _network;
        private Animator _animator;

        [SetUp]
        public void SetUp()
        {
            var go = new GameObject("Animator parameters");
            _animator = go.AddComponent<Animator>();
            _network = go.AddComponent<NetworkAnimator>();
            _animator.runtimeAnimatorController = CreateController("Flag");
            _animator.Update(0f);
            _network.SetAnimator(_animator);
        }

        private AnimatorController CreateController(string flag)
        {
            string path = "Assets/PurrNetTest_" + Guid.NewGuid().ToString("N") + ".controller";
            _paths.Add(path);
            var controller = AnimatorController.CreateAnimatorControllerAtPath(path);
            controller.AddParameter(flag, AnimatorControllerParameterType.Bool);
            controller.AddParameter("Speed", AnimatorControllerParameterType.Float);
            controller.AddParameter("Count", AnimatorControllerParameterType.Int);
            controller.AddParameter("Fire", AnimatorControllerParameterType.Trigger);
            var machine = controller.layers[0].stateMachine;
            var idle = machine.AddState("Idle");
            var fired = machine.AddState("Fired");
            machine.defaultState = idle;
            var transition = idle.AddTransition(fired);
            transition.hasExitTime = false;
            transition.duration = 0f;
            transition.AddCondition(AnimatorConditionMode.If, 0f, "Fire");
            controller.AddLayer("Overlay");
            controller.layers[1].stateMachine.AddState("OverlayIdle");
            return controller;
        }

        [TearDown]
        public void TearDown()
        {
            if (_animator)
                Object.DestroyImmediate(_animator.gameObject);
            foreach (string path in _paths)
                AssetDatabase.DeleteAsset(path);
            _paths.Clear();
        }

        private void Receive(params NetAnimatorRPC[] updates)
        {
            using var actions = DisposableList<NetAnimatorRPC>.Create();
            foreach (var update in updates)
                actions.Add(update);
            var batch = new NetAnimatorActionBatch { actions = actions };
            typeof(NetworkAnimator).GetMethod("ExecuteBatch", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(_network, new object[] { batch });
        }

        [Test]
        public void DisabledParametersSeparateLocalStateFromOutgoingCommands()
        {
            _animator.enabled = false;
            var parameters = AnimatorParameterState.Create();
            var queue = new AnimatorCommandQueue();
            try
            {
                int flag = Animator.StringToHash("Flag");
                int speed = Animator.StringToHash("Speed");
                parameters.WriteBool(_animator, flag, true, false, ref queue);
                Assert.IsFalse(queue.hasActions);
                parameters.WriteFloat(_animator, speed, 3.5f, true, ref queue, .2f, .1f);
                Assert.IsTrue(queue.TryBeginSend(out var batch));
                using (batch)
                {
                    Assert.AreEqual(1, batch.actions.Count);
                    Assert.AreEqual(NetAnimatorAction.SetFloat, batch.actions[0].type);
                    Assert.AreEqual(3.5f, batch.actions[0]._float.value);
                    queue.EndSend();
                }

                _animator.enabled = true;
                parameters.ApplyPending(_animator);
                Assert.IsTrue(_animator.GetBool(flag));
                Assert.AreEqual(3.5f, _animator.GetFloat(speed));
            }
            finally
            {
                queue.Dispose();
            }
        }

        [Test]
        public void DecodedActionsApplyTheSelectedValuesToTheAnimator()
        {
            NetworkManager.CallAllRegisters();
            var actions = new[]
            {
                new NetAnimatorRPC(new SetBool { nameHash = Animator.StringToHash("Flag"), value = true }),
                new NetAnimatorRPC(new SetFloat { nameHash = Animator.StringToHash("Speed"), value = .75f }),
                new NetAnimatorRPC(new SetInteger { nameHash = Animator.StringToHash("Count"), value = 17 }),
                new NetAnimatorRPC(new SetLayerWeight { layerIndex = 1, weight = .25f }),
                new NetAnimatorRPC(new SetSpeed { speed = 1.5f }),
                new NetAnimatorRPC(new Play_STATEHASH_LAYER
                    { stateHash = Animator.StringToHash("Base Layer.Fired"), layer = 0 })
            };
            using var bits = BitPackerPool.Get();
            foreach (var action in actions)
                Packer<NetAnimatorRPC>.Write(bits, action);
            bits.ResetPositionAndMode(true);
            for (int i = 0; i < actions.Length; i++)
                Packer<NetAnimatorRPC>.Read(bits).Apply(_animator);

            _animator.Update(0f);
            Assert.IsTrue(_animator.GetBool("Flag"));
            Assert.AreEqual(.75f, _animator.GetFloat("Speed"));
            Assert.AreEqual(17, _animator.GetInteger("Count"));
            Assert.AreEqual(.25f, _animator.GetLayerWeight(1));
            Assert.AreEqual(1.5f, _animator.speed);
            Assert.AreEqual(Animator.StringToHash("Fired"), _animator.GetCurrentAnimatorStateInfo(0).shortNameHash);
        }

        [Test]
        public void ExcludedParametersRemainLocalWithoutAuthorityAndReplayAfterEnable()
        {
            _network.dontSyncParameters.AddRange(new[] { "Flag", "Speed" });
            _network.SetAnimator(_animator);
            _animator.enabled = false;
            _network.SetBool("Flag", true);
            _network.SetFloat("Speed", 3.5f, .2f, .05f);
            _network.SetInteger("Count", 11);
            Assert.IsTrue(_network.GetBool("Flag"));
            Assert.AreEqual(3.5f, _network.GetFloat("Speed"));

            _animator.enabled = true;
            _network.OnTick(.05f);
            Assert.IsTrue(_animator.GetBool("Flag"));
            Assert.AreEqual(3.5f, _animator.GetFloat("Speed"));
            Assert.AreEqual(0, _animator.GetInteger("Count"));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void InactiveReceiverRetainsValuesAndLastTriggerAction(bool fire)
        {
            int hash = Animator.StringToHash("Fire");
            _animator.enabled = false;
            Receive(new NetAnimatorRPC(new SetInteger { paramIndexPlusOne = 3, value = 42 }),
                new NetAnimatorRPC(new SetFloat { nameHash = Animator.StringToHash("Speed"), value = 1.25f }),
                new NetAnimatorRPC(new SetLayerWeight { layerIndex = 1, weight = .75f }),
                new NetAnimatorRPC(new SetTrigger { nameHash = hash }),
                new NetAnimatorRPC(new ResetTrigger { nameHash = hash }));
            if (fire)
                Receive(new NetAnimatorRPC(new SetTrigger { paramIndexPlusOne = 4 }));

            Assert.AreEqual(42, _network.GetInteger("Count"));
            Assert.AreEqual(1.25f, _network.GetFloat("Speed"));
            Assert.AreEqual(.75f, _network.GetLayerWeight(1));
            _animator.enabled = true;
            _network.OnTick(.05f);
            Assert.AreEqual(42, _animator.GetInteger("Count"));
            Assert.AreEqual(.75f, _animator.GetLayerWeight(1));
            _animator.Update(.05f);
            _animator.Update(.05f);
            Assert.AreEqual(Animator.StringToHash(fire ? "Fired" : "Idle"),
                _animator.GetCurrentAnimatorStateInfo(0).shortNameHash);
        }

        [Test]
        public void ChangingOnlyTheControllerPreservesPendingParameters()
        {
            _animator.enabled = false;
            Receive(new NetAnimatorRPC(new SetInteger { paramIndexPlusOne = 3, value = 42 }));
            _animator.runtimeAnimatorController = CreateController("Other");
            _animator.enabled = true;
            _animator.Update(0f);
            _network.OnTick(.05f);
            Assert.AreEqual(42, _animator.GetInteger("Count"));
        }

        [Test]
        public void RebindingDiscardsPendingParametersAndTriggers()
        {
            _animator.enabled = false;
            Receive(new NetAnimatorRPC(new SetInteger { paramIndexPlusOne = 3, value = 42 }),
                new NetAnimatorRPC(new SetTrigger { paramIndexPlusOne = 4 }));
            _network.SetAnimator(null);
            _network.SetAnimator(_animator);
            _animator.enabled = true;
            _network.OnTick(.05f);
            _animator.Update(.05f);
            _animator.Update(.05f);
            Assert.AreEqual(0, _animator.GetInteger("Count"));
            Assert.AreEqual(Animator.StringToHash("Idle"), _animator.GetCurrentAnimatorStateInfo(0).shortNameHash);
        }

        [Test]
        public void ControllerSwapWithSameParameterCountUsesNewIndexAndIgnoresBadReferences()
        {
            var next = CreateController("Other");
            Receive(new NetAnimatorRPC(new SetRuntimeAnimatorController { controller = next }),
                new NetAnimatorRPC(new SetBool { paramIndexPlusOne = 1, value = true }),
                new NetAnimatorRPC(new SetBool
                {
                    paramIndexPlusOne = 99, nameHash = Animator.StringToHash("Other"), value = false
                }));
            Assert.IsTrue(_animator.GetBool("Other"));
        }
    }
}
#endif
