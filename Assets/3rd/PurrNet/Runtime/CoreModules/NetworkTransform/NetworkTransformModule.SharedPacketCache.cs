using System.Collections.Generic;
using PurrNet.Packing;

namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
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

            private static bool ObservedByAllPeers(NetworkTransform nt, PlayerID localPlayer, int peerCount,
                int botCount, bool asServer)
            {
                if (nt.HasRemoteController || !nt.id.HasValue || !nt.IsSpawned(asServer))
                    return false;

                var observers = nt.observers;
                int count = observers?.Count ?? 0;
                // A local observer can make the raw count equal the peer count even when a
                // remote peer is missing. A separately rendered host view has its own peer slot.
                int visible = count;
                if (localPlayer != PlayerID.Server && nt.IsObserver(localPlayer))
                    visible--;

                if (botCount > 0)
                {
                    if (visible == peerCount + botCount)
                        return true;

                    for (int i = count; i-- > 0;)
                    {
                        if (observers[i].isBot)
                            visible--;
                    }
                }

                return visible == peerCount;
            }

            // Which peers observe which entries of a shared packet. Packets whose transforms every
            // peer observes (the common case) are left unmarked and replayed as they are.
            public void MarkObservers(NTPeerSlotIndex slots, PlayerID localPlayer, int botCount, bool asServer)
            {
                int peerCount = slots.Count;
                int count = entries.Count;
                mixed = false;
                for (int e = 0; e < count; e++)
                {
                    if (!ObservedByAllPeers(refs[e].transform, localPlayer, peerCount, botCount, asServer))
                    {
                        mixed = true;
                        break;
                    }
                }

                if (!mixed)
                    return;

                words = (count + 63) >> 6;
                if (rows.Length < peerCount * words)
                    rows = new ulong[peerCount * words];
                else
                    System.Array.Clear(rows, 0, peerCount * words);
                if (all.Length < words)
                    all = new ulong[words];
                else
                    System.Array.Clear(all, 0, words);
                if (visible.Length < peerCount)
                    visible = new int[peerCount];
                else
                    System.Array.Clear(visible, 0, peerCount);
                allCount = 0;

                for (int e = 0; e < count; e++)
                {
                    var nt = refs[e].transform;
                    ulong bit = 1UL << (e & 63);
                    if (ObservedByAllPeers(nt, localPlayer, peerCount, botCount, asServer))
                    {
                        all[e >> 6] |= bit;
                        allCount++;
                        continue;
                    }

                    var observers = nt.observers;
                    int observerCount = observers?.Count ?? 0;
                    for (int o = 0; o < observerCount; o++)
                    {
                        if (!slots.TryGetSlot(observers[o], out int slot))
                            continue;
                        rows[slot * words + (e >> 6)] |= bit;
                        visible[slot]++;
                    }
                }
            }
        }

        // Only this send pass owns packet buffers and offsets. Delivery histories retain
        // references to the entries independently for ACK processing and repairs.
        private sealed class SharedPacketCache
        {
            private readonly List<NTSharePacket> _packets = new();
            public int Count { get; private set; }
            public NTSharePacket this[int index] => _packets[index];

            public NTSharePacket Rent(in NTPacketWriter writer)
            {
                if (Count == _packets.Count)
                    _packets.Add(new NTSharePacket());

                var record = _packets[Count++];
                record.packet = writer.packet;
                record.entries = writer.entries;
                NTSharedEntries.Retain(record.entries);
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
