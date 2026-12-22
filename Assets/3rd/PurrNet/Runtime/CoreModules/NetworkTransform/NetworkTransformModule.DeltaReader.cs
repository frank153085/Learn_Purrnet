using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Packing;

namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
        // Receiving a sequence number is provisional until its packet decodes.
        // This snapshot excludes the reverse-direction ACK processed before decoding.
        private readonly struct ReceiveWindow
        {
            private readonly bool _initialized;
            private readonly ushort _sequence;
            private readonly long _order;
            private readonly uint _bits;
            private readonly bool _dirty;

            public ReceiveWindow(NTUnreliableRecvStream stream)
            {
                _initialized = stream.ackInit;
                _sequence = stream.latestSeq;
                _order = stream.latestOrder;
                _bits = stream.ackBits;
                _dirty = stream.ackDirty;
            }

            public void Restore(NTUnreliableRecvStream stream)
            {
                stream.ackInit = _initialized;
                stream.latestSeq = _sequence;
                stream.latestOrder = _order;
                stream.ackBits = _bits;
                stream.ackDirty = _dirty;
            }
        }

        // Header compression is chained within one packet. Entries skipped because
        // of a patch or a missing object still have to advance all three predictors.
        internal ref struct DeltaReader
        {
            private readonly BitPacker _packet;
            private readonly int _end;
            private PackedInt _lastLength;
            private NetworkID _lastId;
            private int _lastDistance;

            public DeltaReader(BitPacker packet, int end)
            {
                this = default;
                _packet = packet;
                _end = end;
            }

            public bool TryReadCount(out int count)
            {
                count = 0;
                Packer<int>.Read(_packet, ref count);
                // Each entry consumes at least one bit. Bound the loop before starting it.
                return count >= 0 && count <= _end - _packet.positionInBits;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool TryReadHeader(out NetworkID id, out int bodyEnd, out bool absolute,
                out byte generation, out int distance)
            {
                PackedInt length = default;
                DeltaPacker<PackedInt>.Read(_packet, _lastLength, ref length);
                _lastLength = length;
                DeltaPacker<NetworkID>.Read(_packet, _lastId, ref _lastId);
                id = _lastId;

                int start = _packet.positionInBits;
                generation = default;
                distance = 0;
                if (!IsValidEntryBounds(start, length.value, _end))
                {
                    bodyEnd = 0;
                    absolute = false;
                    return false;
                }

                bodyEnd = start + length.value;
                absolute = _packet.ReadBits(1) == 1;
                if (absolute)
                    Packer<byte>.Read(_packet, ref generation);
                else if (_packet.ReadBits(1) == 1)
                    distance = _lastDistance;
                else
                {
                    distance = (int)_packet.ReadBits(NTUnreliable.DISTANCE_BITS) + 1;
                    _lastDistance = distance;
                }

                return _packet.positionInBits <= bodyEnd;
            }
        }

        private static void CommitDecodedPacket(NTUnreliableRecvStream stream,
            in NetworkTransformUnreliableDelta data, List<NTUnreliableEntry> decoded)
        {
            if (data.patch)
            {
                stream.hasPatches = true;
                stream.lastPatchTick = data.tick;
            }

            if (data.repair)
                stream.sendsRepairs = true;

            for (int i = 0; i < decoded.Count; i++)
            {
                var entry = decoded[i];
                var history = entry.transform.unreliableRecvHistory ??= new NTRecvHistory();
                history.Store(entry.tick, entry.state, entry.velocity, entry.gen, data.patch);

                if (data.patch && stream.pendingNacks.TryGetValue(entry.nid, out var nackTick) &&
                    nackTick == entry.tick)
                    stream.pendingNacks.Remove(entry.nid);
            }

            ref var slot = ref stream.ring[data.seq % NTUnreliable.RING_SIZE];
            slot = new NTUnreliableSlot { used = true, seq = data.seq };
            stream.ackDirty = true;
            stream.packetsSinceAck++;
            if (NTUnreliable.IsAnchorTick(data.tick))
                stream.anchorUnacked = true;
        }
    }
}
