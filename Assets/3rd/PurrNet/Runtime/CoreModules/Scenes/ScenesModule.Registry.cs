using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine.SceneManagement;

namespace PurrNet.Modules
{
    public partial class ScenesModule
    {
        // Owns the two lookup directions and the order exposed by ScenesModule.scenes.
        // An action can arrive before its Unity scene is loaded.
        [DontPack]
        private struct SceneRegistry
        {
            private readonly Dictionary<SceneID, SceneState> _states;
            private readonly Dictionary<Scene, SceneID> _ids;
            private readonly List<SceneID> _order;
            private readonly HashSet<SceneID> _actions;
            private ushort _nextId;

            public SceneRegistry(ushort firstId)
            {
                _states = new Dictionary<SceneID, SceneState>();
                _ids = new Dictionary<Scene, SceneID>(SceneEqualityComparer.instance);
                _order = new List<SceneID>();
                _actions = new HashSet<SceneID>();
                _nextId = firstId;
            }

            public IReadOnlyList<SceneID> order => _order;
            public IReadOnlyDictionary<SceneID, SceneState> states => _states;
            public int Count => _order.Count;
            public SceneID this[int index] => _order[index];
            public Dictionary<SceneID, SceneState>.Enumerator GetEnumerator() => _states.GetEnumerator();

            public SceneID lastId => new((ushort)(_nextId - 1));
            public SceneID NextCandidate() => new(_nextId++);

            public void ContinueAfter(SceneID id)
            {
                int next = id.id + 1;
                if (next > _nextId && next <= ushort.MaxValue)
                    _nextId = (ushort)next;
            }

            public bool Contains(SceneID id) => _states.ContainsKey(id);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool TryGetState(SceneID id, out SceneState state) => _states.TryGetValue(id, out state);

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool TryGetId(Scene scene, out SceneID id) => _ids.TryGetValue(scene, out id);

            public Scene GetSceneAt(int index) => _states[_order[index]].scene;
            public void MarkAction(SceneID id) => _actions.Add(id);
            public bool HasAction(SceneID id) => _actions.Contains(id);
            public void ForgetPendingAction(SceneID id)
            {
                if (!_states.ContainsKey(id))
                    _actions.Remove(id);
            }

            public bool HasStateFor(Scene scene)
            {
                // After disconnect _ids can still contain a scene whose state was cleared.
                foreach (var state in _states.Values)
                {
                    if (state.scene.handle == scene.handle)
                        return true;
                }
                return false;
            }

            public bool TryGetByBuildIndex(int buildIndex, out SceneID id)
            {
                for (int i = 0; i < _order.Count; i++)
                {
                    var candidate = _order[i];
                    if (_states.TryGetValue(candidate, out var state) && state.scene.buildIndex == buildIndex)
                    {
                        id = candidate;
                        return true;
                    }
                }

                id = default;
                return false;
            }

            public int CountLoaded()
            {
                int count = 0;
                for (int i = 0; i < _order.Count; i++)
                {
                    if (_states.TryGetValue(_order[i], out var state) &&
                        !IsDontDestroyOnLoadScene(state.scene) && state.scene.isLoaded)
                        count++;
                }
                return count;
            }

            public void Add(Scene scene, PurrSceneSettings settings, SceneID id)
            {
                _states.Add(id, new SceneState(scene, settings));
                _ids.Add(scene, id);
                _order.Add(id);
            }

            public bool SetVisibility(SceneID id, bool isPublic)
            {
                if (!_states.TryGetValue(id, out var state))
                    return false;

                state.settings.isPublic = isPublic;
                _states[id] = state;
                return true;
            }

            public bool Remove(Scene scene, out SceneID id)
            {
                if (!_ids.TryGetValue(scene, out id))
                    return false;

                _states.Remove(id);
                _ids.Remove(scene);
                _order.Remove(id);
                _actions.Remove(id);
                return true;
            }

            public void RefreshTransfer(Scene scene, PurrSceneSettings settings, SceneID id)
            {
                _states[id] = new SceneState(scene, settings);
                _actions.Add(id);
            }

            // The caller has delivered both conflicting unloads before installing this binding.
            public void BindTransfer(Scene scene, PurrSceneSettings settings, SceneID id)
            {
                _states[id] = new SceneState(scene, settings);
                _ids[scene] = id;
                _actions.Add(id);
                if (!_order.Contains(id))
                    _order.Add(id);
            }

            // Promotion discards stale entries silently. A scene may already map to a newer ID.
            public void Promote(SceneOperations operations)
            {
                for (int i = _order.Count - 1; i >= 0; i--)
                {
                    var id = _order[i];
                    bool found = _states.TryGetValue(id, out var state);
                    if (found && state.scene.IsValid() && state.scene.isLoaded)
                        continue;

                    if (found)
                        _states.Remove(id);
                    _order.RemoveAt(i);
                    _actions.Remove(id);
                    operations.CancelUnload(id);

                    if (found && _ids.TryGetValue(state.scene, out var mappedId) && mappedId == id)
                        _ids.Remove(state.scene);
                }

                // Do not reuse an ID that another peer may still be unloading.
                for (int i = 0; i < _order.Count; i++)
                    ContinueAfter(_order[i]);
            }

            // Keep reverse lookups for surviving manager scenes through the final callbacks.
            public void ClearStatesOnDisconnect(Scene retained = default)
            {
                foreach (var (id, state) in _states)
                {
                    var scene = state.scene;
                    if (scene.IsValid() && (scene == retained || IsDontDestroyOnLoadScene(scene)))
                        continue;
                    _ids.Remove(scene);
                    _order.Remove(id);
                }
                _actions.Clear();
                _states.Clear();
            }
        }
    }
}
