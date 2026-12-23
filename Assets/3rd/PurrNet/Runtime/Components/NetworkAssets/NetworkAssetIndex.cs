using System;
using System.Collections.Generic;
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
    // Stored inline by NetworkAssets. Refresh clears these dictionaries in place so
    // previously returned read-only views still refer to the current registry.
    [DontPack]
    internal struct NetworkAssetIndex
    {
        private const int AmbiguousMarker = -2;

        private Dictionary<int, Object> _idToAsset;
        private Dictionary<ObjectId, int> _objectIdToId;
        private Dictionary<string, Object> _persistentIdToAsset;
        private Dictionary<string, int> _persistentIdToId;
        private Dictionary<int, string> _idToPersistentId;
        private Dictionary<ObjectId, string> _objectIdToPersistentId;
        private Dictionary<(Type, string), int> _typeNameToId;
        private HashSet<(Type, string)> _warnedAmbiguous;
        private HashSet<ObjectId> _warnedUnresolved;

        public static NetworkAssetIndex Create() => new NetworkAssetIndex
        {
            _idToAsset = new(),
            _objectIdToId = new(),
            _persistentIdToAsset = new(),
            _persistentIdToId = new(),
            _idToPersistentId = new(),
            _objectIdToPersistentId = new(),
            _typeNameToId = new()
        };

        public int count { get; private set; }
        public IReadOnlyDictionary<int, Object> byId => _idToAsset;
        public IReadOnlyDictionary<string, Object> byPersistentId => _persistentIdToAsset;

        public void Clear()
        {
            count = 0;
            _idToAsset.Clear();
            _objectIdToId.Clear();
            _persistentIdToAsset.Clear();
            _persistentIdToId.Clear();
            _idToPersistentId.Clear();
            _objectIdToPersistentId.Clear();
            _typeNameToId.Clear();
            _warnedAmbiguous?.Clear();
            _warnedUnresolved?.Clear();
        }

        // A bake may contain sparse or repeated IDs. Preserve its numbering even
        // when a Unity object fails to resolve after reserving the ID.
        public void RegisterBaked(int id, Object obj, string persistentId)
        {
            try
            {
                RegisterId(id, obj);
                RegisterLookups(id, obj, PurrObjectId.Of(obj), persistentId);
            }
            catch
            {
                _idToAsset.Remove(id);
            }
        }

        public bool TryRegister(int id, Object obj, string persistentId)
        {
            var objectId = PurrObjectId.Of(obj);
            if (_objectIdToId.ContainsKey(objectId)) return false;

            RegisterId(id, obj);
            RegisterLookups(id, obj, objectId, persistentId);
            return true;
        }

        private void RegisterId(int id, Object obj)
        {
            _idToAsset[id] = obj;
            count = Math.Max(count, id + 1);
        }

        private void RegisterLookups(int id, Object obj, ObjectId objectId, string persistentId)
        {
            _objectIdToId[objectId] = id;
            RegisterTypeNameFallback(obj, id);

            if (!obj || string.IsNullOrEmpty(persistentId))
                return;

            // The first asset owns the forward mapping. All owners keep the reverse ID.
            if (!_persistentIdToAsset.ContainsKey(persistentId))
            {
                _persistentIdToAsset.Add(persistentId, obj);
                _persistentIdToId.Add(persistentId, id);
            }

            _idToPersistentId[id] = persistentId;
            _objectIdToPersistentId[PurrObjectId.Of(obj)] = persistentId;
        }

        private void RegisterTypeNameFallback(Object obj, int id)
        {
            var key = (obj.GetType(), obj.name);
            if (_typeNameToId.TryGetValue(key, out int existing))
            {
                if (existing != id)
                    _typeNameToId[key] = AmbiguousMarker;
            }
            else
            {
                _typeNameToId[key] = id;
            }
        }

        public bool Contains(Object obj) => _objectIdToId.ContainsKey(PurrObjectId.Of(obj));

        public bool TryGetAsset(int id, out Object obj) => _idToAsset.TryGetValue(id, out obj);

        public int GetIndex(NetworkAssets context, Object obj)
        {
            if (!obj) return -1;

            if (TryGetIndex(context, obj, out int id))
                return id;

            WarnUnresolvedOnce(context, obj, PurrObjectId.Of(obj));
            return -1;
        }

        public bool TryGetIndex(NetworkAssets context, Object obj, out int id)
        {
            id = -1;
            if (!obj) return false;

            ObjectId objectId = PurrObjectId.Of(obj);
            if (_objectIdToId.TryGetValue(objectId, out id))
                return true;

            if (TryResolveDuplicate(context, obj, out id))
            {
                _objectIdToId[objectId] = id;
                return true;
            }

            id = -1;
            return false;
        }

        public bool TryGetPersistentId(NetworkAssets context, Object obj, out string persistentId)
        {
            persistentId = null;
            if (!obj) return false;

            ObjectId objectId = PurrObjectId.Of(obj);
            if (_objectIdToPersistentId.TryGetValue(objectId, out persistentId))
                return true;

            if (!TryResolveDuplicate(context, obj, out int id))
                return false;

            return TryGetPersistentId(id, out persistentId);
        }

        public bool TryGetPersistentId(int id, out string persistentId) =>
            _idToPersistentId.TryGetValue(id, out persistentId);

        public bool TryGetAssetByPersistentId(string persistentId, out Object obj)
        {
            if (!string.IsNullOrEmpty(persistentId) &&
                _persistentIdToAsset.TryGetValue(persistentId, out obj))
                return true;

            obj = null;
            return false;
        }

        public bool TryGetIdByPersistentId(string persistentId, out int id)
        {
            if (!string.IsNullOrEmpty(persistentId) &&
                _persistentIdToId.TryGetValue(persistentId, out id))
                return true;

            id = -1;
            return false;
        }

        private bool TryResolveDuplicate(NetworkAssets context, Object obj, out int id)
        {
            if (_typeNameToId.TryGetValue((obj.GetType(), obj.name), out id))
            {
                if (id == AmbiguousMarker)
                {
                    WarnAmbiguousOnce(context, obj);
                    id = -1;
                    return false;
                }
                return true;
            }
            id = -1;
            return false;
        }

        private void WarnAmbiguousOnce(NetworkAssets context, Object obj)
        {
            _warnedAmbiguous ??= new HashSet<(Type, string)>();
            var key = (obj.GetType(), obj.name);
            if (_warnedAmbiguous.Add(key))
            {
                Debug.LogWarning(
                    $"NetworkAssets: cannot resolve duplicate managed instance of '{obj.name}' " +
                    $"({obj.GetType().Name}) — multiple registered assets share the same (Type, name). " +
                    $"Returning -1.", context);
            }
        }

        private void WarnUnresolvedOnce(NetworkAssets context, Object obj, ObjectId objectId)
        {
            _warnedUnresolved ??= new HashSet<ObjectId>();
            if (_warnedUnresolved.Add(objectId))
            {
                Debug.LogWarning(
                    $"NetworkAssets: could not resolve '{obj.name}' ({obj.GetType().Name}, " +
                    $"id={objectId}) - not registered and no (Type, name) fallback matched.",
                    context);
            }
        }
    }
}
