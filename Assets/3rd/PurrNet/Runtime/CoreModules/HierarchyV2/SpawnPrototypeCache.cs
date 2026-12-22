using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Pooling;
using UnityEngine;

namespace PurrNet.Modules
{
    // One entry per transform until the spawn batches have released their borrowed packets.
    [DontPack]
    internal readonly struct SpawnPrototypeCache
    {
        [DontPack]
        internal struct Entry
        {
            public PlayerID observer;
            public GameObjectPrototype prototype;
            public List<NetworkIdentity> children;
            public List<NetworkIdentity> components;
        }

        private readonly Dictionary<Transform, Entry> _entries;

        private SpawnPrototypeCache(Dictionary<Transform, Entry> entries) => _entries = entries;

        public static SpawnPrototypeCache Create() => new(new Dictionary<Transform, Entry>());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetForGroup(Transform scope, out Entry cached)
        {
            if (!_entries.TryGetValue(scope, out cached) || cached.children.Count == 0)
                return false;

            var root = cached.children[0];
            return root && root.id.HasValue;
        }

        public bool TryGetOrCreate(Transform scope, PlayerID player, List<NetworkIdentity> children,
            out GameObjectPrototype prototype, out bool borrowed)
        {
            borrowed = false;
            if (!_entries.TryGetValue(scope, out var cached))
                return TryCreate(scope, player, children, out prototype);

            if (!HierarchyPool.SameObserverPattern(cached.components, cached.observer, player))
                return HierarchyPool.TryGetPrototype(scope, player, children, out prototype, null, cached.components);

            // Borrowed by this observer's spawn packet; the cache disposes it after the flush.
            children.AddRange(cached.children);
            prototype = cached.prototype;
            borrowed = true;
            return true;
        }

        private bool TryCreate(Transform scope, PlayerID player, List<NetworkIdentity> children,
            out GameObjectPrototype prototype)
        {
            var components = ListPool<NetworkIdentity>.Instantiate();
            if (!HierarchyPool.TryGetPrototype(scope, player, children, out prototype, components))
            {
                ListPool<NetworkIdentity>.Destroy(components);
                return false;
            }

            // The first packet owns its original prototype. Keep an independent clone for later packets.
            var keep = ListPool<NetworkIdentity>.Instantiate();
            keep.AddRange(children);
            _entries.Add(scope, new Entry
            {
                observer = player,
                prototype = prototype.Clone(),
                children = keep,
                components = components
            });
            return true;
        }

        public void Clear()
        {
            if (_entries.Count == 0)
                return;

            foreach (var entry in _entries.Values)
            {
                var prototype = entry.prototype;
                prototype.Dispose();
                ListPool<NetworkIdentity>.Destroy(entry.children);
                ListPool<NetworkIdentity>.Destroy(entry.components);
            }

            _entries.Clear();
        }
    }
}
