using PurrNet.Packing;

namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
        // A peer may observe entries across several shared packets in the same tick.
        private ref struct ObservedPacketWriter
        {
            private readonly NetworkTransformModule _module;
            private readonly PlayerID _player;
            private readonly NTUnreliableSendStream _peer;

            private NTPacketWriter _writer;

            public ObservedPacketWriter(NetworkTransformModule module, PlayerID player, NTUnreliableSendStream peer)
            {
                this = default;
                _module = module;
                _player = player;
                _peer = peer;
            }

            // Copy the visible entries without re-encoding their transform states.
            // The shared stream retains the baselines until a peer needs a repair.
            public void CopyVisible(NTSharePacket record, int slot)
            {
                var peer = _peer;
                var refs = record.refs;
                var source = record.packet;
                int count = record.entries.Count;
                int words = record.words;
                int row = slot * words;
                bool anyOverride = peer.slots.overrideCount > 0;
                long budgetBits = peer.budgetBits;

                for (int w = 0; w < words; w++)
                {
                    ulong bits = record.rows[row + w] | record.all[w];
                    while (bits != 0)
                    {
                        int e = (w << 6) + LowestBit(bits);
                        bits &= bits - 1;
                        if (e >= count)
                            break;

                        ref var entryRef = ref refs[e];
                        if (anyOverride && peer.slots.IsOverridden(entryRef.index))
                            continue;

                        if (_writer.WouldOverflow(budgetBits, entryRef.dist, entryRef.bodyBits))
                            Flush();

                        _writer.Copy(source, in entryRef, _module._currentTick);
                        entriesWrittenCount++;
                    }
                }
            }

            private static int LowestBit(ulong bits)
            {
                int index = 0;
                if ((bits & 0xFFFFFFFFUL) == 0) { bits >>= 32; index += 32; }
                if ((bits & 0xFFFFUL) == 0) { bits >>= 16; index += 16; }
                if ((bits & 0xFFUL) == 0) { bits >>= 8; index += 8; }
                if ((bits & 0xFUL) == 0) { bits >>= 4; index += 4; }
                if ((bits & 0x3UL) == 0) { bits >>= 2; index += 2; }
                if ((bits & 0x1UL) == 0) index += 1;
                return index;
            }

            public void Flush()
            {
                if (_writer.packet != null)
                    _module.FlushPacket(_player, _peer, ref _writer, keepBytes: true);
            }
        }
    }
}
