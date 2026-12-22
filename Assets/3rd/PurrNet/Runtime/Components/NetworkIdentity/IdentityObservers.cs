using System.Collections.Generic;
using PurrNet.Collections;
using PurrNet.Pooling;

namespace PurrNet
{
    [DontPack]
    internal struct IdentityObservers
    {
        // NetworkIdentity updates these two collections together with its observer version.
        // Spawns check membership on the hot path but send in insertion order.
        public readonly List<PlayerID> active;
        public readonly HashSet<PlayerID> members;
        private List<PlayerID> _pending;
        private List<PlayerID> _muted;

        public readonly PurrHashSet<PlayerID> whitelist;
        public readonly PurrHashSet<PlayerID> blacklist;

        public IdentityObservers(int capacity)
        {
            active = new List<PlayerID>(capacity);
            members = new HashSet<PlayerID>();
            _pending = null;
            _muted = null;
            whitelist = new PurrHashSet<PlayerID>();
            blacklist = new PurrHashSet<PlayerID>();
        }

        public List<PlayerID> pending => _pending;

        public void AddPending(PlayerID player)
        {
            _pending ??= ListPool<PlayerID>.Instantiate();
            _pending.Add(player);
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

        public void Clear(ref int version)
        {
            active.Clear();
            members.Clear();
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
