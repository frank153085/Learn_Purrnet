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
            private bool _processing;
            private bool _flushingUnloads;
            private uint _batchVersion;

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
                ++_batchVersion;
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
                if (_processing || _actions.Count == 0)
                    return;

                _processing = true;
                uint version = _batchVersion;
                try
                {
                    var action = _actions.Peek();
                    bool consumed = action.type switch
                    {
                        SceneActionType.Load => TryLoad(action.loadSceneAction),
                        SceneActionType.LoadAddressable => LoadAddressable(action.loadAddressableSceneAction),
                        SceneActionType.Unload => TryUnload(action.unloadSceneAction),
                        SceneActionType.SetActive => TrySetActive(action.setActiveSceneAction.sceneID),
                        _ => true
                    };
                    if (consumed && version == _batchVersion)
                        _actions.Dequeue();
                }
                finally
                {
                    _processing = false;
                }
            }

            private bool TrySetActive(SceneID id)
            {
                if (_owner.IsScenePending(id))
                    return false;
                if (_owner._registry.TryGetState(id, out var state) && state.scene.isLoaded)
                    SceneManager.SetActiveScene(state.scene);
                return true;
            }

            private bool TryLoad(LoadSceneAction action)
            {
                if (_owner._networkManager.isHost && !_owner._asServer)
                    return true;

                // A reconnect can repeat a first-batch load when joining a public scene.
                if (_owner._registry.Contains(action.sceneID) || _owner.IsScenePending(action.sceneID))
                {
                    _owner._registry.MarkAction(action.sceneID);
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
                    return true;
                }

                if (operation == null)
                    return true;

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
                _owner._registry.MarkAction(action.sceneID);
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
                var id = action.sceneID;
                if (_owner.IsScenePending(id))
                    return false;
                // A repeated unload may already have been consumed by a single load.
                if (!_owner._registry.TryGetState(id, out var state))
                    return true;
                if (_owner._networkManager.isHost && !_owner._asServer)
                {
                    _owner.RemoveScene(state.scene);
                    return true;
                }

                if (_owner._registry.CountLoaded() == 1)
                    return false;
#if ADDRESSABLES_PURRNET_SUPPORT
                if (_owner.TryUnloadAddressableScene(id, action.options))
                    return true;
#endif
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
                if (_owner._registry.TryGetId(scene, out _))
                    return;

                var pathHash = Hash.Hash(scene.path);
                for (int i = 0; i < _loads.Count; i++)
                {
                    var load = _loads[i];
                    if (load.scenePathHash != pathHash || load.settings.mode != mode)
                        continue;

                    // The matching load stays pending through all three load callbacks.
                    _owner._registry.MarkAction(load.idToAssign);
                    try
                    {
                        _owner.AddScene(scene, load.settings, load.idToAssign);
                    }
                    finally
                    {
                        // Transfer or a nested load may have removed an earlier entry.
                        _loads.Remove(load);
                    }
                    return;
                }
            }

            public void DiscardStaleLoads(IReadOnlyDictionary<SceneID, uint> targets)
            {
                for (int i = _loads.Count - 1; i >= 0; i--)
                {
                    var load = _loads[i];
                    if (!targets.TryGetValue(load.idToAssign, out var pathHash) || load.scenePathHash != pathHash)
                    {
                        _loads.RemoveAt(i);
                        if (!targets.ContainsKey(load.idToAssign))
                            _owner._registry.ForgetPendingAction(load.idToAssign);
                    }
                }
            }

            public void DeferUnload(SceneID id) => _unloads.Add(id);
            public void CancelUnload(SceneID id) => _unloads.Remove(id);

            public void FlushUnloadEvents()
            {
                if (_flushingUnloads || _unloads.Count == 0)
                    return;

                _flushingUnloads = true;
                try
                {
                    // Consume before callbacks, which can flush recursively or cancel a later event.
                    while (_unloads.Count > 0)
                    {
                        var id = _unloads[0];
                        _unloads.RemoveAt(0);
                        _owner.PlayUnloadEventsForScene(id);
                    }
                }
                finally
                {
                    _flushingUnloads = false;
                }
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
                        if (!_registry.Contains(id) && server.TryGetSceneState(id, out var loaded))
                        {
                            _registry.MarkAction(id);
                            AddScene(loaded.scene, loaded.settings, id);
                        }
                        break;
                    case SceneActionType.Unload:
                        // The server has already removed its mapping before broadcasting.
                        if (_registry.TryGetState(id, out var unloaded))
                            RemoveScene(unloaded.scene);
                        break;
                }
            }
        }
    }
}
