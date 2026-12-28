using System;
using System.Collections.Generic;

namespace PurrNet.Modules
{
    internal class SceneOwnership
    {
        static readonly List<OwnershipInfo> _cache = new List<OwnershipInfo>();

        readonly Dictionary<NetworkID, PlayerID> _owners = new Dictionary<NetworkID, PlayerID>();

        readonly Dictionary<PlayerID, HashSet<NetworkID>> _playerOwnedIds =
            new Dictionary<PlayerID, HashSet<NetworkID>>();

        private bool _asServer;

        public SceneOwnership(bool asServer)
        {
            _asServer = asServer;
        }

        public void PromoteToServerModule(HierarchyV2 hierarchy)
        {
            _asServer = true;

            foreach (var (owner, ids) in _playerOwnedIds)
            {
                foreach (var id in ids)
                {
                    if (hierarchy.TryGetIdentity(id, out var identity))
                    {
                        identity.SetOwnerForRole(true, owner);
                        identity.SetOwnerForRole(false, null);
                        identity.RecacheHasConnectedOwner();
                    }
                }
            }
        }

        public List<OwnershipInfo> GetState()
        {
            _cache.Clear();

            foreach (var (id, player) in _owners)
                _cache.Add(new OwnershipInfo { identity = id, player = player });

            return _cache;
        }

        public ICollection<NetworkID> TryGetOwnedObjects(PlayerID player)
        {
            if (_playerOwnedIds.TryGetValue(player, out var players))
                return players;
            return Array.Empty<NetworkID>();
        }

        public bool TryGetOwner(NetworkIdentity id, out PlayerID player)
        {
            if (!id.id.HasValue)
            {
                player = default;
                return false;
            }

            return _owners.TryGetValue(id.id.Value, out player);
        }

        // Received changes notify immediately after both ownership indices and the role agree.
        // Local batch assignments intentionally defer notifications until the batch is complete.
        public void ApplyReceivedChange(NetworkIdentity identity, OwnershipChange change)
        {
            var previous = identity.GetOwner(_asServer);
            if (change.isAdding)
            {
                if (GiveOwnership(identity, change.player) && previous != change.player)
                    identity.TriggerOnOwnerChanged(previous, change.player, _asServer, change.isSpawner);
            }
            else if (RemoveOwnership(identity))
                identity.TriggerOnOwnerChanged(previous, null, _asServer, false);
        }

        public bool GiveOwnership(NetworkIdentity identity, PlayerID player)
        {
            if (identity.id == null)
                return false;

            var id = identity.id.Value;
            // An identity can have been rebound before the scene index is updated.
            if (_owners.TryGetValue(id, out var previous) && previous != player)
                RemoveFromPlayer(previous, id);
            _owners[id] = player;

            // Add to new owner's owned list
            if (!_playerOwnedIds.TryGetValue(player, out var ownedIds))
            {
                ownedIds = new HashSet<NetworkID> { identity.id.Value };
                _playerOwnedIds[player] = ownedIds;
            }
            else ownedIds.Add(identity.id.Value);

            identity.SetOwnerForRole(_asServer, player);

            return true;
        }

        internal void ExcludeReassigned(List<NetworkID> removed)
        {
            var retained = 0;
            for (int i = 0; i < removed.Count; i++)
            {
                var id = removed[i];
                if (!_owners.ContainsKey(id))
                    removed[retained++] = id;
            }
            removed.RemoveRange(retained, removed.Count - retained);
        }

        public bool RemoveOwnership(NetworkIdentity identity)
        {
            if (identity.id.HasValue && _owners.Remove(identity.id.Value, out var oldOwner))
            {
                RemoveFromPlayer(oldOwner, identity.id.Value);
                identity.SetOwnerForRole(_asServer, null);
                return true;
            }

            return false;
        }

        private void RemoveFromPlayer(PlayerID player, NetworkID id)
        {
            if (_playerOwnedIds.TryGetValue(player, out var ids) && ids.Remove(id) && ids.Count == 0)
                _playerOwnedIds.Remove(player);
        }
    }
}
