#if UNITY_ANIMATION
using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using PurrNet.Pooling;

namespace PurrNet
{
    public sealed partial class NetworkAnimator : ITick
    {
        [NonSerialized] private ActionQueue _queue;

        readonly List<NetAnimatorRPC> _ikActions = new List<NetAnimatorRPC>();

        readonly List<PlayerID> _reconcilePlayers = new List<PlayerID>();

        // set when a reconcile went out while the animator was disabled and thus
        // couldn't include animation state (Play/layer weights); once the animator
        // is active again a full reconcile is re-sent
        private bool _needsStateReconcile;
        private bool _sendingActions;

        protected override void OnPoolReset()
        {
            // Outgoing actions intentionally survive until a flush or a non-controller tick.
            _reconcilePlayers.Clear();
            _ikActions.Clear();
            _needsStateReconcile = false;
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            _queue.Dispose();
        }

        protected override void OnObserverAdded(PlayerID player, bool isSpawner)
        {
            // The host shares the server animator, so its snapshot could overwrite newer owner updates.
            if (isSpawner || !TryGetSendTarget(player, false, out var target))
            {
                return;
            }

            if (!_animator)
            {
                _needsStateReconcile = true;
                return;
            }

            using var data = _parameters.Reconcile(_animator, false);
            if (!_reconcilePlayers.Contains(target))
                _reconcilePlayers.Add(target);
            ReconcileState(target, data);

            if (_animator && !_animator.isActiveAndEnabled)
                _needsStateReconcile = true;
        }

        protected override void OnObserverRemoved(PlayerID player) =>
            _reconcilePlayers.Remove(player == localPlayer ? PlayerID.hostView : player);

        public void OnTick(float delta)
        {
            _parameters.ApplyPending(_animator);
            TryCatchUpStateReconcile();

            if (!IsController(_ownerAuth))
            {
                if (_queue.hasActions)
                    _queue.Clear();
                return;
            }

            FlushImmediately();
        }

        private void TryCatchUpStateReconcile()
        {
            if (!_needsStateReconcile || !_animator || !_animator.isActiveAndEnabled)
                return;

            _needsStateReconcile = false;

            if (IsController(_ownerAuth))
            {
                Reconcile();
            }
            else if (isServer)
            {
                using var data = _parameters.Reconcile(_animator, false);
                ApplyActionsOnObservers(data);
            }
        }

        /// <summary>
        /// Sends the current state of the animator to the observers.
        /// This is useful when you need to ensure that the observers are in sync with the controller.
        /// </summary>
        public void Reconcile(bool isIk = false)
        {
            if (!_animator || !IsController(_ownerAuth))
                return;

            if (!isIk && _animator && !_animator.isActiveAndEnabled)
                _needsStateReconcile = true;

            using var data = _parameters.Reconcile(_animator, isIk);

            if (isServer)
            {
                ApplyActionsOnObservers(data);
            }
            else
            {
                ForwardThroughServer(data);
            }
        }

        /// <summary>
        /// Sends the current state of the animator to the target player.
        /// This is useful when a new player joins the scene.
        /// Or when you need to ensure that the player is in sync with the controller.
        /// </summary>
        /// <param name="target">The target player to reconcile the state with.</param>
        /// <param name="isIk">Whether to reconcile the IK state or the regular state.</param>
        public void Reconcile(PlayerID target, bool isIk = false)
        {
            if (!_animator || !IsController(_ownerAuth))
                return;

            if (!isIk && _animator && !_animator.isActiveAndEnabled)
                _needsStateReconcile = true;

            using var data = _parameters.Reconcile(_animator, isIk);

            if (isServer)
            {
                ReconcileState(target, data);
            }
            else
            {
                ForwardThroughServerToTarget(target, data);
            }
        }

        public void ReconcileAnimationTime()
        {
            if (!_animator || !IsController(_ownerAuth))
                return;

            using var data = _parameters.ReconcileTime(_animator);

            if (isServer)
            {
                ApplyActionsOnObservers(data);
            }
            else
            {
                ForwardThroughServer(data);
            }
        }

        /// <summary>
        /// Send pending actions.
        /// (if auto sync enabled it gathers changed params first)
        /// </summary>
        public void FlushImmediately()
        {
            _parameters.ApplyPending(_animator);

            if (_autoSyncParameters)
                _parameters.CheckForChanges(this);
            SendDirtyActions();
        }

        private void SendDirtyActions()
        {
            if (_sendingActions || !_queue.hasActions)
                return;

            // The RPC hook can enqueue actions or request a nested flush. Only consume
            // actions present at entry, leaving later writes for the next batch.
            using var batch = _queue.TakeBatch();
            _sendingActions = true;
            try
            {
                if (isServer) ApplyActionsOnObservers(batch);
                else ForwardThroughServer(batch);
            }
            finally
            {
                _sendingActions = false;
            }
        }

        private void OnAnimatorIK(int layerIndex)
        {
            if (IsController(_ownerAuth))
            {
                _ikActions.Clear();

                for (var i = 0; i < _reconcilePlayers.Count; i++)
                    Reconcile(_reconcilePlayers[i], true);
                _reconcilePlayers.Clear();
                return;
            }

            _reconcilePlayers.Clear();

            for (var i = 0; i < _ikActions.Count; i++)
                _ikActions[i].Apply(_animator);
        }

        [TargetRpc(compressionLevel: CompressionLevel.Fast)]
        private void ReconcileState([UsedImplicitly] PlayerID player, NetAnimatorActionBatch actions)
        {
            using (actions)
            {
                if (IsController(_ownerAuth))
                    return;

                ExecuteBatch(actions);
            }
        }

        [ServerRpc(compressionLevel: CompressionLevel.Fast)]
        private void ForwardThroughServerToTarget(PlayerID target, NetAnimatorActionBatch actions)
        {
            using (actions)
            {
                if (_ownerAuth)
                    ReconcileState(target, actions);
            }
        }

        [ServerRpc(compressionLevel: CompressionLevel.None)]
        private void ForwardThroughServer(NetAnimatorActionBatch actions)
        {
            using (actions)
            {
                if (_ownerAuth)
                {
                    ExecuteBatch(actions);
                    ApplyActionsOnObservers(actions);
                }
            }
        }

        [ObserversRpc(excludeSender: true, compressionLevel: CompressionLevel.None)]
        private void ApplyActionsOnObservers(NetAnimatorActionBatch actions)
        {
            using (actions)
            {
                if (IsController(_ownerAuth))
                    return;

                ExecuteBatch(actions);
            }
        }

        private void ExecuteBatch(NetAnimatorActionBatch actions)
        {
            if (!_animator)
                return;

            if (actions.actions.list == null)
                return;

            for (var i = 0; i < actions.actions.Count; i++)
            {
                var action = actions.actions[i];

                if (!_parameters.PrepareIncoming(_animator, ref action))
                    continue;

                bool isIk = action.type is
                    NetAnimatorAction.SetIKPosition or NetAnimatorAction.SetIKRotation or
                    NetAnimatorAction.SetIKHintPosition or NetAnimatorAction.SetLookAtPosition or
                    NetAnimatorAction.SetBoneLocalRotation or NetAnimatorAction.SetIKHintPositionWeight or
                    NetAnimatorAction.SetIKPositionWeight or NetAnimatorAction.SetIKRotationWeight or
                    NetAnimatorAction.SetBodyPosition or NetAnimatorAction.SetBodyRotation or
                    NetAnimatorAction.SetLookAtWeight;

                if (isIk) SetIkState(action);
                else action.Apply(_animator);
            }
        }

        private void SetIkState(in NetAnimatorRPC action)
        {
            // IK goals persist between callbacks, but each key needs only its latest value.
            for (int i = 0; i < _ikActions.Count; ++i)
            {
                if (!ActionQueue.SameKey(_ikActions[i], action)) continue;
                _ikActions.RemoveAt(i);
                break;
            }
            _ikActions.Add(action);
        }

        [DontPack]
        private struct ActionQueue
        {
            private DisposableList<NetAnimatorRPC> _actions;
            private HashSet<(NetAnimatorAction type, int key)> _seen;

            private void EnsureAllocated()
            {
                if (_actions.isDisposed)
                    _actions = DisposableList<NetAnimatorRPC>.Create();
            }

            public bool hasActions => !_actions.isDisposed && _actions.Count > 0;

            public void Append(in NetAnimatorRPC action)
            {
                EnsureAllocated();
                _actions.Add(action);
            }

            public void ReplaceLastOrAppend(in NetAnimatorRPC action)
            {
                EnsureAllocated();
                int last = _actions.Count - 1;
                if (last >= 0 && SameKey(_actions[last], action))
                    _actions[last] = action;
                else
                    _actions.Add(action);
            }

            public static bool SameKey(in NetAnimatorRPC a, in NetAnimatorRPC b)
            {
                if (a.type != b.type)
                    return false;

                return a.type switch
                {
                    NetAnimatorAction.SetBool => a._bool.nameHash == b._bool.nameHash,
                    NetAnimatorAction.SetFloat => a._float.nameHash == b._float.nameHash,
                    NetAnimatorAction.SetInteger => a._integer.nameHash == b._integer.nameHash,
                    NetAnimatorAction.SetTrigger => a._trigger.nameHash == b._trigger.nameHash,
                    NetAnimatorAction.ResetTrigger => a._resetTrigger.nameHash == b._resetTrigger.nameHash,
                    NetAnimatorAction.SetLayerWeight => a._setLayerWeight.layerIndex.value == b._setLayerWeight.layerIndex.value,
                    NetAnimatorAction.SetBoneLocalRotation => a._setBoneLocalRotation.bone == b._setBoneLocalRotation.bone,
                    NetAnimatorAction.SetIKPosition => a._setIKPosition.goal == b._setIKPosition.goal,
                    NetAnimatorAction.SetIKRotation => a._setIKRotation.goal == b._setIKRotation.goal,
                    NetAnimatorAction.SetIKHintPosition => a._setIKHintPosition.hint == b._setIKHintPosition.hint,
                    NetAnimatorAction.SetIKPositionWeight => a._setIKPositionWeight.goal == b._setIKPositionWeight.goal,
                    NetAnimatorAction.SetIKRotationWeight => a._setIKRotationWeight.goal == b._setIKRotationWeight.goal,
                    NetAnimatorAction.SetIKHintPositionWeight => a._setIKHintPositionWeight.hint == b._setIKHintPositionWeight.hint,
                    _ => true
                };
            }

            private void OptimizeBatch()
            {
                if (_actions.Count < 2) return;
                _seen ??= new HashSet<(NetAnimatorAction, int)>();
                _seen.Clear();
                int write = _actions.Count;
                for (int i = _actions.Count - 1; i >= 0; i--)
                {
                    var action = _actions[i];
                    // Preserve last-occurrence order without repeatedly shifting the batch.
                    int? key = action.type switch
                    {
                        NetAnimatorAction.SetBool => action._bool.nameHash,
                        NetAnimatorAction.SetFloat => action._float.nameHash,
                        NetAnimatorAction.SetInteger => action._integer.nameHash,
                        NetAnimatorAction.SetTrigger => action._trigger.nameHash,
                        NetAnimatorAction.SetLayerWeight => action._setLayerWeight.layerIndex.value,
                        NetAnimatorAction.SetSpeed => 0,
                        _ => null
                    };
                    if (key.HasValue && !_seen.Add((action.type, key.Value))) continue;
                    if (--write != i) _actions[write] = action;
                }
                if (write > 0) _actions.list.RemoveRange(0, write);
            }

            public NetAnimatorActionBatch TakeBatch()
            {
                OptimizeBatch();
                var batch = new NetAnimatorActionBatch { actions = _actions };
                _actions = default;
                return batch;
            }

            public void Clear() => _actions.Clear();

            public void Dispose() => _actions.Dispose();
        }
    }
}
#endif
