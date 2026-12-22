using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace PurrNet.Modules
{
    // Slots address the rows of one fanout's visibility masks. The pass stamp
    // avoids clearing the direct lookup table when only a few peers are active.
    internal sealed class NTPeerSlotIndex
    {
        private const int TABLE_SIZE = 4096;
        private readonly Dictionary<PlayerID, int> _slots = new();
        private readonly int[] _slotById = new int[TABLE_SIZE];
        private readonly int[] _slotStamp = new int[TABLE_SIZE];
        private readonly PlayerID[] _slotPlayer = new PlayerID[TABLE_SIZE];
        private int _pass;

        public int Count => _slots.Count;
        public int this[PlayerID player] => _slots[player];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void BeginPass()
        {
            _slots.Clear();
            _pass++;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(PlayerID player)
        {
            int slot = _slots.Count;
            _slots[player] = slot;
            ulong id = player.id.value;
            if (id < TABLE_SIZE)
            {
                _slotById[id] = slot;
                _slotPlayer[id] = player;
                _slotStamp[id] = _pass;
            }
        }

        public bool TryGetSlot(PlayerID player, out int slot)
        {
            ulong id = player.id.value;
            if (id < TABLE_SIZE)
            {
                slot = _slotById[id];
                return _slotStamp[id] == _pass && _slotPlayer[id] == player;
            }

            return _slots.TryGetValue(player, out slot);
        }
    }
}
