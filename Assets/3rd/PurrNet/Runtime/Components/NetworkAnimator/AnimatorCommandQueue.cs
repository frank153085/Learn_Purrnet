#if UNITY_ANIMATION
using System.Collections.Generic;
using PurrNet.Pooling;

namespace PurrNet
{
    [DontPack]
    internal struct AnimatorCommandQueue
    {
        private DisposableList<NetAnimatorRPC> _actions;
        private bool _sending;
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

        // The RPC hook may enqueue or request another flush. Detach only the current
        // batch and retain exclusive send ownership until the outer hook returns.
        public bool TryBeginSend(out NetAnimatorActionBatch batch)
        {
            batch = default;
            if (_sending || !hasActions)
                return false;

            OptimizeBatch();
            batch.actions = _actions;
            _actions = default;
            _sending = true;
            return true;
        }

        public void EndSend() => _sending = false;

        public void Clear()
        {
            if (hasActions) _actions.Clear();
        }

        public void Dispose() => _actions.Dispose();
    }
}
#endif
