using System.Collections.Generic;
using PurrNet.Packing;

namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
        private struct NTShareKey
        {
            public NetworkID nid;
            public ushort tick;
            public byte gen;
            public byte mode;
            public uint genEpoch;
            public NetworkTransformVelocity velocity;
            public byte writeFlags;
            public byte writeRefresh;
            public byte writeRedundancy;
            public ushort writeTick;
            public ushort writePrevTick;
            public ushort writePrevPrevTick;
            public uint writeRevision;
        }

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
            public long budgetBits;
            public int keyCount;
            public int next;
            public NTShareKey[] keys = System.Array.Empty<NTShareKey>();
            public BitPacker packet;
            public List<NTUnreliableEntry> entries;
            public NTUnreliableSendStream origin;
            public int index;
            public readonly List<(int index, NTLastAdaptiveWrite write)> adaptive = new();
        }

        // One send pass owns all retained packets. Global packets use entry references,
        // other streams locate identical packets by their first transform and key sequence.
        private sealed class SharedPacketCache
        {
            private readonly NetworkTransformModule _module;
            private readonly List<NTSharePacket> _packets = new();
            private int _count;
            private NTShareKey[] _keys = new NTShareKey[64];
            private int[] _head = new int[64];
            private int[] _headPass = new int[64];
            private int _pass = 1;

            public SharedPacketCache(NetworkTransformModule module)
            {
                _module = module;
            }

            public NTSharePacket this[int index] => _packets[index];

            private static bool KeyEquals(in NTShareKey a, in NTShareKey b)
            {
                return a.mode == b.mode && a.tick == b.tick && a.gen == b.gen &&
                       a.genEpoch == b.genEpoch && a.nid.Equals(b.nid) &&
                       a.velocity.posX == b.velocity.posX && a.velocity.posY == b.velocity.posY &&
                       a.velocity.posZ == b.velocity.posZ && a.velocity.rotX == b.velocity.rotX &&
                       a.velocity.rotY == b.velocity.rotY && a.velocity.rotZ == b.velocity.rotZ &&
                       a.velocity.rotW == b.velocity.rotW && a.velocity.scaleX == b.velocity.scaleX &&
                       a.velocity.scaleY == b.velocity.scaleY && a.velocity.scaleZ == b.velocity.scaleZ &&
                       a.writeFlags == b.writeFlags && a.writeTick == b.writeTick &&
                       a.writePrevTick == b.writePrevTick && a.writePrevPrevTick == b.writePrevPrevTick &&
                       a.writeRevision == b.writeRevision && a.writeRefresh == b.writeRefresh &&
                       a.writeRedundancy == b.writeRedundancy;
            }

            public bool TryBuildShareKeys(NTUnreliableSendStream stream, ushort currentTick, out int keyCount)
            {
                keyCount = 0;

                if (stream.generationOverrides.Count > 0)
                    return false;

                var pending = stream.pending;
                bool global = stream == _module._global;
                bool asServer = _module._asServer;
                if (!global && _keys.Length < pending.Count)
                    System.Array.Resize(ref _keys, System.Math.Max(pending.Count, _keys.Length * 2));

                for (int i = 0; i < pending.Count;)
                {
                    var nt = pending[i];
                    if (nt is null || nt.registration.GetIndex(asServer) < 0)
                    {
                        pending.RemoveAt(i);
                        continue;
                    }

                    if (nt.adaptiveDebugDumpEnabled)
                        return false;

                    ref var baseline = ref stream.slots.baselines[nt.registration.GetIndex(stream.asServer)];
                    uint epoch = nt.sendGenEpoch;
                    bool hasAcked = baseline.has && baseline.genEpoch == epoch;

                    NTLastAdaptiveWrite lastWrite = null;
                    bool adaptive = nt.hasSyncStrategy;
                    bool hasLastWrite = adaptive && (lastWrite = stream.GetAdaptive(nt)) != null;

                    if (hasAcked && baseline.revision == nt.capturedRevision &&
                        (!hasLastWrite ||
                         (lastWrite.restConfirmed && lastWrite.redundancy == 0)))
                    {
                        pending.RemoveAt(i);
                        stream.SetPending(nt, false);
                        continue;
                    }

                    // Global packets are already shared by construction. No other stream will
                    // search for matching keys or replay their adaptive state.
                    if (global)
                    {
                        keyCount++;
                        i++;
                        continue;
                    }

                    int tickDist = hasAcked ? (short)(currentTick - baseline.tick) : 0;
                    bool canDelta = hasAcked && tickDist >= 1 && tickDist < NTUnreliable.MAX_BASELINE_AGE &&
                                    nt.CanDeltaAgainst(baseline.state);

                    ref var key = ref _keys[keyCount++];
                    key.nid = nt.registration.id;

                    if (canDelta)
                    {
                        key.mode = 1;
                        key.tick = baseline.tick;
                        key.gen = baseline.gen;
                        key.genEpoch = baseline.genEpoch;
                        key.velocity = baseline.velocity;
                    }
                    else
                    {
                        key.mode = 2;
                        key.tick = 0;
                        key.gen = nt.sendGen;
                        key.genEpoch = epoch;
                        key.velocity = default;
                    }

                    if (hasLastWrite)
                    {
                        key.writeFlags = (byte)(1 | (lastWrite.hasPrev ? 2 : 0) | (lastWrite.hasPrevPrev ? 4 : 0) |
                                                (lastWrite.restConfirmed ? 8 : 0));
                        key.writeTick = lastWrite.tick;
                        key.writePrevTick = lastWrite.prevTick;
                        key.writePrevPrevTick = lastWrite.prevPrevTick;
                        key.writeRevision = lastWrite.revision;
                        key.writeRefresh = lastWrite.refreshInterval;
                        key.writeRedundancy = lastWrite.redundancy;
                    }
                    else
                    {
                        key.writeFlags = 0;
                        key.writeTick = 0;
                        key.writePrevTick = 0;
                        key.writePrevPrevTick = 0;
                        key.writeRevision = 0;
                        key.writeRefresh = 0;
                        key.writeRedundancy = 0;
                    }

                    i++;
                }

                return true;
            }

            // A packet is self-contained (its dist/nid/length chains restart) and names baselines by
            // tick, so any packet another stream wrote this tick from the same entry keys is
            // byte-identical for this stream.
            public NTSharePacket FindSharePacket(NTUnreliableSendStream stream, int start, int keyCount)
            {
                int head = stream.pending[start].registration.GetIndex(_module._asServer);
                if (head >= _headPass.Length || _headPass[head] != _pass)
                    return null;

                for (int p = _head[head]; p >= 0;)
                {
                    var record = _packets[p];
                    p = record.next;

                    if (record.budgetBits != stream.budgetBits || start + record.keyCount > keyCount)
                        continue;

                    bool equal = true;
                    for (int i = 0; i < record.keyCount && equal; i++)
                        equal = KeyEquals(record.keys[i], _keys[start + i]);

                    if (equal)
                        return record;
                }

                return null;
            }

            public void RecordSharePacket(NTUnreliableSendStream stream, int start, int end,
                BitPacker packet, List<NTUnreliableEntry> entries, List<(int index, NTLastAdaptiveWrite write)> adaptive)
            {
                if (_count == _packets.Count)
                    _packets.Add(new NTSharePacket());

                int index = _count++;
                var record = _packets[index];
                record.origin = stream;
                record.index = index;
                stream.tickPackets.Add(index);
                stream.tickFresh = true;
                int keyCount = end - start;
                record.budgetBits = stream.budgetBits;
                record.keyCount = keyCount;
                record.packet = packet;
                record.entries = entries;
                NTSharedEntries.Retain(entries);
                record.mixed = false;
                if (stream == _module._global)
                {
                    if (record.refs.Length < _module._packetRefs.Count)
                        record.refs = new NTEntryRef[System.Math.Max(_module._packetRefs.Count, record.refs.Length * 2)];
                    _module._packetRefs.CopyTo(record.refs);
                    return;
                }

                record.adaptive.AddRange(adaptive);
                if (record.keys.Length < keyCount)
                    record.keys = new NTShareKey[System.Math.Max(keyCount, record.keys.Length * 2)];

                System.Array.Copy(_keys, start, record.keys, 0, keyCount);

                int head = stream.pending[start].registration.GetIndex(_module._asServer);
                if (head >= _headPass.Length)
                {
                    int size = System.Math.Max(head + 1, _headPass.Length * 2);
                    System.Array.Resize(ref _head, size);
                    System.Array.Resize(ref _headPass, size);
                }

                record.next = _headPass[head] == _pass ? _head[head] : -1;
                _head[head] = index;
                _headPass[head] = _pass;
            }

            public void ReleaseShareGroups()
            {
                for (int p = 0; p < _count; p++)
                {
                    var record = _packets[p];
                    record.packet.Dispose();
                    record.packet = null;
                    NTSharedEntries.Release(record.entries);
                    record.entries = null;
                    record.origin = null;
                    record.adaptive.Clear();
                }

                _count = 0;
                _pass++;
            }
        }
    }
}
