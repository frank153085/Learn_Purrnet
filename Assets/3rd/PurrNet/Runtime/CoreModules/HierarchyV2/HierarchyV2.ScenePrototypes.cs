using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Pooling;
using PurrNet.Utils;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PurrNet.Modules
{
    public partial class HierarchyV2
    {
        // The pools belong to NetworkPoolManager. This hierarchy owns the captured defaults.
        // Keep the mutable state inline and bind packet callbacks on HierarchyV2.
        [DontPack]
        private struct ScenePrototypes
        {
            private readonly HierarchyV2 _hierarchy;
            private readonly HierarchyPool _scenePool;
            private readonly HierarchyPool _prefabsPool;
            private readonly List<GameObjectPrototype> _defaultPrototypes;
            private bool _ready;

            public PoolPair pools => new(_scenePool, _prefabsPool);

            public ScenePrototypes(HierarchyV2 hierarchy)
            {
                _hierarchy = hierarchy;
                _defaultPrototypes = new List<GameObjectPrototype>();
                _ready = false;
                var manager = hierarchy._manager;
                _scenePool = NetworkPoolManager.GetScenePool(hierarchy._scene, hierarchy._sceneId, manager);
                _scenePool.Warmup(manager.prefabResolver.GetScenePrefabs(hierarchy._sceneId));
                _prefabsPool = NetworkPoolManager.GetPool(manager);
            }

            public void Setup()
            {
                if (_hierarchy._manager.TryGetModule<HierarchyFactory>(!_hierarchy._asServer, out var factory) &&
                    factory.TryGetHierarchy(_hierarchy._sceneId, out var other))
                {
                    if (other._prototypes._ready)
                    {
                        _ready = true;
                        return;
                    }
                }

                if (_ready)
                    return;

                _defaultPrototypes.Clear();

                var allSceneIdentities = ListPool<NetworkIdentity>.Instantiate();
                SceneObjectsModule.GetSceneIdentities(_hierarchy._scene, allSceneIdentities,
                    _hierarchy._manager.networkRules.ShouldIncludeInstantiatedSceneObjects());

                var roots = HashSetPool<NetworkIdentity>.Instantiate();

                var count = allSceneIdentities.Count;
                for (int i = 0; i < count; i++)
                {
                    var identity = allSceneIdentities[i];
                    if (!identity)
                        continue;

                    var root = identity.GetRootIdentity();

                    if (!root || !roots.Add(root))
                        continue;

                    if (root.skipSceneAutoSpawning)
                        continue;

                    var children = ListPool<NetworkIdentity>.Instantiate();
                    root.GetComponentsInChildren(true, children);

                    // don't spawn scene objects that don't pass the filters
                    for (int j = 0; j < children.Count; j++)
                    {
                        if (children[j].skipSceneAutoSpawning)
                            children.RemoveAt(j--);
                    }

                    var cc = children.Count;
                    if (cc == 0)
                    {
                        ListPool<NetworkIdentity>.Destroy(children);
                        continue;
                    }

                    onPreSpawn?.Invoke(root.gameObject, true);

                    var pid = -i - 2;

                    for (int j = 0; j < cc; j++)
                    {
                        var child = children[j];

                        if (child.isSetup)
                            continue;

                        var trs = child.transform;
                        var first = trs.GetComponent<NetworkIdentity>();

                        child.PreparePrefabInfo(pid, child == first ? j : first.componentIndex, true, true);

                        if (!_hierarchy._asServer)
                            child.ResetIdentity();
                    }

                    if (_hierarchy._asServer)
                    {
                        _hierarchy.SpawnSceneObject(children);
                    }
                    else
                    {
                        for (var j = 0; j < cc; j++)
                            _scenePool.RegisterActiveScenePiece(children[j]);
                    }

                    _defaultPrototypes.Add(HierarchyPool.GetFullPrototype(root.transform, null, true));
                    ListPool<NetworkIdentity>.Destroy(children);
                }

                ListPool<NetworkIdentity>.Destroy(allSceneIdentities);
                HashSetPool<NetworkIdentity>.Destroy(roots);
                _ready = true;
            }

            public void Reconcile(SceneID sceneId)
            {
                if (sceneId != _hierarchy._sceneId)
                    return;

                if (_hierarchy._asServer)
                    return;

                _scenePool.ReconcileActiveScenePieces();
            }

            public void RestoreDefaults()
            {
                for (var i = 0; i < _defaultPrototypes.Count; i++)
                {
                    var defaultPrototype = _defaultPrototypes[i];
                    CreatePrototype(defaultPrototype, null);
                    defaultPrototype.Dispose();
                }
                _defaultPrototypes.Clear();
            }

            public GameObject CreatePrototype(GameObjectPrototype prototype, List<NetworkIdentity> createdNids)
            {
                if (!HierarchyPool.TryBuildPrototype(pools, prototype, createdNids, out var result, out var shouldActivate))
                    return null;

                return FinalizePrototypeInstance(result, prototype, shouldActivate);
            }

            public GameObject CreateUnpooledPrototype(GameObjectPrototype prototype, List<NetworkIdentity> createdNids)
            {
                if (prototype.framework.Count == 0)
                    return null;

                var poolRoot = new GameObject("[PurrNet] Unpooled Prototype Pieces")
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                poolRoot.SetActive(false);
                var temporaryPool = new HierarchyPool(poolRoot.transform, _hierarchy._manager.prefabResolver, true);

                try
                {
                    var pair = new PoolPair(_scenePool, temporaryPool, temporaryPool);
                    if (!HierarchyPool.TryBuildPrototype(pair, prototype, createdNids, out var result,
                            out var shouldActivate))
                        return null;

                    if (createdNids != null)
                    {
                        for (var i = 0; i < createdNids.Count; i++)
                        {
                            var identity = createdNids[i];
                            if (!identity || identity.prefabId < 0)
                                continue;
                            identity.PreparePrefabInfo(identity.scopedPrefabId, identity.componentIndex, false, false);
                        }
                    }

                    result = FinalizePrototypeInstance(result, prototype, shouldActivate);
                    var actual = HierarchyPool.GetFullPrototype(result.transform, null, true);
                    bool shapeMatches = HaveMatchingNetworkFramework(prototype, actual);
                    actual.Dispose();
                    if (!shapeMatches)
                    {
                        var prefabId = prototype.framework[0].pid.prefabId;
                        if (_hierarchy._manager.prefabResolver.TryGetPrefabData(prefabId, out var prefabData))
                            AsyncNetworkShapeValidator.shared.ReportMismatch(prefabData.prefab, result,
                                "the NetworkIdentity framework changed when the instance was activated");
                        else
                            PurrLogger.LogError(
                                "`InstantiateAsync` could not apply a spawn packet because its NetworkIdentity framework changed when the instance was activated.",
                                result, filePath: SpawnLogSource);
                        createdNids?.Clear();
                        UnityProxy.DestroyDirectly(result);
                        return null;
                    }

                    return result;
                }
                finally
                {
                    temporaryPool.Dispose();
                }
            }

            public GameObject FinalizePrototypeInstance(GameObject result, GameObjectPrototype prototype,
                bool shouldActivate)
            {
                var resultTrs = result.transform;
                result.transform.SetParent(null, false);

                if (prototype.parentID.HasValue)
                {
                    if (_hierarchy.TryGetIdentity(prototype.parentID.Value, out var parent))
                    {
                        result.transform.SetParent(parent.transform, false);
                        if (result.TryGetComponent<NetworkIdentity>(out var nid))
                            ParentChanges.Apply(nid, parent, prototype.path);
                        SetLocalPosAndRot(resultTrs, prototype.position, prototype.rotation, prototype.scale);
                    }
                    else
                    {
                        if (result.scene != _hierarchy._scene)
                        {
                            try
                            {
                                SceneManager.MoveGameObjectToScene(result, _hierarchy._scene);
                            }
                            catch (Exception e)
                            {
                                Debug.LogException(e);
                            }
                        }

                        if (!_hierarchy._receiver.asyncSpawns.TryParkOrphan(result, prototype))
                        {
                            PurrLogger.LogError(
                                $"Failed to find parent for '{result.name}' with id '{prototype.parentID}'.",
                                result, filePath: SpawnLogSource);
                        }
                    }
                }
                else if (prototype.defaultParentSiblingIndex.HasValue &&
                         result.TryGetComponent<NetworkIdentity>(out var nid) && nid.defaultParent)
                {
                    result.transform.SetParent(nid.defaultParent, false);
                    result.transform.SetSiblingIndex(prototype.defaultParentSiblingIndex.Value);
                    SetLocalPosAndRot(resultTrs, prototype.position, prototype.rotation, prototype.scale);
                }
                else
                {
                    if (result.scene != _hierarchy._scene)
                    {
                        try
                        {
                            SceneManager.MoveGameObjectToScene(result, _hierarchy._scene);
                        }
                        catch (Exception e)
                        {
                            Debug.LogException(e);
                        }
                    }
                    SetLocalPosAndRot(resultTrs, prototype.position, prototype.rotation, prototype.scale);
                }

                if (shouldActivate && !result.activeSelf)
                    result.SetActive(true);

                return result;
            }
        }
    }
}
