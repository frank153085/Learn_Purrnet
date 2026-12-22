using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Pooling;
using UnityEngine;

namespace PurrNet.Modules
{
    // Local and remote asynchronous spawns must agree on component order and
    // transform paths. Cache the first observed prefab layout across scenes.
    [DontPack]
    internal sealed class AsyncNetworkShapeValidator
    {
        public static readonly AsyncNetworkShapeValidator shared = new();

        private readonly struct Entry
        {
            public readonly Type type;
            public readonly int componentIndex;
            public readonly int[] transformPath;
            public readonly string[] namePath;

            public Entry(Type type, int componentIndex, int[] transformPath, string[] namePath)
            {
                this.type = type;
                this.componentIndex = componentIndex;
                this.transformPath = transformPath;
                this.namePath = namePath;
            }
        }

        private readonly HashSet<int> _reportedMismatches = new();
        private readonly Dictionary<GameObject, List<Entry>> _prefabShapes = new();

        private readonly List<Entry> _emptyShape = new();

        // Disabling a hierarchy invalidates the layout cache. A prefab that
        // already reported a mismatch still suppresses repeated diagnostics.
        public void ClearPrefabCache() => _prefabShapes.Clear();

        private List<Entry> GetPrefabShape(GameObject prefab)
        {
            if (!prefab)
                return _emptyShape;

            if (_prefabShapes.TryGetValue(prefab, out var shape))
                return shape;

            shape = new List<Entry>();
            Capture(prefab, shape);
            _prefabShapes[prefab] = shape;
            return shape;
        }

        public bool Validate(GameObject prefab, GameObject instance, List<NetworkIdentity> identities)
        {
            if (Matches(prefab, instance, identities, out var mismatch))
                return true;

            ReportMismatch(prefab, instance, mismatch);
            return false;
        }

        private bool Matches(GameObject prefab, GameObject instance,
            List<NetworkIdentity> instanceIdentities, out string mismatch)
        {
            var expected = GetPrefabShape(prefab);
            int actualCount = 0;
            if (instance)
            {
                for (var i = 0; i < instanceIdentities.Count; i++)
                {
                    if (instanceIdentities[i])
                        ++actualCount;
                }
            }

            if (expected.Count != actualCount)
            {
                mismatch = $"expected {expected.Count} NetworkIdentity components, but the result has {actualCount}";
                return false;
            }

            if (actualCount == 0)
            {
                mismatch = null;
                return true;
            }

            var root = instance.transform;
            Transform runTransform = null;
            int runStart = 0;
            int shapeIndex = 0;

            for (var i = 0; i < instanceIdentities.Count; i++)
            {
                var identity = instanceIdentities[i];
                if (!identity)
                    continue;

                var trs = identity.transform;
                bool startsRun = !ReferenceEquals(trs, runTransform);
                if (startsRun)
                {
                    runTransform = trs;
                    runStart = i;
                }

                var entry = expected[shapeIndex];
                if (entry.type != identity.GetType() || entry.componentIndex != i - runStart ||
                    (startsRun && !HasMatchingPath(root, trs, entry)))
                {
                    mismatch = $"NetworkIdentity component {shapeIndex} changed type, component order, transform path, or name";
                    return false;
                }

                ++shapeIndex;
            }

            mismatch = null;
            return true;
        }

        private static bool HasMatchingPath(Transform root, Transform current,
            Entry expected)
        {
            for (var i = expected.transformPath.Length - 1; i >= 0; i--)
            {
                if (!current || current == root ||
                    current.GetSiblingIndex() != expected.transformPath[i] ||
                    !string.Equals(current.name, expected.namePath[i], StringComparison.Ordinal))
                    return false;

                current = current.parent;
            }

            return current == root;
        }

        private static void Capture(GameObject root, List<Entry> result)
        {
            if (!root)
                return;

            var identities = ListPool<NetworkIdentity>.Instantiate();
            root.GetComponentsInChildren(true, identities);
            Capture(root, identities, result);
            ListPool<NetworkIdentity>.Destroy(identities);
        }

        private static void Capture(GameObject root, List<NetworkIdentity> identities,
            List<Entry> result)
        {
            if (!root)
                return;

            Transform runTransform = null;
            int runStart = 0;

            for (var i = 0; i < identities.Count; i++)
            {
                var identity = identities[i];
                if (!identity)
                    continue;

                var trs = identity.transform;
                if (!ReferenceEquals(trs, runTransform))
                {
                    runTransform = trs;
                    runStart = i;
                }

                int componentIndex = i - runStart;

                var inversePath = ListPool<int>.Instantiate();
                var inverseNames = ListPool<string>.Instantiate();
                var current = trs;
                while (current && current != root.transform)
                {
                    inversePath.Add(current.GetSiblingIndex());
                    inverseNames.Add(current.name);
                    current = current.parent;
                }

                var path = new int[inversePath.Count];
                var names = new string[inversePath.Count];
                for (var pathIndex = 0; pathIndex < inversePath.Count; pathIndex++)
                {
                    path[pathIndex] = inversePath[inversePath.Count - pathIndex - 1];
                    names[pathIndex] = inverseNames[inversePath.Count - pathIndex - 1];
                }
                ListPool<int>.Destroy(inversePath);
                ListPool<string>.Destroy(inverseNames);

                result.Add(new Entry(identity.GetType(), componentIndex, path, names));
            }
        }

        public void ReportMismatch(GameObject prefab, GameObject instance, string mismatch)
        {
            if (!prefab || !_reportedMismatches.Add(prefab.GetHashCode()))
                return;

            PurrLogger.LogError(
                $"`InstantiateAsync` could not network-spawn prefab `{prefab.name}` because its NetworkIdentity hierarchy changed during asynchronous instantiation ({mismatch}). " +
                "Do not add, remove, destroy, reparent, reorder, or rename NetworkIdentity objects in Awake. Perform network hierarchy changes after spawning, or use regular Instantiate.",
                instance, filePath: nameof(HierarchyV2) + ".cs");
        }
    }
}
