using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Packing;
using UnityEngine;
using UnityEngine.Serialization;

namespace PurrNet.StateMachine
{
    [AddComponentMenu("PurrNet/State Machine")]
    [DefaultExecutionOrder(-1000)]
    public sealed class StateMachine : NetworkBehaviour
    {
        [FormerlySerializedAs("ownerAuth")] 
        [SerializeField] private bool _ownerAuth = false;

        [Obsolete("User ownerAuth")]
        public bool OwnerAuth => _ownerAuth;
        public bool ownerAuth => _ownerAuth;

        // Unity stores the initial configuration. All live edits belong to the sync module.
        [SerializeField] private List<StateNode> _states = new();
        private SyncList<StateNode> _syncedStates;

        public IReadOnlyList<StateNode> states => _syncedStates.list;

        /// <summary>
        /// Invoked for clients when receiving changes to the state machine from the server
        /// </summary>
        public event Action onReceivedNewData;

        /// <summary>
        /// Invoked for both server and client when state changes
        /// </summary>
        public event StateChangedDelegate onStateChanged;
        public delegate void StateChangedDelegate(StateNode previousState, StateNode newState);

        private readonly Queue<Action> _stateChangeQueue = new();
        private readonly Queue<IStateCommand> _stateCommandQueue = new();
        private bool _executingCommands;
        private StateSlot _current = new(null, -1);
        private StateSlot _previous = new(null, -1);
        private object _stateData;
        private PendingState _pending;

        public StateMachineState currentState => new() { stateId = _current.index, data = _stateData };
        public int previousStateId => _previous.index;
        public StateNode currentStateNode => _current.node;
        public StateNode previousStateNode => _previous.node;

        // Membership changes can move a node between scheduling, Exit and Enter.
        // Only a message that did not supply a node can select by index alone.
        [DontPack]
        private struct StateSlot
        {
            private StateNode _target;
            public int index { get; private set; }
            public StateNode node => index < 0 ? null : _target;

            public StateSlot(StateNode target, int index)
            {
                _target = target;
                this.index = index;
            }

            public bool Resolve(SyncList<StateNode> nodes)
            {
                if (ReferenceEquals(_target, null))
                {
                    if ((uint)index >= (uint)nodes.Count || !nodes[index])
                        return false;
                    _target = nodes[index];
                }
                else if (!_target)
                    index = -1;
                else if ((uint)index >= (uint)nodes.Count || nodes[index] != _target)
                    index = nodes.IndexOf(_target);
                return index >= 0;
            }
        }

        private bool _initialized;

        private void Awake()
        {
            if (_syncedStates == null)
                BindStates();
        }

        protected override void OnInitializeModules()
        {
            base.OnInitializeModules();
            // A pooled module restores its initial values and clears its subscribers.
            // An inactive object can also be registered before Unity calls Awake.
            BindStates();
        }

        private void BindStates()
        {
            _syncedStates ??= new SyncList<StateNode>(_states, _ownerAuth);
            _syncedStates.onChanged -= OnSyncedStateListChanged;
            _syncedStates.onChanged += OnSyncedStateListChanged;

            for (var i = 0; i < _syncedStates.Count; i++)
            {
                var state = _syncedStates[i];
                if (state) state.Setup(this);
            }
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            UnbindStates();
        }

        private void UnbindStates()
        {
            if (_syncedStates == null) return;
            _syncedStates.onChanged -= OnSyncedStateListChanged;
            foreach (var node in _syncedStates)
                if (node) node.Detach(this);
        }

        protected override void OnPoolReset()
        {
            base.OnPoolReset();
            UnbindStates();
            ResetTransitions();
        }

        private void ResetTransitions()
        {
            _initialized = false;
            _stateChangeQueue.Clear();
            _stateCommandQueue.Clear();
            _current = _previous = new StateSlot(null, -1);
            _stateData = null;
            _pending = null;
        }

        private void Update()
        {
            var node = currentStateNode;
            if (!node) return;
            if(isServer)
                node.StateUpdate(true);
            if(isClient)
                node.StateUpdate(false);
            node.StateUpdate();
        }
        
        void LateUpdate()
        {
            if (_executingCommands) return;
            _executingCommands = true;
            try
            {
                while (_stateCommandQueue.Count > 0)
                    _stateCommandQueue.Dequeue().Execute();
            }
            finally { _executingCommands = false; }
        }

        protected override void OnSpawned(bool asServer)
        {
            base.OnSpawned(asServer);

            if (asServer && networkManager.isPlannedHost)
                return;
            
            if (!IsController(_ownerAuth))
                return;

            if (_initialized)
                return;

            if (_syncedStates.Count > 0)
                SetState(_syncedStates[0]);

            _initialized = true;
        }

        protected override void OnDespawned(bool asServer)
        {
            base.OnDespawned(asServer);

            var node = currentStateNode;
            if (node) node.Exit(asServer);
        }

        protected override void OnDespawned()
        {
            base.OnDespawned();
            
            var node = currentStateNode;
            try
            {
                if (node) node.Exit();
            }
            finally
            {
                ResetTransitions();
            }
        }

        protected override void OnObserverAdded(PlayerID player)
        {
            base.OnObserverAdded(player);
            
            if (!isServer)
                return;
            
            if (_current.index < 0 || _current.index >= _syncedStates.Count)
                return;
            
            var stateNode = _syncedStates[_current.index];
            SendStateToObserver(player, stateNode);
        }

        private void SendStateToObserver(PlayerID player, StateNode stateNode)
        {
            Type dataType = GetDataType(_current.index);
    
            if (dataType != null && _stateData != null && dataType.IsInstanceOfType(_stateData))
            {
                RpcStateChange_Target(player, currentState, stateNode, true, _stateData);
            }
            else
            {
                RpcStateChange_Target<ushort>(player, currentState, stateNode, false, 0);
            }
        }

        public Type GetDataType(int stateId)
        {
            if (stateId < 0 || stateId >= _syncedStates.Count)
                return null;

            var node = _syncedStates[stateId];
            if (!node) return null;
            var type = node.GetType();
            var generics = type.BaseType!.GenericTypeArguments;

            return generics.Length == 0 ? null : generics[0];
        }

        /// <summary>
        /// Returns the first state of type T in the states list, or null if not found
        /// </summary>
        public T GetState<T>() where T : StateNode
        {
            for (int i = 0; i < _syncedStates.Count; i++)
            {
                if (_syncedStates[i] is T match)
                    return match;
            }
            return null;
        }

        /// <summary>
        /// Checks whether the given type T is the state we are currently in
        /// </summary>
        public bool IsCurrentState<T>() where T : StateNode
        {
            return currentStateNode is T;
        }

        /// <summary>
        /// Checks whether the given type T is the state we are currently in.
        /// Also outputs the instance of the state with the type
        /// </summary>
        public bool IsCurrentState<T>(out T stateInstance) where T : StateNode
        {
            if (currentStateNode is T state)
            {
                stateInstance = state;
                return true;
            }

            stateInstance = null;
            return false;
        }
        
        /// <summary>
        /// Checks whether the given stateToCheck is the state instance we are currently in
        /// </summary>
        public bool IsCurrentState(StateNode stateToCheck)
        {
            return currentStateNode == stateToCheck;
        }

        /// <summary>
        /// Adds a state to the StateMachine
        /// </summary>
        /// <param name="state">The state to add</param>
        public void AddState(StateNode state)
        {
            if (!state)
            {
                PurrLogger.LogError($"Failed to add state | State is null");
                return;
            }
            
            if (!IsController(_ownerAuth))
            {
                PurrLogger.LogError($"Failed to add state {state.name}:{state.GetType().Name} | Only the controller can add states");
                return;
            }
            
            _syncedStates.Add(state);
        }

        /// <summary>
        /// Adds a state to the StateMachine at a specific index
        /// </summary>
        /// <param name="state">The state to add</param>
        /// <param name="index">The index to add it at</param>
        public void InsertState(StateNode state, int index)
        {
            if (!state)
            {
                PurrLogger.LogError($"Failed to insert state at index: {index} | State is null");
                return;
            }
            
            if (!IsController(_ownerAuth))
            {
                PurrLogger.LogError($"Failed to insert state at index: {index} | State: {state.name}:{state.GetType().Name} | Only the controller can add states");
                return;
            }
            
            _syncedStates.Insert(index, state);
        }

        /// <summary>
        /// Removes a state from the StateMachine
        /// </summary>
        /// <param name="state">State you want to remove</param>
        public bool RemoveState(StateNode state)
        {
            if (!state)
            {
                PurrLogger.LogError($"Failed to remove state | State is null");
                return false;
            }
            
            if (!IsController(_ownerAuth))
            {
                PurrLogger.LogError($"Failed to remove state {state.name}:{state.GetType().Name} | Only the controller can remove states");
                return false;
            }

            if (currentStateNode == state)
            {
                PurrLogger.LogError($"Failed to remove state {state.name}:{state.GetType().Name} | Cannot remove current state");
                return false;
            }
            
            return _syncedStates.Remove(state);
        }

        /// <summary>
        /// Removes a state from the StateMachine at a specific index
        /// </summary>
        /// <param name="index">The index at which you wish to remove a state</param>
        public void RemoveStateAt(int index)
        {
            if (!IsController(_ownerAuth))
            {
                PurrLogger.LogError($"Failed to remove state at index {index} | Only the controller can remove states");
                return;
            }
            
            if (_syncedStates[index] == currentStateNode)
            {
                PurrLogger.LogError($"Failed to remove state at index {index} | Cannot remove current state");
                return;
            }
            
            _syncedStates.RemoveAt(index);
        }
        
        private void OnSyncedStateListChanged(SyncListChange<StateNode> change)
        {
            if (change.oldValue && !_syncedStates.Contains(change.oldValue))
                change.oldValue.Detach(this);

            if (change.operation == SyncListOperation.Insert || 
                change.operation == SyncListOperation.Added || 
                change.operation == SyncListOperation.Set)
            {
                if(change.value)
                    change.value.Setup(this);
            }

            _current.Resolve(_syncedStates);
            _previous.Resolve(_syncedStates);
            if (_pending == null || !_pending.target.Resolve(_syncedStates)) return;
            var pending = _pending;
            _pending = null;
            if (!IsController(_ownerAuth))
                pending.Apply(this);
        }

        [ServerRpc]
        private void RpcStateChange_Server<T>(StateMachineState state, StateNode stateNode, bool hasData, T data)
        {
            if (!_ownerAuth) return;
            ApplyReceivedState(state, stateNode, hasData, data, snapshot: false);
            RpcStateChange<T>(state, stateNode, hasData, data);
        }

        [ObserversRpc(bufferLast: true)]
        private void RpcStateChange<T>(StateMachineState state, StateNode stateNode, bool hasData, T data)
        {
            ApplyReceivedState(state, stateNode, hasData, data, snapshot: false);
        }

        private void ApplyReceivedState<T>(StateMachineState state, StateNode stateNode, bool hasData, T data,
            bool snapshot)
        {
            if (IsController(_ownerAuth)) return;

            var target = new StateSlot(stateNode, state.stateId);
            if (!target.Resolve(_syncedStates))
            {
                _pending = new PendingState<T>(target, hasData, data, snapshot);
                return;
            }

            _pending = null;
            ApplyResolvedState(target, hasData, data, snapshot);
        }

        [DontPack, PackerDependencies]
        private abstract class PendingState
        {
            public StateSlot target;
            public abstract void Apply(StateMachine machine);
        }

        [DontPack, PackerDependencies]
        private sealed class PendingState<T> : PendingState
        {
            private readonly bool _hasData, _snapshot;
            private readonly T _data;

            public PendingState(StateSlot target, bool hasData, T data, bool snapshot)
            {
                this.target = target;
                _hasData = hasData;
                _data = data;
                _snapshot = snapshot;
            }

            public override void Apply(StateMachine machine) =>
                machine.ApplyResolvedState(target, _hasData, _data, _snapshot);
        }

        private void ApplyResolvedState<T>(StateSlot target, bool hasData, T data, bool snapshot)
        {
            if (!TrySelectState(target, snapshot))
                return;
            _stateData = hasData ? (object)data : null;

            // A late observer snapshot only updates the view. It must not replay
            // transition callbacks when the node becomes available later.
            if (!snapshot)
                EnterState(previousStateNode, _current.node, hasData, data);
            HandleStateChangeQueue();
            onReceivedNewData?.Invoke();
        }

        private void EnterState<T>(StateNode previous, StateNode next, bool hasData, T data)
        {
            try
            {
                _stateChangeQueue.Enqueue(() => onStateChanged?.Invoke(previous, next));
                if (hasData && next is StateNode<T> typed)
                {
                    if (isServer) typed.Enter(data, true);
                    if (isClient) typed.Enter(data, false);
                    typed.Enter(data);
                }
                else
                {
                    if (isServer) next.Enter(true);
                    if (isClient) next.Enter(false);
                    next.Enter();
                }
            }
            catch (Exception e)
            {
                PurrLogger.LogException(e);
            }
        }

        private void HandleStateChangeQueue()
        {
            while (_stateChangeQueue.Count > 0)
                _stateChangeQueue.Dequeue().Invoke();
        }

        [TargetRpc]
        private void RpcStateChange_Target<T>(PlayerID target, StateMachineState state, StateNode stateNode, bool hasData, T data)
        {
            ApplyReceivedState(state, stateNode, hasData, data, true);
        }

        private bool TrySelectState(StateSlot next, bool snapshot)
        {
            var previous = currentStateNode;
            if (!snapshot && previous)
            {
                try
                {
                    if (isServer) previous.Exit(true);
                    if (isClient) previous.Exit(false);
                    previous.Exit();
                }
                catch (Exception e)
                {
                    PurrLogger.LogException(e);
                }

                // Exit can edit the list or reset this machine. Commit only if the same
                // transition is still possible, using the destination's current slot.
                if (currentStateNode != previous || !next.Resolve(_syncedStates))
                    return false;

                _previous = _current;
            }

            _current = next;
            return true;
        }

        /// <summary>
        /// Goes to a specific state in the StateMachine list
        /// </summary>
        /// <param name="state">Reference to the state you want to go to</param>
        /// <param name="data">Data to send with the state</param>
        /// <param name="force">Whether to skip the CanEnter and CanExit checks</param>
        /// <typeparam name="T">Your data type</typeparam>
        public bool SetState<T>(StateNode<T> state, T data, bool force = false)
        {
            if (!state || !_syncedStates.Contains(state))
                return false;
            if (!force && TryEvaluateTransition(state, data) != StateTransitionStatus.Success)
                return false;
            
            _stateCommandQueue.Enqueue(new StateCommand<T>(this, state, true, data));
            return true;
        }

        /// <summary>
        /// Goes to a specific state in the StateMachine list
        /// </summary>
        /// <param name="state">Reference to the state you want to go to</param>
        /// <param name="force">Whether to skip the CanEnter and CanExit checks</param>
        public bool SetState(StateNode state, bool force = false)
        {
            if (!state || !_syncedStates.Contains(state))
                return false;
            if (!force && TryEvaluateTransition(state) != StateTransitionStatus.Success)
                return false;
            
            _stateCommandQueue.Enqueue(new StateCommand<ushort>(this, state, false, 0));
            return true;
        }

        // Queue<IStateCommand> used to box the command and allocate a bound delegate per transition.
        private sealed class StateCommand<T> : IStateCommand
        {
            private readonly StateMachine _machine;
            private readonly StateNode _state;
            private readonly bool _hasData;
            private readonly T _data;

            public StateCommand(StateMachine machine, StateNode state, bool hasData, T data)
            {
                _machine = machine;
                _state = state;
                _hasData = hasData;
                _data = data;
            }

            public void Execute() => _machine.SetStateInternal(_state, _hasData, _data);
        }

        private void SetStateInternal<T>(StateNode state, bool hasData, T data)
        {
            // A command may outlive its destination until LateUpdate.
            int index = state ? _syncedStates.IndexOf(state) : -1;
            if (index < 0)
                return;
            if (!IsController(_ownerAuth))
            {
                PurrLogger.LogError(
                    $"Only the controller can set state. Non-owner tried to set state to {state.name}:{state.GetType().Name} | OwnerAuth: {_ownerAuth}"
                );
                return;
            }

            if (!TrySelectState(new StateSlot(state, index), snapshot: false))
                return;
            _stateData = hasData ? (object)data : null;
            var previous = previousStateNode;
            if (isServer)
                RpcStateChange(currentState, state, hasData, data);
            else
                RpcStateChange_Server(currentState, state, hasData, data);

            if (state)
                EnterState(previous, state, hasData, data);
            HandleStateChangeQueue();
        }

        /// <summary>
        /// Takes the state machine to the next state in the states list
        /// </summary>
        /// <param name="data">Data to send with the state</param>
        /// <param name="force">Whether to skip the CanEnter and CanExit checks</param>
        /// <typeparam name="T">The type of your data</typeparam>
        public bool Next<T>(T data, bool force = false)
            => SetAdjacentState(data, force, forward: true);

        /// <summary>
        /// Will continue to the next state in the states list until it finds a state that can be entered
        /// </summary>
        /// <param name="data">Data utilized to enter next state</param>
        /// <typeparam name="T">The type of your data</typeparam>
        /// <returns>Whether it successfully found any state that is valid to enter</returns>
        public bool NextValid<T>(T data)
            => MoveToValidState(forward: true, hasData: true, data);

        /// <summary>
        /// Takes the state machine to the next state in the states list
        /// </summary>
        /// <param name="force">Whether to skip the CanEnter and CanExit checks</param>
        public bool Next(bool force = false)
            => _syncedStates.Count != 0 && SetState(_syncedStates[GetNextId(_current.index)], force);
        
        /// <summary>
        /// Will continue to the next state in the states list until it finds a state that can be entered
        /// </summary>
        /// <returns>Whether it successfully found any state that is valid to enter</returns>
        public bool NextValid()
            => MoveToValidState<ushort>(forward: true, hasData: false, 0);

        /// <summary>
        /// Takes the state machine to the previous state in the states list
        /// </summary>
        public bool Previous(bool force = false)
            => _syncedStates.Count != 0 && SetState(_syncedStates[GetPreviousId(_current.index)], force);
        
        /// <summary>
        /// Will continue to the previous state in the states list until it finds a state that can be entered
        /// </summary>
        public bool PreviousValid()
            => MoveToValidState<ushort>(forward: false, hasData: false, 0);

        /// <summary>
        /// Takes the state machine to the previous state in the states list
        /// </summary>
        /// <param name="data">Data to send to the previous state</param>
        /// <param name="force">Whether to skip the CanEnter and CanExit checks</param>
        /// <typeparam name="T">The type of your data</typeparam>
        public bool Previous<T>(T data, bool force = false)
            => SetAdjacentState(data, force, forward: false);
        
        /// <summary>
        /// Will continue to the previous state in the states list until it finds a state that can be entered
        /// </summary>
        /// <param name="data">Data to send to the previous state</param>
        /// <typeparam name="T">The type of your data</typeparam>
        public bool PreviousValid<T>(T data)
            => MoveToValidState(forward: false, hasData: true, data);

        private bool SetAdjacentState<T>(T data, bool force, bool forward)
        {
            if (_syncedStates.Count == 0) return false;
            int current = _current.index;
            var node = _syncedStates[forward ? GetNextId(current) : GetPreviousId(current)];
            if (node is StateNode<T> typed)
                return SetState(typed, data, force);

            PurrLogger.LogException(
                $"Node {node.name}:{node.GetType().Name} does not have a generic type argument of type {typeof(T).Name}");
            return false;
        }

        private bool MoveToValidState<T>(bool forward, bool hasData, T data)
        {
            var current = currentStateNode;
            if (current && !current.CanExit()) return false;

            int start = _current.index;
            int index = forward ? GetNextId(start) : GetPreviousId(start);
            for (int remaining = _syncedStates.Count; remaining > 0; --remaining)
            {
                var candidate = _syncedStates[index];
                bool queued = hasData
                    ? candidate is StateNode<T> typed && SetState(typed, data)
                    : SetState(candidate);
                if (queued) return true;

                index = forward ? GetNextId(index) : GetPreviousId(index);
                if (index == start) break;
            }
            return false;
        }

        private int GetNextId(int currentId)
        {
            var nextNodeId = currentId + 1;
            if (nextNodeId >= _syncedStates.Count)
                nextNodeId = 0;
            return nextNodeId;
        }

        private int GetPreviousId(int currentId)
        {
            var prevNodeId = currentId - 1;
            if (prevNodeId < 0)
                prevNodeId = _syncedStates.Count - 1;
            return prevNodeId;
        }
        
        internal enum StateTransitionStatus
        {
            Success,
            InvalidState,
            CannotExit,
            CannotEnter,
            WrongGenericType
        }

        internal StateTransitionStatus TryEvaluateTransition(StateNode to)
        {
            if (to == null) return StateTransitionStatus.InvalidState;
            if (currentStateNode != null && !currentStateNode.CanExit()) return StateTransitionStatus.CannotExit;
            if (!to.CanEnter()) return StateTransitionStatus.CannotEnter;
            return StateTransitionStatus.Success;
        }

        internal StateTransitionStatus TryEvaluateTransition<T>(StateNode<T> to, T data)
        {
            var status = TryEvaluateTransition(to);
            if (status != StateTransitionStatus.Success) return status;
            return to.CanEnter(data) ? StateTransitionStatus.Success : StateTransitionStatus.CannotEnter;
        }
    }

    public struct StateMachineState : IPacked
    {
        public int stateId;
        public object data;

        public void Write(BitPacker packer)
        {
            Packer<int>.Write(packer, stateId);
            Packer<object>.Write(packer, data);
        }

        public void Read(BitPacker packer)
        {
            Packer<int>.Read(packer, ref stateId);
            Packer<object>.Read(packer, ref data);
        }
    }
    
    public interface IStateCommand
    {
        void Execute();
    }
}
