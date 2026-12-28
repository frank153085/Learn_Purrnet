using System.Collections.Generic;

namespace PurrNet.Modules
{
    // One scene's spawn order and lookup tables. Only the registry mutates the list.
    // Readers may encounter holes or Unity objects whose native instance has been destroyed.
    internal sealed class SpawnedIdentityRegistry
    {
        private const int MIN_HOLES_TO_COMPACT = 32;
        public readonly List<NetworkIdentity> ordered = new();

        private readonly Dictionary<NetworkIdentity, int> _indices = new(ReferenceIdentityComparer.instance);
        private readonly Dictionary<NetworkID, NetworkIdentity> _byId = new();
        private NetworkIdentity _destroying;
        private HashSet<NetworkIdentity> _nestedDestructions;
        private int _holes;
        private ulong _nextId;

        public void ResetAllocation() => _nextId = 0;

        public void Observe(NetworkID id)
        {
            if (id.id.value >= _nextId)
                _nextId = id.id.value + 1;
        }

        public NetworkID Reserve(PlayerID scope, int count = 1)
        {
            if (count < 1)
                throw new System.ArgumentOutOfRangeException(nameof(count));

            var start = new NetworkID(_nextId, scope);
            _nextId += (ulong)count;
            return start;
        }

        // Local prefab traversal reserves the root first, then steps past each sibling
        // group. The next group starts at the resulting cursor, even after reentry.
        public NetworkID AdvanceGroup(PlayerID scope, int siblings)
        {
            _nextId += (uint)siblings;
            return new NetworkID(_nextId, scope);
        }

        private sealed class ReferenceIdentityComparer : IEqualityComparer<NetworkIdentity>
        {
            public static readonly ReferenceIdentityComparer instance = new();
            public bool Equals(NetworkIdentity x, NetworkIdentity y) => ReferenceEquals(x, y);
            public int GetHashCode(NetworkIdentity obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }

        public bool Contains(NetworkID id) => _byId.ContainsKey(id);

        public bool TryGet(NetworkID id, out NetworkIdentity identity) => _byId.TryGetValue(id, out identity);

        public bool IsRegistered(NetworkID id, NetworkIdentity identity)
        {
            return _byId.TryGetValue(id, out var registered) && ReferenceEquals(registered, identity);
        }

        // A callback can reuse an ID before the old instance finishes notifying observers.
        // Guard the actual instance, including Unity objects whose native instance is gone.
        public bool TryBeginDestroy(NetworkID id, NetworkIdentity identity)
        {
            if (ReferenceEquals(_destroying, identity) || !IsRegistered(id, identity))
                return false;

            // Only nested removals need a set. Keep accepting out-of-order exits
            // when a callback removes an old instance and registers a replacement.
            if (_destroying is null && _nestedDestructions is not { Count: > 0 })
            {
                _destroying = identity;
                return true;
            }
            _nestedDestructions ??= new HashSet<NetworkIdentity>(ReferenceIdentityComparer.instance);
            return _nestedDestructions.Add(identity);
        }

        public void EndDestroy(NetworkIdentity identity)
        {
            if (ReferenceEquals(_destroying, identity))
                _destroying = null;
            else
                _nestedDestructions.Remove(identity);
        }

        public void Add(NetworkID id, NetworkIdentity identity)
        {
            if (_indices.TryAdd(identity, ordered.Count))
                ordered.Add(identity);

            _byId.Add(id, identity);
        }

        public void Remove(NetworkID id, NetworkIdentity identity)
        {
            RemoveFromOrder(identity);
            _byId.Remove(id);
        }

        // Add can fail after appending to the list. Roll back that entry without
        // removing an existing object's ID or raising a removal event for it.
        public bool Rollback(NetworkIdentity identity)
        {
            RemoveFromOrder(identity);
            var id = identity.id;
            if (!id.HasValue || !IsRegistered(id.Value, identity))
                return false;

            return _byId.Remove(id.Value);
        }

        private void RemoveFromOrder(NetworkIdentity identity)
        {
            if (!_indices.Remove(identity, out var index))
                return;

            ordered[index] = null;

            if (++_holes >= MIN_HOLES_TO_COMPACT && _holes * 2 > ordered.Count)
                Compact();
        }

        private void Compact()
        {
            int count = ordered.Count;
            int write = 0;

            for (var read = 0; read < count; read++)
            {
                var identity = ordered[read];
                if (identity is null)
                    continue;

                ordered[write] = identity;
                _indices[identity] = write++;
            }

            ordered.RemoveRange(write, count - write);
            _holes = 0;
        }
    }
}
