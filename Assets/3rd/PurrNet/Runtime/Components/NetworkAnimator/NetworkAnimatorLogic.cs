#if UNITY_ANIMATION
using System;
using JetBrains.Annotations;

namespace PurrNet
{
    public sealed partial class NetworkAnimator : ITick
    {
        [NonSerialized] private AnimatorCommandQueue _queue;

        [NonSerialized] private AnimatorIkState _ik = AnimatorIkState.Create();

        // set when a reconcile went out while the animator was disabled and thus
        // couldn't include animation state (Play/layer weights); once the animator
        // is active again a full reconcile is re-sent
        private bool _needsStateReconcile;

        private bool _wasController;

        protected override void OnSpawned()
        {
            _wasController = IsController(_ownerAuth);
        }

        protected override void OnOwnerChanged(
            PlayerID? oldOwner,
            PlayerID? newOwner,
            bool isSpawner,
            bool asServer)
        {
            bool isControlling = IsController(_ownerAuth);

            bool shouldReconcile = !isSpawner &&
                ((hasConnectedOwner && isOwner && !asServer) || (asServer && isControlling));

            if (shouldReconcile)
                Reconcile();

            if (_wasController != isControlling)
            {
                _wasController = isControlling;
                if (_autoSyncParameters)
                    _parameters.Capture(_animator);
            }
        }

        protected override void OnPoolReset()
        {
            // Outgoing actions intentionally survive until a flush or a non-controller tick.
            _ik.Reset();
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
            _ik.AddObserver(target);
            ReconcileState(target, data);

            if (_animator && !_animator.isActiveAndEnabled)
                _needsStateReconcile = true;
        }

        protected override void OnObserverRemoved(PlayerID player) =>
            _ik.RemoveObserver(player == localPlayer ? PlayerID.hostView : player);

        public void OnTick(float delta)
        {
            _parameters.ApplyPending(_animator);
            TryCatchUpStateReconcile();

            if (IsController(_ownerAuth))
                FlushImmediately();
            else
                _queue.Clear();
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
        public void Reconcile(bool isIk = false) => SendSnapshot(null, isIk);

        /// <summary>
        /// Sends the current state of the animator to the target player.
        /// This is useful when a new player joins the scene.
        /// Or when you need to ensure that the player is in sync with the controller.
        /// </summary>
        /// <param name="target">The target player to reconcile the state with.</param>
        /// <param name="isIk">Whether to reconcile the IK state or the regular state.</param>
        public void Reconcile(PlayerID target, bool isIk = false) => SendSnapshot(target, isIk);

        public void ReconcileAnimationTime() => SendSnapshot(null, false, timeOnly: true);

        private void SendSnapshot(PlayerID? target, bool isIk, bool timeOnly = false)
        {
            if (!_animator || !IsController(_ownerAuth))
                return;

            if (!isIk && !timeOnly && !_animator.isActiveAndEnabled)
                _needsStateReconcile = true;

            using var data = timeOnly ? _parameters.ReconcileTime(_animator) : _parameters.Reconcile(_animator, isIk);
            if (target.HasValue)
            {
                if (isServer) ReconcileState(target.Value, data);
                else ForwardThroughServerToTarget(target.Value, data);
            }
            else
            {
                if (isServer) ApplyActionsOnObservers(data);
                else ForwardThroughServer(data);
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
                _parameters.CheckForChanges(_animator, ref _queue);
            if (!_queue.TryBeginSend(out var batch))
                return;

            using (batch)
            {
                try
                {
                    if (isServer) ApplyActionsOnObservers(batch);
                    else ForwardThroughServer(batch);
                }
                finally
                {
                    _queue.EndSend();
                }
            }
        }

        private void OnAnimatorIK(int layerIndex)
        {
            if (IsController(_ownerAuth))
                _ik.Reconcile(this);
            else
                _ik.Apply(_animator);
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

                if (!_ik.Remember(action))
                    action.Apply(_animator);
            }
        }
    }
}
#endif
