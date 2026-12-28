using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Pooling;
using PurrNet.StateMachine;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Machine = PurrNet.StateMachine.StateMachine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class SyncListViewTests
    {
        [DontPack]
        private sealed class Sender : NetworkModule, ISyncSender<int>
        {
            public bool ownerAuth => false;
            public float sendIntervalInSeconds => 0;
            public readonly SyncDelivery<int> delivery = new();
            public readonly List<int> sent = new();
            public Action<int> onSend;
            public void SendChange(int change)
            {
                sent.Add(change);
                onSend?.Invoke(change);
            }
            public void SendSnapshot(PlayerID player) => sent.Add(-1);
            public void OnTick() => delivery.Flush(this, resend: true);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReentrantJoinWaitsForEveryDeltaAndRemovalCancelsItsSnapshot(bool remove)
        {
            var sender = new Sender();
            var queue = sender.delivery;
            var joining = new PlayerID(9, false);
            sender.onSend = value =>
            {
                if (value != 1) return;
                queue.CatchUp(sender, joining);
                queue.Enqueue(sender, 3, immediate: true);
                Assert.IsTrue(queue.waiting.HasAdmissionSnapshot(joining));
                if (remove) queue.waiting.Remove(joining);
            };
            queue.Enqueue(sender, 1);
            queue.Enqueue(sender, 2);
            sender.OnTick();
            CollectionAssert.AreEqual(remove ? new[] { 1, 2, 3 } : new[] { 1, 2, 3, -1 }, sender.sent);
            Assert.IsFalse(queue.waiting.pending);
            Assert.IsTrue(queue.TakeResend(sender));
            Assert.IsFalse(queue.TakeResend(sender));
        }

        [Test]
        public void CancellationDuringSendCannotConsumeWorkOrForceResendForReusedCollection()
        {
            var sender = new Sender();
            var queue = sender.delivery;
            sender.onSend = value =>
            {
                if (value != 1) return;
                queue.CatchUp(sender, new PlayerID(9, false));
                queue.Cancel(sender);
                queue.Enqueue(sender, 3);
            };
            queue.Enqueue(sender, 1);
            queue.Enqueue(sender, 2);
            sender.OnTick();
            CollectionAssert.AreEqual(new[] { 1 }, sender.sent);
            Assert.IsFalse(queue.waiting.pending);
            Assert.IsTrue(queue.hasChanges);
            queue.Flush(sender);
            CollectionAssert.AreEqual(new[] { 1, 3 }, sender.sent);
            Assert.IsFalse(queue.TakeResend(sender));
        }

        [Test]
        public void InputAndSnapshotOwnTheirContainersAndShareElements()
        {
            var element = new[] { 17 };
            var source = new List<int[]> { element };
            var sync = new SyncList<int[]>(source);
            int changes = 0;
            sync.onChanged += _ => changes++;
            var copy = sync.ToList();
            source.Clear();
            copy[0][0] = 42;
            copy.RemoveAt(0);
            Assert.AreEqual(1, sync.Count);
            Assert.AreSame(element, sync[0]);
            Assert.AreEqual(42, sync[0][0]);
            Assert.AreEqual(0, changes);
            sync.Clear();
            Assert.AreEqual(1, changes);
            sync.OnPoolReset();
            Assert.AreSame(element, sync[0]);
        }

        [Test]
        public void ReadOnlyViewTracksOperationsAndPoolResetWithoutAllowingWrites()
        {
            var sync = new SyncList<int>(new List<int> { 1 });
            var view = sync.list;
            Assert.AreSame(view, sync.list);
            Assert.Throws<NotSupportedException>(() => ((IList<int>)view).Add(2));
            Assert.Throws<NotSupportedException>(() => ((IList<int>)view)[0] = 8);
            sync.Insert(0, 2);
            sync[1] = 3;
            CollectionAssert.AreEqual(new[] { 2, 3 }, view);
            sync.RemoveAt(0);
            CollectionAssert.AreEqual(new[] { 3 }, view);
            sync.OnPoolReset();
            Assert.AreSame(view, sync.list);
            CollectionAssert.AreEqual(new[] { 1 }, view);
        }

        [Test]
        public void DeserializationBindsTheViewAndPoolBaselineToTheRestoredList()
        {
            var sync = new SyncList<int>(new List<int> { 1 });
            Assert.AreEqual(1, sync.list[0]);
            JsonUtility.FromJsonOverwrite("{\"_list\":[7,9]}", sync);
            var restored = sync.list;
            CollectionAssert.AreEqual(new[] { 7, 9 }, restored);
            sync.Clear();
            Assert.IsEmpty(restored);
            sync.OnPoolReset();
            CollectionAssert.AreEqual(new[] { 7, 9 }, restored);
        }
    }

    public sealed class SyncListStateMachineTests
    {
        private const int Prefab = 84;
        private const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;

        [DontPack]
        private sealed class Node : StateNode<int>
        {
            internal Machine boundTo => machine;
            internal int entries, exits, serverExits;
            internal int lastData;
            internal Action onExit;
            public override void Enter() => entries++;
            public override void Enter(int data)
            {
                lastData = data;
                entries++;
            }
            public override void Exit()
            {
                exits++;
                var callback = onExit;
                onExit = null;
                callback?.Invoke();
            }
            public override void Exit(bool asServer)
            {
                if (asServer) serverExits++;
            }
        }

        private bool _background;
        private NetworkManager _manager;
        private NetworkPrefabs _prefabs;
        private NetworkRules _rules;
        private HierarchyV2 _server;
        private Machine _machine;
        private List<StateNode> _configured;
        private Node _initial, _extra, _middle;

        [UnitySetUp]
        public IEnumerator StartServer()
        {
            _background = Application.runInBackground;
            var server = new GameObject("State list server");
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
            _initial = CreateNode("Initial");
            _extra = CreateNode("Extra");
        }

        private Node CreateNode(string name)
        {
            var go = new GameObject(name);
            go.SetActive(false);
            var node = go.AddComponent<Node>();
            node.RecalculateDirectChildren();
            _server.ManualEarlySpawn(node, _server.ReserveNetworkID());
            _server.ManualFinalizeSpawn(node);
            return node;
        }

        private void CreateMachine(params StateNode[] initial)
        {
            var go = new GameObject("State machine");
            go.SetActive(false);
            _machine = go.AddComponent<Machine>();
            _configured = new List<StateNode>(initial);
            typeof(Machine).GetField("_states", Instance).SetValue(_machine, _configured);
            _machine.PreparePrefabInfo(Prefab, 0, true, false);
            go.SetActive(true);
        }

        private void Spawn()
        {
            _server.InternalSpawn(_machine.gameObject);
            _server.PostNetworkMessages();
            Assert.IsTrue(_machine.TryGetModule(0, out var list));
            Assert.IsInstanceOf<SyncList<StateNode>>(list);
            _machine.SendMessage("LateUpdate");
        }

        [UnityTearDown]
        public IEnumerator StopServer()
        {
            try
            {
                if (_machine && _machine.isSpawned) _machine.Despawn();
                if (_machine) Object.DestroyImmediate(_machine.gameObject);
                ReleaseNode(_initial);
                ReleaseNode(_extra);
                ReleaseNode(_middle);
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

        private void ReleaseNode(Node node)
        {
            if (!node) return;
            _server.ManualDespawn(node);
            Object.DestroyImmediate(node.gameObject);
        }

        [Test]
        public void EditingBeforeTheCurrentNodePreservesItsIdentityAndTransitionHistory()
        {
            CreateMachine(_initial);
            Spawn();
            var view = _machine.states;
            _machine.InsertState(_extra, 0);
            Assert.AreSame(view, _machine.states);
            Assert.AreSame(_machine, _extra.boundTo);
            Assert.AreEqual(1, _machine.currentState.stateId);
            Assert.IsTrue(_initial.isCurrentState);
            Assert.IsTrue(_machine.Previous(23));
            _machine.SendMessage("LateUpdate");
            Assert.AreEqual(23, _extra.lastData);
            Assert.IsTrue(_extra.isCurrentState);
            Assert.AreSame(_initial, _machine.previousStateNode);
            _machine.RemoveStateAt(1);
            Assert.IsNull(_initial.boundTo);
            Assert.AreEqual(-1, _machine.previousStateId);
            _machine.AddState(_initial);
            Assert.IsTrue(_machine.Next());
            _machine.SendMessage("LateUpdate");
            Assert.IsTrue(_initial.isCurrentState);
            Assert.IsTrue(_machine.RemoveState(_extra));
            CollectionAssert.AreEqual(new[] { _initial }, view);
            CollectionAssert.AreEqual(new[] { _initial }, _configured);
        }

        [Test]
        public void TypedAndPlainCommandsEnterInQueueOrderAndClearOldData()
        {
            CreateMachine(_initial, _extra);
            Spawn();
            var entries = new List<(StateNode from, StateNode to, object data)>();
            _machine.onStateChanged += (from, to) => entries.Add((from, to, _machine.currentState.data));
            Assert.IsTrue(_machine.NextValid(17));
            Assert.IsTrue(_machine.SetState(_initial));
            Assert.IsEmpty(entries);
            _machine.SendMessage("LateUpdate");
            Assert.AreEqual(17, _extra.lastData);
            Assert.AreEqual(2, entries.Count);
            Assert.AreEqual(((StateNode)_initial, (StateNode)_extra, (object)17), entries[0]);
            Assert.AreEqual(((StateNode)_extra, (StateNode)_initial, (object)null), entries[1]);
            Assert.IsTrue(_machine.PreviousValid(31));
            _machine.SendMessage("LateUpdate");
            Assert.AreEqual(31, _extra.lastData);
            Assert.IsTrue(_machine.NextValid());
            _machine.SendMessage("LateUpdate");
            Assert.IsTrue(_initial.isCurrentState);
            Assert.IsNull(_machine.currentState.data);
        }

        [Test]
        public void ReentrantLateUpdateFromExitCannotOvertakeTheActiveCommand()
        {
            _middle = CreateNode("Middle");
            CreateMachine(_initial, _middle, _extra);
            Spawn();
            var visited = new List<StateNode>();
            _machine.onStateChanged += (_, to) => visited.Add(to);
            _initial.onExit = () =>
            {
                _machine.SetState(_middle, 17);
                _machine.SendMessage("LateUpdate");
            };

            Assert.IsTrue(_machine.SetState(_extra, 13));
            _machine.SendMessage("LateUpdate");
            CollectionAssert.AreEqual(new[] { _extra, _middle }, visited);
            Assert.AreEqual(1, _initial.exits);
            Assert.AreEqual(13, _extra.lastData);
            Assert.AreEqual(17, _middle.lastData);
            Assert.AreSame(_extra, _machine.previousStateNode);
        }

        [Test]
        public void ExitRemovingAnEarlierNodeRemapsTheDestinationBeforeEnteringIt()
        {
            _middle = CreateNode("Middle");
            CreateMachine(_initial, _middle, _extra);
            Spawn();
            _initial.onExit = () => _machine.RemoveState(_middle);
            var events = new List<(StateNode from, StateNode to, int index, int entries)>();
            _machine.onStateChanged += (from, to) =>
                events.Add((from, to, _machine.currentState.stateId, _extra.entries));

            Assert.IsTrue(_machine.SetState(_extra, 37));
            _machine.SendMessage("LateUpdate");

            Assert.AreEqual(1, _initial.serverExits);
            Assert.AreEqual(1, _initial.exits);
            Assert.AreSame(_extra, _machine.currentStateNode);
            Assert.AreSame(_initial, _machine.previousStateNode);
            Assert.AreEqual(37, _extra.lastData);
            Assert.AreEqual(1, events.Count);
            Assert.AreEqual(((StateNode)_initial, (StateNode)_extra, 1, 1), events[0]);
        }

        [Test]
        public void ExitRemovingTheDestinationCancelsTheCommandWithoutPublishingIt()
        {
            CreateMachine(_initial, _extra);
            Spawn();
            _initial.onExit = () => _machine.RemoveState(_extra);
            int changes = 0;
            _machine.onStateChanged += (_, _) => ++changes;

            Assert.IsTrue(_machine.SetState(_extra, 49));
            _machine.SendMessage("LateUpdate");

            Assert.AreEqual(1, _initial.exits);
            Assert.IsNull(_extra.boundTo);
            Assert.AreEqual(0, _extra.entries);
            Assert.AreEqual(0, changes);
            Assert.AreSame(_initial, _machine.currentStateNode);
            Assert.IsNull(_machine.currentState.data);
            Assert.IsNull(_machine.previousStateNode);
        }

        [Test]
        public void RemovingQueuedDestinationLeavesAnEmptyMachineIdle()
        {
            CreateMachine();
            Spawn();
            _machine.AddState(_extra);
            Assert.IsTrue(_machine.SetState(_extra, 19));
            Assert.IsTrue(_machine.RemoveState(_extra));
            _machine.SendMessage("LateUpdate");
            Assert.IsFalse(_machine.Next());
            Assert.IsFalse(_machine.Previous());
            Assert.IsFalse(_machine.NextValid(5));
            Assert.IsFalse(_machine.PreviousValid());
            Assert.IsNull(_machine.currentStateNode);
            Assert.AreEqual(0, _extra.entries);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LateNodeWaitsForMembershipEvenWhenItsOldIndexIsOccupied(bool snapshot)
        {
            CreateMachine(_initial);
            // Replay the woven receive bodies on a non-controller. The list arrives
            // after the state RPC and places its node at a different local index.
            _machine.CallGeneratedInitMethods();
            Assert.IsTrue(_machine.TryGetModule(0, out var module));
            var state = new StateMachineState { stateId = 0 };
            int received = 0, transitions = 0;
            _machine.onReceivedNewData += () => received++;
            _machine.onStateChanged += (_, _) => transitions++;
            var method = snapshot ? "RpcStateChange_Target_Original_2" : "RpcStateChange_Original_1";
            var arguments = snapshot
                ? new object[] { PlayerID.Server, state, _extra, true, 41 }
                : new object[] { state, _extra, true, 41 };
            typeof(Machine).GetMethod(method, Instance).MakeGenericMethod(typeof(int)).Invoke(_machine, arguments);
            Assert.IsNull(_machine.currentStateNode);
            Assert.AreEqual(0, received);
            var items = new List<StateNode> { _initial, _extra };
            typeof(SyncList<StateNode>).GetMethod("SendInitialToTarget_Original_0", Instance)
                .Invoke(module, new object[] { PlayerID.Server, items });
            Assert.AreEqual(1, received);
            Assert.AreEqual(snapshot ? 0 : 1, transitions);
            Assert.AreEqual(snapshot ? 0 : 1, _extra.entries);
            Assert.IsTrue(_extra.isCurrentState);
            Assert.AreEqual(1, _machine.currentState.stateId);
            Assert.AreEqual(41, _machine.currentState.data);
            var plain = snapshot
                ? new object[] { PlayerID.Server, state, _initial, false, (ushort)0 }
                : new object[] { state, _initial, false, (ushort)0 };
            typeof(Machine).GetMethod(method, Instance).MakeGenericMethod(typeof(ushort)).Invoke(_machine, plain);
            Assert.AreSame(_initial, _machine.currentStateNode);
            Assert.IsNull(_machine.currentState.data, "The plain RPC's placeholder is not state data.");
            Assert.AreEqual(2, received);
            Assert.AreEqual(snapshot ? 0 : 2, transitions);
        }

        [Test]
        public void ReusedMachineStartsWithConfiguredStatesAndRebindsItsListOnce()
        {
            CreateMachine(_initial);
            var original = _machine.gameObject;
            var scene = original.scene;
            Spawn();
            var view = _machine.states;
            _machine.AddState(_extra);
            Assert.IsTrue(_machine.SetState(_extra));
            _machine.SendMessage("LateUpdate");
            Assert.IsTrue(_machine.SetState(_initial));
            _machine.Despawn();
            Assert.AreEqual(1, _extra.serverExits);
            Assert.AreEqual(1, _extra.exits);
            Assert.IsNull(_extra.boundTo);
            Assert.AreEqual(-1, _machine.currentState.stateId);
            CollectionAssert.AreEqual(new[] { _initial }, view);
            var pool = NetworkPoolManager.GetPool(_manager);
            Assert.AreEqual(1, pool.GetPooledCount(Prefab));
            using var prototype = new GameObjectPrototype { framework = DisposableList<GameObjectFrameworkPiece>.Create(1) };
            var pose = new LocalTransform(Vector3.zero, Quaternion.identity, Vector3.one);
            prototype.framework.Add(new GameObjectFrameworkPiece(pose, new PrefabPieceID(Prefab, 0),
                _server.ReserveNetworkID(), 0, true, null));
            Assert.IsTrue(HierarchyPool.TryBuildPrototype(new PoolPair(null, pool), prototype, null, out var reused, out _));
            Assert.AreSame(original, reused);
            reused.transform.SetParent(null, false);
            if (reused.scene != scene) SceneManager.MoveGameObjectToScene(reused, scene);
            reused.SetActive(true);
            Spawn();
            Assert.AreSame(view, _machine.states);
            Assert.AreEqual(2, _initial.entries);
            Assert.IsTrue(_initial.isCurrentState);
            Assert.IsNull(_machine.previousStateNode);
            _machine.InsertState(_extra, 0);
            Assert.AreEqual(1, _machine.currentState.stateId);
            Assert.AreSame(_machine, _extra.boundTo);
            Assert.IsTrue(_initial.isCurrentState);
        }
    }
}
