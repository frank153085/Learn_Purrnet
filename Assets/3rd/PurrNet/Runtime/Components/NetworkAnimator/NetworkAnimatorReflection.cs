#if UNITY_ANIMATION
using System.Collections.Generic;
using UnityEngine;

namespace PurrNet
{
    public sealed partial class NetworkAnimator
    {
        private bool _wasController;

        private static bool CanApplyParameters(Animator animator) => animator && animator.isActiveAndEnabled;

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

        [DontPack]
        private struct ParameterState
        {
            private AnimatorParameterLayout _layout;
            private HashSet<int> _dontSyncHashes;
            private Dictionary<int, int> _intValues;
            private Dictionary<int, float> _floatValues;
            private Dictionary<int, bool> _boolValues;
            private Dictionary<int, float> _layerWeights;
            private List<NetAnimatorRPC> _pendingTriggerActions;
            private bool _hasPending;

            public static ParameterState Create() => new()
            {
                _layout = AnimatorParameterLayout.Create(),
                _dontSyncHashes = new(),
                _intValues = new(),
                _floatValues = new(),
                _boolValues = new(),
                _layerWeights = new(),
                _pendingTriggerActions = new()
            };

            // Switching animator instances resets values and triggers. Changing only
            // the controller invalidates the layout lazily and keeps pending state.
            public void Rebind(Animator animator, List<string> excluded)
            {
                _layout.Invalidate();
                _boolValues.Clear();
                _floatValues.Clear();
                _intValues.Clear();
                _layerWeights.Clear();
                _pendingTriggerActions.Clear();
                _hasPending = false;
                _dontSyncHashes.Clear();
                AddExclusions(animator, excluded, true);
                Capture(animator);
            }

            public void AddExclusions(Animator animator, List<string> excluded, bool requireInitialized)
            {
                for (var i = 0; i < excluded.Count; i++)
                    _dontSyncHashes.Add(Animator.StringToHash(excluded[i]));

                if (!animator || (requireInitialized && !animator.isInitialized))
                    return;

                var animParams = animator.parameters;
                for (var i = 0; i < animParams.Length; i++)
                {
                    int hash = animParams[i].nameHash;
                    if (animator.IsParameterControlledByCurve(hash))
                        _dontSyncHashes.Add(hash);
                }
            }

            public bool IsExcluded(int hash) => _dontSyncHashes.Contains(hash);

            public float GetLayerWeight(Animator animator, int layerIndex) =>
                !CanApplyParameters(animator) && _layerWeights.TryGetValue(layerIndex, out var weight)
                    ? weight
                    : animator.GetLayerWeight(layerIndex);

            public float GetFloat(Animator animator, int nameHash) =>
                !CanApplyParameters(animator) && _floatValues.TryGetValue(nameHash, out var value)
                    ? value
                    : animator.GetFloat(nameHash);

            public bool GetBool(Animator animator, int nameHash) =>
                !CanApplyParameters(animator) && _boolValues.TryGetValue(nameHash, out var value)
                    ? value
                    : animator.GetBool(nameHash);

            public int GetInteger(Animator animator, int nameHash) =>
                !CanApplyParameters(animator) && _intValues.TryGetValue(nameHash, out var value)
                    ? value
                    : animator.GetInteger(nameHash);

            public void Defer(int nameHash, float value)
            {
                _floatValues[nameHash] = value;
                _hasPending = true;
            }

            public void Defer(int nameHash, int value)
            {
                _intValues[nameHash] = value;
                _hasPending = true;
            }

            public void Defer(int nameHash, bool value)
            {
                _boolValues[nameHash] = value;
                _hasPending = true;
            }

            public NetAnimatorActionBatch Reconcile(Animator animator, bool isIk) =>
                NetAnimatorActionBatch.CreateReconcile(_dontSyncHashes, animator, isIk,
                    _boolValues, _floatValues, _intValues, _layout.GetParameters(animator));

            public NetAnimatorActionBatch ReconcileTime(Animator animator) =>
                NetAnimatorActionBatch.CreateTimeReconcile(_dontSyncHashes, animator,
                    _boolValues, _floatValues, _intValues, _layout.GetParameters(animator));

            public ResetTrigger ResetTrigger(Animator animator, int nameHash)
            {
                var resetTrigger = new ResetTrigger
                    { nameHash = nameHash, paramIndexPlusOne = _layout.IndexPlusOne(animator, nameHash) };
                if (CanApplyParameters(animator))
                    resetTrigger.Apply(animator);
                else
                    QueuePendingTrigger(new NetAnimatorRPC(resetTrigger));
                return resetTrigger;
            }

            public SetTrigger SetTrigger(Animator animator, int nameHash)
            {
                var trigger = new SetTrigger
                    { nameHash = nameHash, paramIndexPlusOne = _layout.IndexPlusOne(animator, nameHash) };
                if (CanApplyParameters(animator))
                    trigger.Apply(animator);
                else
                    QueuePendingTrigger(new NetAnimatorRPC(trigger));
                return trigger;
            }

            public SetFloat SetFloat(Animator animator, int nameHash, float value)
            {
                var setFloat = new SetFloat
                    { nameHash = nameHash, value = value, paramIndexPlusOne = _layout.IndexPlusOne(animator, nameHash) };
                if (CanApplyParameters(animator))
                    setFloat.Apply(animator);
                else
                    _hasPending = true;
                _floatValues[nameHash] = value;
                return setFloat;
            }

            public SetFloat SetFloat(Animator animator, int nameHash, float value, float dampTime, float deltaTime)
            {
                float damped;
                if (CanApplyParameters(animator))
                {
                    animator.SetFloat(nameHash, value, dampTime, deltaTime);
                    damped = animator.GetFloat(nameHash);
                }
                else
                {
                    damped = value;
                    _hasPending = true;
                }

                var setFloat = new SetFloat
                    { nameHash = nameHash, value = damped, paramIndexPlusOne = _layout.IndexPlusOne(animator, nameHash) };
                _floatValues[nameHash] = damped;
                return setFloat;
            }

            public SetBool SetBool(Animator animator, int nameHash, bool value)
            {
                var setBool = new SetBool
                    { nameHash = nameHash, value = value, paramIndexPlusOne = _layout.IndexPlusOne(animator, nameHash) };
                if (CanApplyParameters(animator))
                    setBool.Apply(animator);
                else
                    _hasPending = true;
                _boolValues[nameHash] = value;
                return setBool;
            }

            public SetInteger SetInteger(Animator animator, int nameHash, int value)
            {
                var setInteger = new SetInteger
                    { nameHash = nameHash, value = value, paramIndexPlusOne = _layout.IndexPlusOne(animator, nameHash) };
                if (CanApplyParameters(animator))
                    setInteger.Apply(animator);
                else
                    _hasPending = true;
                _intValues[nameHash] = value;
                return setInteger;
            }

            public SetLayerWeight SetLayerWeight(Animator animator, int layerIndex, float weight)
            {
                var setLayerWeight = new SetLayerWeight { layerIndex = layerIndex, weight = weight };
                if (CanApplyParameters(animator))
                    setLayerWeight.Apply(animator);
                else
                    _hasPending = true;
                CacheLayerWeight(layerIndex, weight);
                return setLayerWeight;
            }

            public void Capture(Animator animator)
            {
                if (!CanApplyParameters(animator) || !animator.runtimeAnimatorController)
                    return;

                var animParams = _layout.GetParameters(animator);

                for (var i = 0; i < animParams.Length; i++)
                {
                    var param = animParams[i];

                    if (_dontSyncHashes.Contains(param.nameHash))
                        continue;

                    switch (param.type)
                    {
                        case AnimatorControllerParameterType.Bool:
                            _boolValues[param.nameHash] = animator.GetBool(param.nameHash);
                            break;
                        case AnimatorControllerParameterType.Float:
                            _floatValues[param.nameHash] = animator.GetFloat(param.nameHash);
                            break;
                        case AnimatorControllerParameterType.Int:
                            _intValues[param.nameHash] = animator.GetInteger(param.nameHash);
                            break;
                    }
                }

                var layerCount = animator.layerCount;
                for (var i = 1; i < layerCount; i++)
                    _layerWeights[i] = animator.GetLayerWeight(i);
            }

            public void CheckForChanges(NetworkAnimator owner)
            {
                var animator = owner._animator;
                if (!CanApplyParameters(animator) || !animator.runtimeAnimatorController)
                    return;

                var animParams = _layout.GetParameters(animator);

                for (var i = 0; i < animParams.Length; i++)
                {
                    var param = animParams[i];

                    if (_dontSyncHashes.Contains(param.nameHash))
                        continue;

                    switch (param.type)
                    {
                        case AnimatorControllerParameterType.Bool:
                        {
                            var current = animator.GetBool(param.nameHash);

                            if (_boolValues.TryGetValue(param.nameHash, out var v) && v == current)
                                continue;

                            var setBool = new SetBool
                            {
                                value = current,
                                nameHash = param.nameHash,
                                paramIndexPlusOne = i + 1
                            };

                            _boolValues[param.nameHash] = setBool.value;

                            owner.IfSameReplace(new NetAnimatorRPC(setBool),
                                (a, b) => a._bool.nameHash == b._bool.nameHash);
                            break;
                        }
                        case AnimatorControllerParameterType.Float:
                        {
                            var current = animator.GetFloat(param.nameHash);

                            if (_floatValues.TryGetValue(param.nameHash, out var v) &&
                                Mathf.Approximately(v, current))
                                continue;

                            var setFloat = new SetFloat
                            {
                                value = current,
                                nameHash = param.nameHash,
                                paramIndexPlusOne = i + 1
                            };

                            _floatValues[param.nameHash] = setFloat.value;

                            owner.IfSameReplace(new NetAnimatorRPC(setFloat),
                                (a, b) => a._float.nameHash == b._float.nameHash);
                            break;
                        }
                        case AnimatorControllerParameterType.Int:
                        {
                            var current = animator.GetInteger(param.nameHash);

                            if (_intValues.TryGetValue(param.nameHash, out var v) && v == current)
                                continue;

                            var setInteger = new SetInteger
                            {
                                value = current,
                                nameHash = param.nameHash,
                                paramIndexPlusOne = i + 1
                            };

                            _intValues[param.nameHash] = setInteger.value;

                            owner.IfSameReplace(new NetAnimatorRPC(setInteger),
                                (a, b) => a._integer.nameHash == b._integer.nameHash);
                            break;
                        }
                    }
                }

                CheckForLayerWeightChanges(owner, animator);
            }

            private void CheckForLayerWeightChanges(NetworkAnimator owner, Animator animator)
            {
                var layerCount = animator.layerCount;

                for (var i = 1; i < layerCount; i++)
                {
                    var current = animator.GetLayerWeight(i);

                    if (_layerWeights.TryGetValue(i, out var v) && Mathf.Approximately(v, current))
                        continue;

                    _layerWeights[i] = current;

                    owner.IfSameReplace(new NetAnimatorRPC(new SetLayerWeight { layerIndex = i, weight = current }),
                        (a, b) => a._setLayerWeight.layerIndex.value == b._setLayerWeight.layerIndex.value);
                }
            }

            private void CacheLayerWeight(int layerIndex, float weight)
            {
                // Unity pins the base layer weight to one.
                if (layerIndex > 0)
                    _layerWeights[layerIndex] = weight;
            }

            public bool PrepareIncoming(Animator animator, ref NetAnimatorRPC action)
            {
                if (!_layout.Resolve(animator, ref action))
                    return false;

                bool hasCachedValue = CacheActionState(action);
                if (CanApplyParameters(animator) || !IsCachedStateAction(action.type))
                    return true;

                if (hasCachedValue)
                    _hasPending = true;
                else if (action.type is NetAnimatorAction.SetTrigger or NetAnimatorAction.ResetTrigger)
                    QueuePendingTrigger(action);
                return false;
            }

            private bool CacheActionState(NetAnimatorRPC action)
            {
                switch (action.type)
                {
                    case NetAnimatorAction.SetBool:
                        _boolValues[action._bool.nameHash] = action._bool.value;
                        return true;
                    case NetAnimatorAction.SetFloat:
                        _floatValues[action._float.nameHash] = action._float.value;
                        return true;
                    case NetAnimatorAction.SetInteger:
                        _intValues[action._integer.nameHash] = action._integer.value;
                        return true;
                    case NetAnimatorAction.SetLayerWeight:
                        CacheLayerWeight(action._setLayerWeight.layerIndex, action._setLayerWeight.weight);
                        return true;
                    default:
                        return false;
                }
            }

            private static bool IsCachedStateAction(NetAnimatorAction action)
            {
                return action is NetAnimatorAction.SetBool or NetAnimatorAction.SetFloat or
                    NetAnimatorAction.SetInteger or NetAnimatorAction.SetTrigger or
                    NetAnimatorAction.ResetTrigger or NetAnimatorAction.SetLayerWeight;
            }

            private static int GetTriggerNameHash(NetAnimatorRPC action)
            {
                return action.type == NetAnimatorAction.SetTrigger
                    ? action._trigger.nameHash
                    : action._resetTrigger.nameHash;
            }

            public void QueuePendingTrigger(NetAnimatorRPC action)
            {
                int nameHash = GetTriggerNameHash(action);

                for (int i = _pendingTriggerActions.Count - 1; i >= 0; i--)
                {
                    if (GetTriggerNameHash(_pendingTriggerActions[i]) == nameHash)
                        _pendingTriggerActions.RemoveAt(i);
                }

                _pendingTriggerActions.Add(action);
                _hasPending = true;
            }

            public void ApplyPending(Animator animator)
            {
                if (!_hasPending || !CanApplyParameters(animator) ||
                    !animator.runtimeAnimatorController)
                    return;

                var animParams = _layout.GetParameters(animator);
                for (var i = 0; i < animParams.Length; i++)
                {
                    var param = animParams[i];
                    switch (param.type)
                    {
                        case AnimatorControllerParameterType.Bool:
                            if (_boolValues.TryGetValue(param.nameHash, out var boolValue))
                                animator.SetBool(param.nameHash, boolValue);
                            break;
                        case AnimatorControllerParameterType.Float:
                            if (_floatValues.TryGetValue(param.nameHash, out var floatValue))
                                animator.SetFloat(param.nameHash, floatValue);
                            break;
                        case AnimatorControllerParameterType.Int:
                            if (_intValues.TryGetValue(param.nameHash, out var intValue))
                                animator.SetInteger(param.nameHash, intValue);
                            break;
                        case AnimatorControllerParameterType.Trigger:
                        default:
                            break;
                    }
                }

                var layerCount = animator.layerCount;
                foreach (var (layerIndex, weight) in _layerWeights)
                {
                    if (layerIndex < layerCount)
                        animator.SetLayerWeight(layerIndex, weight);
                }

                for (var i = 0; i < _pendingTriggerActions.Count; i++)
                    _pendingTriggerActions[i].Apply(animator);
                _pendingTriggerActions.Clear();

                _hasPending = false;
            }
        }
    }
}
#endif
