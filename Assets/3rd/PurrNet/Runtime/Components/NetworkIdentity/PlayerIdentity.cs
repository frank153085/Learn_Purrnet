using System.Collections.Generic;

namespace PurrNet
{
    public abstract class PlayerIdentity<T> : NetworkIdentity where T : NetworkIdentity
    {
        private static FirstElementMap<PlayerID, T> _allPlayers = new();
        public static IReadOnlyDictionary<PlayerID, T> allPlayers => _allPlayers.first;

        private PlayerID? _registeredOwner;

        private static void Init() => _allPlayers = new FirstElementMap<PlayerID, T>();

        protected override void OnSpawned()
        {
            if (owner != _registeredOwner)
                OnOwnerChanged(_registeredOwner, owner, isServer);
        }

        protected override void OnOwnerChanged(PlayerID? oldOwner, PlayerID? newOwner, bool asServer)
            => SetRegisteredOwner(newOwner);

        private void SetRegisteredOwner(PlayerID? newOwner)
        {
            if (_registeredOwner == newOwner)
                return;

            if (_registeredOwner.HasValue)
                _allPlayers.Remove(_registeredOwner.Value, this as T);

            if (newOwner.HasValue)
                _allPlayers.AddItem(newOwner.Value, this as T);

            _registeredOwner = newOwner;
        }

        protected override void OnDespawned(bool asServer)
        {
            base.OnDespawned(asServer);

            // Each role still reports spawned during its own callback. Manual despawns
            // can reuse this instance with the same owner without a pool reset.
            if (!IsSpawned(!asServer))
                SetRegisteredOwner(null);
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();

            SetRegisteredOwner(null);
        }

        protected override void OnPoolReset()
        {
            base.OnPoolReset();

            SetRegisteredOwner(null);
        }

        public static bool TryGetLocal(out T player)
        {
            if (!NetworkManager.main)
            {
                player = null;
                return false;
            }

            return _allPlayers.TryGetFirst(NetworkManager.main.localPlayer, out player);
        }

        public static bool TryGetPlayer(PlayerID playerId, out T player)
        {
            return _allPlayers.TryGetFirst(playerId, out player);
        }

        private sealed class FirstElementMap<TKey, P>
        {
            readonly Dictionary<TKey, List<P>> _lists = new();
            readonly Dictionary<TKey, P> _first = new();
            public IReadOnlyDictionary<TKey, P> first => _first;
            public List<P> this[TKey key]
            {
                get => _lists[key];
                set
                {
                    _lists[key] = value;
                    _first[key] = value != null && value.Count > 0 ? value[0] : default;
                }
            }
            public void AddItem(TKey key, P item)
            {
                if (!_lists.TryGetValue(key, out var list))
                {
                    list = new List<P>();
                    _lists[key] = list;
                }
                if (list.Count == 0) _first[key] = item;
                list.Add(item);
            }
            public bool RemoveAt(TKey key, int index)
            {
                if (!_lists.TryGetValue(key, out var list)) return false;
                if ((uint)index >= (uint)list.Count) return false;
                bool wasFirst = index == 0;
                list.RemoveAt(index);
                if (list.Count == 0) { _lists.Remove(key); _first.Remove(key); }
                else if (wasFirst) _first[key] = list[0];
                return true;
            }

            public bool Remove(TKey key, P item)
            {
                return _lists.TryGetValue(key, out var list) && RemoveAt(key, list.IndexOf(item));
            }

            public bool RemoveKey(TKey key)
            {
                _first.Remove(key);
                return _lists.Remove(key);
            }
            public bool TryGetFirst(TKey key, out P value) => _first.TryGetValue(key, out value);
        }
    }
}
