#if UNITY_ANIMATION
using System.Collections.Generic;
using UnityEngine;

namespace PurrNet
{
    // Local actions encode a one-based index. Received actions resolve it against
    // the current controller, including changes partway through an action batch.
    [DontPack]
    internal struct AnimatorParameterLayout
    {
        private AnimatorControllerParameter[] _cachedParameters;
        private RuntimeAnimatorController _cachedController;
        private Dictionary<int, int> _paramIndexByHash;

        public static AnimatorParameterLayout Create() => new() { _paramIndexByHash = new() };

        public void Invalidate()
        {
            _cachedParameters = null;
            _cachedController = null;
        }

        public AnimatorControllerParameter[] GetParameters(Animator animator)
        {
            var controller = animator.runtimeAnimatorController;
            if (_cachedParameters == null || _cachedController != controller ||
                _cachedParameters.Length != animator.parameterCount)
            {
                _cachedController = controller;
                _cachedParameters = animator.parameters;

                _paramIndexByHash.Clear();
                for (var i = 0; i < _cachedParameters.Length; i++)
                    _paramIndexByHash[_cachedParameters[i].nameHash] = i;
            }

            return _cachedParameters;
        }

        public int IndexPlusOne(Animator animator, int nameHash)
        {
            if (!animator || !animator.runtimeAnimatorController)
                return 0;

            GetParameters(animator);
            return _paramIndexByHash.TryGetValue(nameHash, out var index) ? index + 1 : 0;
        }

        public bool Resolve(Animator animator, ref NetAnimatorRPC action)
        {
            switch (action.type)
            {
                case NetAnimatorAction.SetBool:
                    return ResolveParamHash(animator, ref action._bool.nameHash, action._bool.paramIndexPlusOne);
                case NetAnimatorAction.SetFloat:
                    return ResolveParamHash(animator, ref action._float.nameHash, action._float.paramIndexPlusOne);
                case NetAnimatorAction.SetInteger:
                    return ResolveParamHash(animator, ref action._integer.nameHash, action._integer.paramIndexPlusOne);
                case NetAnimatorAction.SetTrigger:
                    return ResolveParamHash(animator, ref action._trigger.nameHash, action._trigger.paramIndexPlusOne);
                case NetAnimatorAction.ResetTrigger:
                    return ResolveParamHash(animator, ref action._resetTrigger.nameHash, action._resetTrigger.paramIndexPlusOne);
                default:
                    return true;
            }
        }

        private bool ResolveParamHash(Animator animator, ref int nameHash, int paramIndexPlusOne)
        {
            if (paramIndexPlusOne <= 0)
                return true;

            var parameters = GetParameters(animator);
            int index = paramIndexPlusOne - 1;

            if (index >= parameters.Length)
                return false;

            nameHash = parameters[index].nameHash;
            return true;
        }
    }
}
#endif
