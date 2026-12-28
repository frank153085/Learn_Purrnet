using System.Collections.Generic;
using UnityEngine;
#if UNITY_6000_3_OR_NEWER
using SceneHandle = UnityEngine.SceneManagement.SceneHandle;
#else
using SceneHandle = System.Int32;
#endif

namespace PurrNet
{
    public abstract class SceneRegistry<T> : MonoBehaviour
    {
        private sealed class SceneEntries
        {
            public readonly List<T> values = new();
            public readonly List<SceneRegistry<T>> owners = new();
        }

        private static readonly Dictionary<SceneHandle, SceneEntries> _entries = new();

        public abstract T Me();

        /// <summary>Returns the live registration order. Callers must not modify the list.</summary>
        public static bool TryGetEntries(SceneHandle sceneHandle, out List<T> entries)
        {
            bool found = _entries.TryGetValue(sceneHandle, out var scene);
            entries = scene?.values;
            return found;
        }

        private SceneHandle _registeredScene;

        private void OnEnable()
        {
            var value = Me();
            if (value == null)
                return;

            _registeredScene = gameObject.scene.handle;
            if (!_entries.TryGetValue(_registeredScene, out var entries))
                _entries.Add(_registeredScene, entries = new SceneEntries());
            entries.owners.Add(this);
            entries.values.Add(value);
        }

        private void OnDisable()
        {
            // Moving an enabled root to another scene need not disable it first.
            if (!_entries.TryGetValue(_registeredScene, out var entries))
                return;

            // Several components can reference the same value. Removing the first
            // equal value would change the scene IDs of unrelated registrations.
            int index = entries.owners.IndexOf(this);
            if (index < 0)
                return;

            entries.owners.RemoveAt(index);
            entries.values.RemoveAt(index);
            if (entries.values.Count == 0)
                _entries.Remove(_registeredScene);
        }
    }
}
