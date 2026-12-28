#if UNITY_ANIMATION
using System.Collections.Generic;
using UnityEngine;

namespace PurrNet
{
    // IK settings can only be applied in OnAnimatorIK. On a role switch the new
    // controller discards old goals and observers drop queued snapshot requests.
    [DontPack]
    internal readonly struct AnimatorIkState
    {
        private readonly List<NetAnimatorRPC> _goals;
        private readonly List<PlayerID> _observers;

        private AnimatorIkState(List<NetAnimatorRPC> goals, List<PlayerID> observers)
        {
            _goals = goals;
            _observers = observers;
        }

        public static AnimatorIkState Create() => new(new(), new());

        public void Reset()
        {
            _goals.Clear();
            _observers.Clear();
        }

        public void ClearGoals() => _goals.Clear();

        public void AddObserver(PlayerID target)
        {
            if (!_observers.Contains(target))
                _observers.Add(target);
        }

        public void RemoveObserver(PlayerID target) => _observers.Remove(target);

        public void Reconcile(NetworkAnimator controller)
        {
            _goals.Clear();
            for (int i = 0; i < _observers.Count; i++)
                controller.Reconcile(_observers[i], true);
            _observers.Clear();
        }

        public void Apply(Animator animator)
        {
            _observers.Clear();
            for (int i = 0; i < _goals.Count; ++i)
                _goals[i].Apply(animator);
        }

        public bool Remember(in NetAnimatorRPC action)
        {
            if (action.type is not (NetAnimatorAction.SetIKPosition or NetAnimatorAction.SetIKRotation or
                NetAnimatorAction.SetIKHintPosition or NetAnimatorAction.SetLookAtPosition or
                NetAnimatorAction.SetBoneLocalRotation or NetAnimatorAction.SetIKHintPositionWeight or
                NetAnimatorAction.SetIKPositionWeight or NetAnimatorAction.SetIKRotationWeight or
                NetAnimatorAction.SetBodyPosition or NetAnimatorAction.SetBodyRotation or
                NetAnimatorAction.SetLookAtWeight))
                return false;

            // Keep the latest value per key and preserve order of last occurrence.
            for (int i = 0; i < _goals.Count; ++i)
            {
                if (!AnimatorCommandQueue.SameKey(_goals[i], action)) continue;
                _goals.RemoveAt(i);
                break;
            }
            _goals.Add(action);
            return true;
        }
    }
}
#endif
