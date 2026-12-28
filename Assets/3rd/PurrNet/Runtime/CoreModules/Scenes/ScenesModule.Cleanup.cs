using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Utils;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PurrNet.Modules
{
    public partial class ScenesModule
    {
        public bool Cleanup()
        {
            if (!_wasSetup)
                return true;

            var rules = _networkManager.networkRules;
            if (rules && !rules.ShouldCleanupScenesOnDisconnect())
                return true;

            if (ApplicationContext.isQuitting || !_networkManager.isOffline)
                return true;

            if (_operations.pending.Count > 0)
                return false;

#if ADDRESSABLES_PURRNET_SUPPORT
            // FixedUpdate no longer runs on disconnect. Drain loads before unloading scenes.
            ProcessCompletedAddressableLoads();
            if (_pendingAddressableOperations.Count > 0)
                return false;
#endif
            return _cleanup.Advance(rules);
        }

        private sealed class SceneCleanup
        {
            private enum Stage
            {
                Start,
                Skip,
                CreateTemporaryScene,
                WaitOneFrame,
                UnloadScenes,
                UnloadScenesOnly,
                LoadOriginalAdditive,
                LoadOriginalSingle,
                ResetOriginal,
                UnloadTemporaryScene,
                Done
            }

            private readonly ScenesModule _owner;
            private readonly List<AsyncOperation> _pendingUnloads = new();
            private Stage _stage;
            private Scene? _temporaryScene;
            private AsyncOperation _originalLoad;

            private NetworkManager manager => _owner._networkManager;

            public SceneCleanup(ScenesModule owner) => _owner = owner;

            // Only one side of a host performs Unity operations. A transition to
            // Done is reported on the next call, keeping the original frame boundary.
            public bool Advance(NetworkRules rules)
            {
                switch (_stage)
                {
                    case Stage.Start:
                        Begin(rules);
                        break;
                    case Stage.Skip:
                        break;
                    case Stage.CreateTemporaryScene:
                        _stage = Stage.WaitOneFrame;
                        _temporaryScene = SceneManager.CreateScene("EmptyScene");
                        break;
                    case Stage.WaitOneFrame:
                        _stage = Stage.UnloadScenes;
                        break;
                    case Stage.UnloadScenes:
                        if (UnloadScenes(keepNetworkManager: false))
                            _stage = Stage.LoadOriginalAdditive;
                        break;
                    case Stage.UnloadScenesOnly:
                        if (UnloadScenes(keepNetworkManager: true))
                            Finish();
                        break;
                    case Stage.LoadOriginalAdditive:
                        LoadOriginal(additive: true);
                        break;
                    case Stage.LoadOriginalSingle:
                        LoadOriginal(additive: false);
                        break;
                    case Stage.ResetOriginal:
                        manager.ResetOriginalScene(SceneManager.GetSceneByBuildIndex(manager.originalSceneBuildIndex));
                        _stage = Stage.UnloadTemporaryScene;
                        break;
                    case Stage.UnloadTemporaryScene:
                        if (_temporaryScene.HasValue)
                        {
                            if (_temporaryScene.Value.IsValid())
                                SceneManager.UnloadSceneAsync(_temporaryScene.Value);
                            _temporaryScene = null;
                        }
                        else Finish();
                        break;
                    case Stage.Done:
                        return true;
                }
                return false;
            }

            private void Begin(NetworkRules rules)
            {
                if (rules && rules.SceneCleanupModeOnDisconnect() == SceneCleanupMode.All)
                {
                    if (manager.originalSceneBuildIndex == -1)
                    {
                        PurrLogger.LogError("Unable to load original scene on cleanup because its index is invalid",
                            filePath: SceneLogSource);
                        Finish();
                        return;
                    }
                    else _stage = Stage.LoadOriginalSingle;
                }
                else
                {
                    _stage = manager.IsDontDestroyOnLoad() ? Stage.CreateTemporaryScene : Stage.UnloadScenesOnly;
                }

                if (manager.TryGetModule(!_owner._asServer, out ScenesModule other) && other._wasSetup)
                    other._cleanup._stage = Stage.Skip;
            }

            private void Finish()
            {
                if (manager.TryGetModule(!_owner._asServer, out ScenesModule other))
                    other._cleanup._stage = Stage.Done;
                _stage = Stage.Done;
            }

            private void LoadOriginal(bool additive)
            {
                if (_originalLoad == null)
                {
                    if (additive && manager.originalSceneBuildIndex == -1)
                    {
                        _stage = Stage.UnloadTemporaryScene;
                        return;
                    }

                    _originalLoad = additive
                        ? SceneManager.LoadSceneAsync(manager.originalSceneBuildIndex, LoadSceneMode.Additive)
                        : SceneManager.LoadSceneAsync(manager.originalSceneBuildIndex);
                    if (_originalLoad != null)
                        _originalLoad.allowSceneActivation = true;
                }

                if (_originalLoad is not { isDone: true })
                    return;

                if (additive)
                    _stage = Stage.ResetOriginal;
                else
                {
                    _owner._registry.ClearStatesOnDisconnect();
                    Finish();
                }
            }

            private bool UnloadScenes(bool keepNetworkManager)
            {
                if (_owner._registry.states.Count > 0)
                {
                    _pendingUnloads.Clear();
                    foreach (var (id, state) in _owner._registry)
                    {
                        var scene = state.scene;
                        if (keepNetworkManager && manager.gameObject.scene.handle == scene.handle)
                            continue;

                        if (!scene.IsValid() || !scene.isLoaded || IsDontDestroyOnLoadScene(scene))
                            continue;

#if ADDRESSABLES_PURRNET_SUPPORT
                        if (_owner.TryUnloadAddressableSceneOnCleanup(id))
                            continue;
#endif
                        _pendingUnloads.Add(SceneManager.UnloadSceneAsync(scene));
                    }
                    _owner._registry.ClearStatesOnDisconnect(keepNetworkManager ? manager.gameObject.scene : default);
                }

                for (int i = 0; i < _pendingUnloads.Count; i++)
                {
                    if (_pendingUnloads[i] != null && !_pendingUnloads[i].isDone)
                        return false;
                }

#if ADDRESSABLES_PURRNET_SUPPORT
                if (!_owner.ArePendingAddressableUnloadsDone())
                    return false;
#endif
                return true;
            }
        }
    }
}
