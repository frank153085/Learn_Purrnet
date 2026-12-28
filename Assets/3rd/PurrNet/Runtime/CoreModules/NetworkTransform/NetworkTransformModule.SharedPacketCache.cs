using System.Collections.Generic;
using PurrNet.Packing;

namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
        // Where an entry of a shared packet sits in it, so a peer that only observes some of the
        // packet's transforms gets theirs copied out instead of encoded again.
        private struct NTEntryRef
        {
            public NetworkID nid;
            public NetworkTransform transform;
            public uint life;
            public int index;
            public int bodyStart;
            public int bodyBits;
            public int dist;
            public bool absolute;
            public byte gen;
        }

        private sealed class NTSharePacket
        {
            public NTEntryRef[] refs = new NTEntryRef[64];
            // Set when some peer does not observe every transform of the packet: one row of
            // entry bits per peer slot, plus the entries every peer observes.
            public bool mixed;
            public int words;
            public ulong[] rows = new ulong[0];
            public ulong[] all = new ulong[0];
            public int[] visible = new int[0];
            public int allCount;
            public BitPacker packet;
            public NTSharedEntries entries;
        }

        // Only this send pass owns packet buffers and offsets. Delivery histories retain
        // references to the entries independently for ACK processing and repairs.
        private sealed class SharedPacketCache
        {
            private readonly List<NTSharePacket> _packets = new();
            public int Count { get; private set; }
            public NTSharePacket this[int index] => _packets[index];

            public NTSharePacket Rent()
            {
                if (Count == _packets.Count)
                    _packets.Add(new NTSharePacket());

                var record = _packets[Count++];
                record.packet = BitPackerPool.Get();
                record.entries = NTSharedEntries.Rent();
                NTSharedEntries.Retain(record.entries);
                Packer<int>.Write(record.packet, 0);
                return record;
            }

            public void Release()
            {
                for (int p = 0; p < Count; p++)
                {
                    var record = _packets[p];
                    record.packet.Dispose();
                    record.packet = null;
                    System.Array.Clear(record.refs, 0, record.entries.Count);
                    NTSharedEntries.Release(record.entries);
                    record.entries = null;
                }

                Count = 0;
            }
        }
    }
}
