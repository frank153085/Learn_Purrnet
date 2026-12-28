using System.Collections.Generic;
using PurrNet.Collections;
using PurrNet.Pooling;

namespace PurrNet
{
    [DontPack]
    internal struct IdentityObservers
    {
        // Membership checks are hot, but the wire order is insertion order.
        // Only changes to this active view invalidate cached recipient lists.
        private readonly List<PlayerID> _active;
        private readonly HashSet<PlayerID> _members;
        private List<PlayerID> _pending;
        private List<PlayerID> _muted;

        public readonly PurrHashSet<PlayerID> whitelist;
        public readonly PurrHashSet<PlayerID> blacklist;

        public IdentityObservers(int capacity)
        {
            _active = new List<PlayerID>(capacity);
            _members = new HashSet<PlayerID>();
            version = 0;
            _pending = null;
            _muted = null;
            whitelist = new PurrHashSet<PlayerID>();
            blacklist = new PurrHashSet<PlayerID>();
        }

        public int version { get; private set; }
        public IReadOnlyList<PlayerID> active => _active;
        public IReadOnlyList<PlayerID> pending => _pending;
        public bool Contains(PlayerID player) => _members.Contains(player);
        public bool ContainsOrPending(PlayerID player) => Contains(player) || _pending?.Contains(player) == true;

        public bool TryActivate(PlayerID player, bool fromPending, int reserve)
        {
            if (fromPending ? !TryRemovePending(player) : _pending?.Contains(player) == true)
                return false;
            if (!_members.Add(player))
                return false;

            if (_active.Capacity < reserve)
                _active.Capacity = reserve;
            _active.Add(player);
            version++;
            return true;
        }

        public bool TryDeactivate(PlayerID player, bool moveToPending)
        {
            if (!_members.Remove(player))
                return false;

            _active.Remove(player);
            if (moveToPending)
            {
                _pending ??= ListPool<PlayerID>.Instantiate();
                _pending.Add(player);
            }
            version++;
            return true;
        }

        public bool TryRemovePending(PlayerID player)
        {
            if (_pending == null || !_pending.Remove(player))
                return false;

            if (_pending is { Count: 0 })
                ReleasePending();
            return true;
        }

        public void ReleasePending()
        {
            if (_pending == null)
                return;

            var cached = _pending;
            _pending = null;
            ListPool<PlayerID>.Destroy(cached);
        }

        public void Clear()
        {
            _active.Clear();
            _members.Clear();
            version++;
            ReleasePending();
        }

        /// <summary>
        /// Marks a player that still has this GameObject through a sibling identity after this one
        /// stopped observing them, so the removal isn't reported a second time when the object goes.
        /// </summary>
        public void SetMuted(PlayerID player, bool muted)
        {
            if (!muted)
            {
                _muted?.Remove(player);
                return;
            }

            _muted ??= new List<PlayerID>();
            if (!_muted.Contains(player))
                _muted.Add(player);
        }

        public bool TryRemoveMuted(PlayerID player)
        {
            return _muted != null && _muted.Remove(player);
        }

        public void ResetOverrides()
        {
            // Observer membership is cleared separately by the hierarchy.
            whitelist.Clear();
            blacklist.Clear();
            _muted?.Clear();
        }
    }
}
