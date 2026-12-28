using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Utils;

namespace PurrNet.Modules
{
    public partial class DeltaModule
    {
        [DontPack]
        private struct PlayerSlots
        {
            private Dictionary<PlayerID, int> _byPlayer;
            private Stack<int> _free;
            private PlayerID _cachedPlayer;
            private int _cachedSlot;

            public static PlayerSlots Create() => new PlayerSlots
            {
                _byPlayer = new(),
                _free = new(),
                _cachedSlot = -1
            };

            public readonly bool TryGet(PlayerID player, out int slot) => _byPlayer.TryGetValue(player, out slot);

            public int GetOrAdd(PlayerID player)
            {
                if (_cachedSlot >= 0 && _cachedPlayer == player)
                    return _cachedSlot;

                if (!_byPlayer.TryGetValue(player, out var slot))
                {
                    // With no free slots, the live slots are exactly [0, Count).
                    slot = _free.Count > 0 ? _free.Pop() : _byPlayer.Count;
                    _byPlayer[player] = slot;
                }

                _cachedPlayer = player;
                _cachedSlot = slot;
                return slot;
            }

            public void Release(PlayerID player, in SenderKeyIndex keys)
            {
                if (!_byPlayer.Remove(player, out var slot))
                    return;

                // Every key must forget its acknowledgement and floor before the slot is reusable.
                keys.RemovePlayer(slot);
                _free.Push(slot);
                _cachedSlot = -1;
            }

            public void Clear()
            {
                _byPlayer.Clear();
                _free.Clear();
                _cachedSlot = -1;
            }
        }

        [DontPack]
        private struct SenderKeyIndex
        {
            private Dictionary<KeyHash, SenderKeyState> _byKey;
            private Dictionary<ulong, SenderKeyState> _byWireHash;
            private KeyHash _cachedKey;
            private SenderKeyState _cachedState;

            public static SenderKeyIndex Create() => new SenderKeyIndex
            {
                _byKey = new(),
                _byWireHash = new()
            };

            private static ulong WireKey(uint typeHash, uint keyHash) => ((ulong)typeHash << 32) | keyHash;

            public SenderKeyState<T> GetOrCreate<T>(uint keyHash)
            {
                var key = new KeyHash(typeof(T), keyHash);
                if (_cachedState != null && _cachedKey.Equals(key))
                    return (SenderKeyState<T>)_cachedState;

                if (!_byKey.TryGetValue(key, out var state))
                {
                    state = new SenderKeyState<T>();
                    _byKey[key] = state;
                    _byWireHash[WireKey(Hasher.GetStableHashU32<T>(), keyHash)] = state;
                }

                _cachedKey = key;
                _cachedState = state;
                return (SenderKeyState<T>)state;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly bool TryGetByWireHash(uint typeHash, uint keyHash, out SenderKeyState state) =>
                _byWireHash.TryGetValue(WireKey(typeHash, keyHash), out state);

#if UNITY_INCLUDE_TESTS
            public readonly bool TryGet<T>(uint keyHash, out SenderKeyState state) =>
                _byKey.TryGetValue(new KeyHash(typeof(T), keyHash), out state);
#endif

            public readonly void RemovePlayer(int slot)
            {
                foreach (var state in _byKey.Values)
                    state.RemovePlayer(slot);
            }

            public void Clear()
            {
                // Both indexes reference the same states and each state owns its pooled buffers.
                foreach (var state in _byKey.Values)
                    state.Dispose();
                _byKey.Clear();
                _byWireHash.Clear();
                _cachedKey = default;
                _cachedState = null;
            }
        }
    }
}
