using System;
using System.Collections.Generic;
using System.Linq;
using PurrNet.Utils;
using UnityEngine;
using Object = UnityEngine.Object;
#if UNITY_6000_3_OR_NEWER
using ObjectId = UnityEngine.EntityId;
#else
using ObjectId = System.Int32;
#endif

namespace PurrNet
{
    [CreateAssetMenu(fileName = "NetworkAssets", menuName = "PurrNet/Network Assets", order = -200)]
    public class NetworkAssets : ScriptableObject
    {
        public bool autoGenerate;
        public Object folder;

        [Tooltip("When no folder is set, search all of Assets/ instead of doing nothing.")]
        public bool searchAllIfNoFolder = true;

        [Tooltip("Will also get assets from these linked NetworkAssets. This is to allow further organization.")]
        public List<NetworkAssets> linkedNetworkAssets = new();

        [Serializable]
        public class TypeToggle
        {
            public string typeName;
            public bool enabled;
        }

        [SerializeField] private List<string> _enabledTypeNames = new();
        private HashSet<string> _enabledTypeLookup;

        public HashSet<string> enabledTypeNames
        {
            get
            {
                return _enabledTypeLookup ??= new HashSet<string>(_enabledTypeNames);
            }
        }

        public List<Object> assets = new();

        [SerializeField, HideInInspector]
        private List<string> _availableTypeNames = new();
        public IReadOnlyList<string> AvailableTypeNames => _availableTypeNames;

        /// <summary>
        /// GUIDs for each asset in the assets list, used for persistent ID lookup.
        /// Populated during GenerateAssets() in editor.
        /// </summary>
        [SerializeField, HideInInspector] private List<string> _assetGuids = new();

        [NonSerialized] private NetworkAssetIndex _index = NetworkAssetIndex.Create();

        [SerializeField, HideInInspector] private List<int> _bakedIds = new();
        [SerializeField, HideInInspector] private List<Object> _bakedAssets = new();
        [SerializeField, HideInInspector] private List<string> _bakedPersistentIds = new();

        public Object GetAsset(int index) => _index.TryGetAsset(index, out var asset) ? asset : null;

        public Object GetAssetByPersistentId(string persistentId) =>
            _index.TryGetAssetByPersistentId(persistentId, out var asset) ? asset : null;

        public int GetIndex(Object obj) => _index.GetIndex(this, obj);

        /// <summary>
        /// Probes registration without warning for missing assets. An ambiguous (type, name)
        /// match still warns once until the next refresh.
        /// </summary>
        public bool TryGetIndex(Object obj, out int id) => _index.TryGetIndex(this, obj, out id);

        public bool TryGetPersistentId(Object obj, out string persistentId) =>
            _index.TryGetPersistentId(this, obj, out persistentId);

        public bool TryGetPersistentId(int id, out string persistentId) =>
            _index.TryGetPersistentId(id, out persistentId);

        public bool TryGetAssetByPersistentId(string persistentId, out Object obj) =>
            _index.TryGetAssetByPersistentId(persistentId, out obj);

        public bool TryGetIdByPersistentId(string persistentId, out int id) =>
            _index.TryGetIdByPersistentId(persistentId, out id);

        public bool TryGetCanonical(Object maybeDuplicate, out Object canonical)
        {
            canonical = null;
            int id = GetIndex(maybeDuplicate);
            if (id < 0) return false;
            return _index.TryGetAsset(id, out canonical);
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (autoGenerate &&
                !UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode &&
                !UnityEditor.EditorApplication.isCompiling &&
                !UnityEditor.EditorApplication.isUpdating)
            {
                UnityEditor.EditorApplication.delayCall += GenerateAssets;
            }
        }
#endif

        private void OnEnable()
        {
            _index.Clear();

            if (_bakedIds.Count != _bakedAssets.Count || (_bakedAssets.Count == 0 &&
                (assets.Count > 0 || linkedNetworkAssets is { Count: > 0 })))
            {
                Refresh();
                return;
            }

            // Older bakes have integer IDs but no GUID column. Recover GUIDs by
            // object, without compacting sparse IDs or changing scene offsets.
            Dictionary<Object, string> legacyGuids = null;
            if (_bakedPersistentIds.Count < _bakedAssets.Count)
            {
                legacyGuids = new Dictionary<Object, string>();
                foreach (var entry in CollectSourceAssets())
                    legacyGuids.TryAdd(entry.asset, entry.guid);
            }

            for (int i = 0; i < _bakedAssets.Count; i++)
            {
                var obj = _bakedAssets[i];
                if (!obj) continue;
                string persistentId = i < _bakedPersistentIds.Count
                    ? _bakedPersistentIds[i]
                    : legacyGuids.GetValueOrDefault(obj);
                _index.RegisterBaked(_bakedIds[i], obj, persistentId);
            }

            if (IsBakeStale())
                Refresh();
        }

        private bool IsBakeStale()
        {
            var visited = new HashSet<NetworkAssets>();
            return Check(this);

            bool Check(NetworkAssets na)
            {
                if (!na || !visited.Add(na)) return false;

                for (int i = 0; i < na.assets.Count; i++)
                {
                    var obj = na.assets[i];
                    if (obj && !_index.Contains(obj))
                        return true;
                }

                if (na.linkedNetworkAssets == null) return false;
                for (int i = 0; i < na.linkedNetworkAssets.Count; i++)
                {
                    if (Check(na.linkedNetworkAssets[i]))
                        return true;
                }

                return false;
            }
        }

        public IReadOnlyList<Object> AllAssets => assets;
        public IReadOnlyDictionary<int, Object> IndexToAsset => _index.byId;
        public IReadOnlyDictionary<string, Object> PersistentIdToAsset => _index.byPersistentId;

        public void Refresh()
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                if (RebuildGuids())
                    UnityEditor.EditorUtility.SetDirty(this);
            }
#endif
            _index.Clear();
            _bakedIds.Clear();
            _bakedAssets.Clear();
            _bakedPersistentIds.Clear();

            var buffer = CollectSourceAssets();

            for (int i = 0; i < buffer.Count; i++)
            {
                var obj = buffer[i].asset;
                if (!_index.TryRegister(i, obj, buffer[i].guid)) continue;

                _bakedIds.Add(i);
                _bakedAssets.Add(obj);
                _bakedPersistentIds.Add(buffer[i].guid);
            }

#if UNITY_EDITOR
            if (!Application.isPlaying)
                UnityEditor.EditorUtility.SetDirty(this);
#endif
        }

        private List<(Object asset, string guid)> CollectSourceAssets()
        {
            var visited = new HashSet<NetworkAssets>();
            var seenObjectIds = new HashSet<ObjectId>();
            var buffer = new List<(Object asset, string guid)>();
            Collect(this);
            return buffer;

            void Collect(NetworkAssets na)
            {
                if (!na || !visited.Add(na)) return;

#if UNITY_EDITOR
                if (!Application.isPlaying && na.RebuildGuids())
                    UnityEditor.EditorUtility.SetDirty(na);
#endif

                for (int i = 0; i < na.assets.Count; i++)
                {
                    var obj = na.assets[i];
                    if (!obj || !seenObjectIds.Add(PurrObjectId.Of(obj))) continue;

                    string guid = (i < na._assetGuids.Count) ? na._assetGuids[i] : null;
                    buffer.Add((obj, guid));
                }

                if (na.linkedNetworkAssets == null) return;
                for (int i = 0; i < na.linkedNetworkAssets.Count; i++)
                {
                    var link = na.linkedNetworkAssets[i];
                    if (link) Collect(link);
                }
            }
        }

        public void AddAsset(Object obj, bool logIfDuplicate = true)
        {
            if (!obj) return;

            if (_index.Contains(obj))
            {
                if (logIfDuplicate)
                    Debug.LogWarning($"Asset already exists in NetworkAssets: {obj.name}");
                return;
            }

            assets.Add(obj);
            Refresh();
        }

        public void CacheAvailableTypes(IEnumerable<Type> types)
        {
            _availableTypeNames = types.Select(t => t.AssemblyQualifiedName).Distinct().ToList();
        }

        public void SetEnabledType(string typeName, bool enable)
        {
            if (enable)
            {
                if (!_enabledTypeNames.Contains(typeName))
                    _enabledTypeNames.Add(typeName);
            }
            else
            {
                _enabledTypeNames.Remove(typeName);
            }

            _enabledTypeLookup = null;
        }

#if UNITY_EDITOR
        public void GenerateAssets()
        {
            if (Application.isPlaying || UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode) return;

            // Assets of scripts that do not compile cannot be found; see scriptsAreBroken.
            if (AssetScannerUtility.scriptsAreBroken) return;

            var enabledTypes = enabledTypeNames.Select(Type.GetType).Where(t => t != null).ToArray();
            bool isSceneSource = folder is UnityEditor.SceneAsset;
            var found = isSceneSource
                ? AssetScannerUtility.ScanSceneAssets(UnityEditor.AssetDatabase.GetAssetPath(folder), enabledTypes)
                : AssetScannerUtility.ScanAssets(folder, enabledTypes, searchAllIfNoFolder);
            var linkedAssets = AssetScannerUtility.CollectLinkedNetworkAssets(this);
            if (linkedAssets.Count > 0)
                found.RemoveAll(scan => linkedAssets.Contains(scan.asset));

            if (found.Count == 0 && folder == null && !searchAllIfNoFolder)
                return;

            var existingSet = new HashSet<Object>(assets);
            bool changed = false;

            if (linkedAssets.Count > 0)
            {
                int removed = assets.RemoveAll(asset => asset && linkedAssets.Contains(asset));
                if (removed > 0)
                {
                    existingSet = new HashSet<Object>(assets);
                    changed = true;
                }
            }

            // The registry mirrors its source: anything the scan no longer finds is dropped.
            var foundSet = new HashSet<Object>(found.Select(scan => scan.asset));
            int pruned = assets.RemoveAll(asset => !asset || !foundSet.Contains(asset));
            if (pruned > 0)
            {
                existingSet = new HashSet<Object>(assets);
                changed = true;
            }

            foreach (var scan in found)
            {
                if (existingSet.Add(scan.asset))
                {
                    assets.Add(scan.asset);
                    changed = true;
                }
            }

            // Update GUIDs list to match assets list
            bool guidsChanged = RebuildGuids();

            if (changed || guidsChanged)
            {
                Refresh();
                UnityEditor.EditorUtility.SetDirty(this);
                UnityEditor.AssetDatabase.SaveAssetIfDirty(this);
            }

            CleanupNullEntries();
        }

        /// <summary>
        /// Rebuilds the _assetGuids list from the current assets list using AssetDatabase.
        /// </summary>
        private bool RebuildGuids()
        {
            var previous = _assetGuids;
            var rebuilt = new List<string>(assets.Count);

            for (int i = 0; i < assets.Count; i++)
            {
                var obj = assets[i];
                if (!obj)
                {
                    rebuilt.Add(null);
                    continue;
                }

                string path = UnityEditor.AssetDatabase.GetAssetPath(obj);
                string guid = UnityEditor.AssetDatabase.AssetPathToGUID(path);

                // For sub-assets, append local file ID to make GUID unique
                if (UnityEditor.AssetDatabase.IsSubAsset(obj))
                {
                    if (UnityEditor.AssetDatabase.TryGetGUIDAndLocalFileIdentifier(obj, out string _, out long localId))
                        guid = $"{guid}_{localId}";
                }

                rebuilt.Add(guid);
            }

            bool changed = previous.Count != rebuilt.Count;
            if (!changed)
            {
                for (int i = 0; i < rebuilt.Count; i++)
                {
                    if (previous[i] == rebuilt[i]) continue;
                    changed = true;
                    break;
                }
            }

            if (changed)
                _assetGuids = rebuilt;

            return changed;
        }

        private void CleanupNullEntries()
        {
            int count = assets.Count;
            assets.RemoveAll(a => a == null);
            if (assets.Count != count)
            {
                RebuildGuids();
                Refresh();
            }
        }
#endif

        /// <summary>
        /// Number of ids this registry hands out; the highest id is count - 1.
        /// </summary>
        public int count => _index.count;

        public bool TryGetAsset(int id, out Object obj) => _index.TryGetAsset(id, out obj);

        public bool TryGetId(Object obj, out int id)
        {
            id = GetIndex(obj);
            return id >= 0;
        }
    }
}
