using PurrNet.Packing;

namespace PurrNet.Modules
{
    // Where an entry of a shared packet sits in it, so a peer that only observes some of the
    // packet's transforms gets theirs copied out instead of encoded again.
    internal struct NTEntryRef
    {
        public NetworkID nid;
        public NetworkTransform transform;
        public uint life;
        public int index;
        public int bodyStart;
        public int bodyBits;
        public int dist;
        public byte gen;
    }

    // Packet-local state. A new packet always starts a fresh length, id and distance
    // chain. The body in a plan is borrowed from the transform's per-tick cache.
    [DontPack]
    internal struct NTPacketWriter
    {
        // Worst-case delta framing for one length and one network id.
        private const int ENTRY_HEADER_BITS = 128;
        private int _count;
        private int _countPosition;
        private PackedInt _lastLength;
        private NetworkID _lastId;
        private int _lastDistance;

        public BitPacker packet { get; private set; }
        public NTSharedEntries entries { get; private set; }

        private int Length(int distance, int bodyBits) =>
            bodyBits + (distance == 0 ? 9 : distance == _lastDistance ? 2 : 2 + NTUnreliable.DISTANCE_BITS);

        // Always admit the first entry, even with a very small transport MTU.
        public bool WouldOverflow(long budgetBits, int distance, int bodyBits) =>
            packet != null && packet.positionInBits + Length(distance, bodyBits) + ENTRY_HEADER_BITS > budgetBits;

        private void BeginEntry(NetworkID id, int distance, byte generation, int bodyBits, bool retain)
        {
            if (packet == null)
            {
                packet = BitPackerPool.Get();
                if (retain)
                    entries = NTSharedEntries.Rent();
                _countPosition = packet.positionInBits;
                Packer<int>.Write(packet, 0);
            }

            PackedInt length = Length(distance, bodyBits);
            DeltaPacker<PackedInt>.Write(packet, _lastLength, length);
            DeltaPacker<NetworkID>.Write(packet, _lastId, id);
            _lastLength = length;
            _lastId = id;

            if (distance == 0)
            {
                packet.WriteBits(1UL | ((ulong)generation << 1), 9);
                if (entries != null)
                    entries.hasAbsolute = true;
            }
            else if (distance == _lastDistance)
                packet.WriteBits(2, 2);
            else
            {
                packet.WriteBits((ulong)(distance - 1) << 2, 2 + NTUnreliable.DISTANCE_BITS);
                _lastDistance = distance;
            }
            ++_count;
        }

        public void Append(NetworkTransform nt, ushort tick, in NTEntryPlan plan)
        {
            BeginEntry(nt.registration.id, plan.distance, plan.generation.gen, plan.bodyBits, true);
            packet.WriteBitsWithoutConsumingIt(plan.body, plan.bodyBits);
            entries.Add(new NTUnreliableEntry
            {
                nid = nt.registration.id,
                state = nt.capturedState,
                velocity = plan.velocity,
                tick = tick,
                gen = plan.generation.gen,
                genEpoch = plan.generation.epoch,
                revision = nt.capturedRevision,
                life = nt.registration.life,
                transform = nt
            });
        }

        // Copied entries never advance a follower's baseline. Only retain their
        // identity on anchor ticks so that a lost shared packet can be repaired.
        public void Copy(BitPacker source, in NTEntryRef entry, ushort tick)
        {
            BeginEntry(entry.nid, entry.dist, entry.gen, entry.bodyBits, NTUnreliable.IsAnchorTick(tick));
            packet.WriteBitsFrom(source, entry.bodyStart, entry.bodyBits);
            entries?.Add(new NTUnreliableEntry
            {
                nid = entry.nid,
                tick = tick,
                transform = entry.transform,
                life = entry.life
            });
        }

        public void Finish()
        {
            int end = packet.positionInBits;
            packet.SetBitPosition(_countPosition);
            Packer<int>.Write(packet, _count);
            packet.SetBitPosition(end);
        }
    }
}
