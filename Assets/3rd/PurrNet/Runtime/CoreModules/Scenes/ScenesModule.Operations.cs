using System.Collections.Generic;
using PurrNet.Logging;
using UnityEngine;
using UnityEngine.SceneManagement;
using Hash = PurrNet.Utils.Hasher;

namespace PurrNet.Modules
{
    public partial class ScenesModule
    {
        private const string SceneLogSource = nameof(ScenesModule) + ".cs";

        // One batch receipt or fixed update attempts the head once. Leave it in
        // place while Unity or a scene callback can re-enter the module.
        internal sealed class SceneOperations
        {
            private readonly ScenesModule _owner;
            private readonly Queue<SceneAction> _actions = new();
            private readonly List<PendingSceneOperation> _loads = new();
            private readonly List<SceneID> _unloads = new();
            private bool _transferring;

            public SceneOperations(ScenesModule owner) => _owner = owner;

            public IReadOnlyList<PendingSceneOperation> pending => _loads;

            public void BeginTransfer() => _transferring = true;

            public void ReceiveFirstBatch(List<SceneAction> actions)
            {
                if (!_transferring)
                {
                    _owner.HandleScenes(actions);
                    return;
                }

                // Keep in-flight Unity loads for reconciliation, drop only queued actions.
                _transferring = false;
                _actions.Clear();
                _owner.ReconcileTransferScenes(actions);
            }

            public void Enqueue(List<SceneAction> actions)
            {
                for (int i = 0; i < actions.Count; i++)
                    _actions.Enqueue(actions[i]);

                ProcessNext();
            }

            public void ProcessNext()
            {
                if (_actions.Count == 0)
                    return;

                var action = _actions.Peek();
                bool consumed = action.type switch
                {
                    SceneActionType.Load => TryLoad(action.loadSceneAction),
                    SceneActionType.LoadAddressable => LoadAddressable(action.loadAddressableSceneAction),
                    SceneActionType.Unload => TryUnload(action.unloadSceneAction),
                    _ => false
                };
                if (consumed)
                    _actions.Dequeue();
            }

            private bool TryLoad(LoadSceneAction action)
            {
                if (_owner._networkManager.isHost && !_owner._asServer)
                    return true;

                // A reconnect can repeat a first-batch load when joining a public scene.
                if (_owner._scenes.ContainsKey(action.sceneID) || _owner.IsScenePending(action.sceneID))
                {
                    _owner._sceneActionScenes.Add(action.sceneID);
                    return true;
                }

                int buildIndex = BuildIndexFromScenePathHash(action.scenePathHash);
                if (buildIndex == -1)
                {
                    PurrLogger.LogError($"Scene with path hash '{action.scenePathHash}' not found in build settings",
                        filePath: SceneLogSource);
                    return true;
                }

                AsyncOperation operation;
                try
                {
                    operation = SceneManager.LoadSceneAsync(buildIndex, action.GetLoadSceneParameters());
                }
                catch (System.Exception e)
                {
                    PurrLogger.LogError($"Error loading scene: {e}", filePath: SceneLogSource);
                    return false;
                }

                if (action.parameters.mode == LoadSceneMode.Single)
                    _owner.RemoveScenesReplacedBySingleLoad();

                Track(new PendingSceneOperation
                {
                    buildIndex = buildIndex,
                    scenePathHash = action.scenePathHash,
                    settings = action.parameters,
                    idToAssign = action.sceneID,
                    operation = operation
                });
                _owner._sceneActionScenes.Add(action.sceneID);
                return true;
            }

            private bool LoadAddressable(LoadAddressableSceneAction action)
            {
                if (_owner._networkManager.isHost && !_owner._asServer)
                    return true;

#if ADDRESSABLES_PURRNET_SUPPORT
                _owner.ProcessLoadAddressableAction(action);
#else
                PurrLogger.LogError("Received LoadAddressable scene action but Addressables support is not available",
                    filePath: SceneLogSource);
#endif
                return true;
            }

            private bool TryUnload(UnloadSceneAction action)
            {
                if (_owner.GetCurrentLoadedScenes() == 1)
                    return false;

                var id = action.sceneID;
                if (_owner._networkManager.isHost && !_owner._asServer)
                {
                    DeferUnload(id);
                    return true;
                }

                if (_owner.IsScenePending(id))
                    return false;
#if ADDRESSABLES_PURRNET_SUPPORT
                if (_owner.TryUnloadAddressableScene(id, action.options))
                    return true;
#endif
                if (!_owner._scenes.TryGetValue(id, out var state))
                {
                    PurrLogger.LogError($"Couldn't find scene with index {id} to unload", filePath: SceneLogSource);
                    return false;
                }

                SceneManager.UnloadSceneAsync(state.scene, action.options);
                _owner.RemoveScene(state.scene);
                return true;
            }

            public void Track(PendingSceneOperation operation) => _loads.Add(operation);

            public bool IsBuildPending(SceneID id, uint? pathHash = null)
            {
                for (int i = 0; i < _loads.Count; i++)
                {
                    var load = _loads[i];
                    if (load.idToAssign == id && (!pathHash.HasValue || load.scenePathHash == pathHash.Value))
                        return true;
                }
                return false;
            }

            public void CompleteLoad(Scene scene, LoadSceneMode mode)
            {
                var pathHash = Hash.Hash(scene.path);
                for (int i = 0; i < _loads.Count; i++)
                {
                    var load = _loads[i];
                    if (load.scenePathHash != pathHash || load.settings.mode != mode)
                        continue;

                    // The matching load stays pending through all three load callbacks.
                    _owner._sceneActionScenes.Add(load.idToAssign);
                    _owner.AddScene(scene, load.settings, load.idToAssign);
                    _loads.RemoveAt(i);
                    return;
                }
            }

            public void DiscardStaleLoads(IReadOnlyDictionary<SceneID, uint> targets)
            {
                for (int i = _loads.Count - 1; i >= 0; i--)
                {
                    var load = _loads[i];
                    if (!targets.TryGetValue(load.idToAssign, out var pathHash) || load.scenePathHash != pathHash)
                        _loads.RemoveAt(i);
                }
            }

            public void DeferUnload(SceneID id) => _unloads.Add(id);
            public void CancelUnload(SceneID id) => _unloads.Remove(id);

            public void FlushUnloadEvents()
            {
                if (_unloads.Count == 0)
                    return;

                // An unload callback can append another event for this tick.
                for (int i = 0; i < _unloads.Count; i++)
                    _owner.PlayUnloadEventsForScene(_unloads[i]);
                _unloads.Clear();
            }
        }

        private static SceneID TargetOf(in SceneAction action) => action.type switch
        {
            SceneActionType.Load => action.loadSceneAction.sceneID,
            SceneActionType.LoadAddressable => action.loadAddressableSceneAction.sceneID,
            SceneActionType.Unload => action.unloadSceneAction.sceneID,
            SceneActionType.SetActive => action.setActiveSceneAction.sceneID,
            _ => default
        };

        private void HandleScenes(List<SceneAction> actions)
        {
            if (!_networkManager.isServer && !_asServer)
            {
                _operations.Enqueue(actions);
                return;
            }

            var server = _networkManager.GetModule<ScenesModule>(true);
            for (int i = 0; i < actions.Count; i++)
            {
                var action = actions[i];
                var id = TargetOf(action);
                switch (action.type)
                {
                    case SceneActionType.Load:
                    case SceneActionType.LoadAddressable:
                        if (!_scenes.ContainsKey(id) && server.TryGetSceneState(id, out var loaded))
                        {
                            _sceneActionScenes.Add(id);
                            AddScene(loaded.scene, loaded.settings, id);
                        }
                        break;
                    case SceneActionType.Unload:
                        if (_scenes.ContainsKey(id) && server.TryGetSceneState(id, out var unloaded))
                            RemoveScene(unloaded.scene);
                        break;
                }
            }
        }
    }
}
