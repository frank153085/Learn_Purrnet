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

            private BitPacker _packer;
            private NTSharedEntries _entries;
            private int _count;
            private int _countPos;
            private int _lastDist;
            private NetworkID _lastNid;
            private PackedInt _lastLen;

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

                        bool sameDist = !entryRef.absolute && entryRef.dist == _lastDist;
                        int entryBits = (entryRef.absolute ? 9 : 2 + (sameDist ? 0 : NTUnreliable.DISTANCE_BITS)) +
                                        entryRef.bodyBits;

                        if (_packer != null &&
                            _packer.positionInBits + entryBits + ENTRY_HEADER_BITS > budgetBits)
                        {
                            Flush();
                        }

                        var packer = _packer;
                        if (packer == null)
                        {
                            packer = _packer = BitPackerPool.Get();
                            // Only missing anchors can trigger repairs. Other packets need a
                            // count on the wire but no per-transform snapshot list.
                            _entries = NTUnreliable.IsAnchorTick(_module._currentTick) ? NTSharedEntries.Rent() : null;
                            _count = 0;
                            _countPos = packer.positionInBits;
                            Packer<int>.Write(packer, 0);
                            _lastDist = 0;
                            _lastNid = default;
                            _lastLen = default;
                            sameDist = false;
                            entryBits = (entryRef.absolute ? 9 : 2 + NTUnreliable.DISTANCE_BITS) + entryRef.bodyBits;
                        }

                        PackedInt length = entryBits;
                        DeltaPacker<PackedInt>.Write(packer, _lastLen, length);
                        _lastLen = length;
                        DeltaPacker<NetworkID>.Write(packer, _lastNid, entryRef.nid);
                        _lastNid = entryRef.nid;

                        WriteEntryHeader(packer, entryRef.absolute, entryRef.gen, sameDist, entryRef.dist);
                        if (entryRef.absolute)
                        {
                            if (_entries != null)
                                _entries.hasAbsolute = true;
                        }
                        else
                        {
                            _lastDist = entryRef.dist;
                        }

                        packer.WriteBitsFrom(source, entryRef.bodyStart, entryRef.bodyBits);
                        // The shared stream holds these baselines: the peer's record only has to name
                        // the transforms, for the case where the packet is lost.
                        _count++;
                        _entries?.Add(new NTUnreliableEntry
                        {
                            nid = entryRef.nid,
                            tick = _module._currentTick,
                            transform = entryRef.transform,
                            life = entryRef.life
                        });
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
                var packer = _packer;
                if (packer == null)
                    return;

                var entries = _entries;
                _packer = null;
                _entries = null;

                var lastPos = packer.positionInBits;
                packer.SetBitPosition(_countPos);
                Packer<int>.Write(packer, _count);
                packer.SetBitPosition(lastPos);

                _module.CommitPacket(_player, _peer, packer, entries, keepBytes: true);
                packer.Dispose();
            }
        }
    }
}
