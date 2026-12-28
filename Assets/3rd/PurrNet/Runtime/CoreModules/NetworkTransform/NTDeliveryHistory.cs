using System.Collections.Generic;
using PurrNet.Pooling;

namespace PurrNet.Modules
{
    internal enum NTAnchorDecision : byte
    {
        Lost,
        Acked,
        Optimistic
    }

    // Packet numbers and ACKs are per peer even when multiple peers share an encoding.
    // Keep the original order on a repaired anchor so a late ACK cannot move time back.
    [DontPack]
    internal struct NTDeliveryHistory
    {
        public NTUnreliableSlot[] ring { get; private set; }
        public List<NTDeferredAnchor> deferredAnchors { get; private set; }
        public ushort nextSeq { get; private set; }
        public uint nextOrder { get; private set; }
        public float anchorAckLag { get; private set; }
        public bool hasAckWindow { get; private set; }
        private ushort _lastAckSeq;
        private uint _lastAckBits;

        public static NTDeliveryHistory Create() => new NTDeliveryHistory
        {
            ring = new NTUnreliableSlot[NTUnreliable.RING_SIZE],
            deferredAnchors = new List<NTDeferredAnchor>(),
            nextSeq = 1,
            nextOrder = 1
        };

        public void ObserveAck(ushort seq, uint ackBits)
        {
            if (hasAckWindow && (short)(seq - _lastAckSeq) < 0)
                return;

            hasAckWindow = true;
            _lastAckSeq = seq;
            _lastAckBits = ackBits;
        }

        public void ObserveLag(ushort tick, ushort sentTick)
        {
            // Rise at once and decay slowly so the adoption delay follows slower ACKs.
            float lag = (short)(tick - sentTick);
            anchorAckLag = lag >= anchorAckLag ? lag : anchorAckLag + (lag - anchorAckLag) * 0.05f;
        }

        // Until the ACK window shows a loss, peers can adopt the same baseline.
        // Only a real ACK completes a transform.
        public NTAnchorDecision Decide(ushort seq)
        {
            ref var slot = ref ring[seq % NTUnreliable.RING_SIZE];
            if (!slot.used || slot.seq != seq)
                return NTAnchorDecision.Lost;

            if (slot.acked)
                return NTAnchorDecision.Acked;

            if (!hasAckWindow)
                return NTAnchorDecision.Optimistic;

            int d = (short)(_lastAckSeq - seq);
            if (d <= 0)
                return NTAnchorDecision.Optimistic;
            if (d > NTUnreliable.ACK_WINDOW)
                return NTAnchorDecision.Lost;

            return (_lastAckBits & (1u << (d - 1))) == 0 ? NTAnchorDecision.Lost : NTAnchorDecision.Acked;
        }

        public void MarkOptimistic(ushort seq) => ring[seq % NTUnreliable.RING_SIZE].optimistic = true;

        // Record the ring slot before retaining a separate reference for deferred adoption.
        public void RecordSlot(ushort tick, bool anchor, bool patch, List<NTUnreliableEntry> entries)
        {
            ref var slot = ref ring[nextSeq % NTUnreliable.RING_SIZE];
            if (slot.entries != null)
                NTSharedEntries.Release(slot.entries);
            if (entries != null)
                NTSharedEntries.Retain(entries);

            slot = new NTUnreliableSlot
            {
                used = true,
                anchor = anchor,
                seq = nextSeq,
                order = nextOrder,
                tick = tick,
                entries = entries,
                patch = patch
            };
        }

        public void DeferAnchor(ushort tick, List<NTUnreliableEntry> entries, bool patch,
            List<NetworkID> excluded, byte[] bytes, int length)
        {
            NTSharedEntries.Retain(entries);
            deferredAnchors.Add(new NTDeferredAnchor
            {
                entries = entries,
                patch = patch,
                excluded = CopyExcluded(excluded),
                order = nextOrder,
                seq = nextSeq,
                tick = tick,
                bytes = bytes,
                length = length
            });
        }

        public ushort RecordRepair(ushort tick, in NTDeferredAnchor original)
        {
            RecordSlot(tick, false, false, null);
            // The existing reference passes to this deferred record.
            deferredAnchors.Add(new NTDeferredAnchor
            {
                entries = original.entries,
                excluded = CopyExcluded(original.excluded),
                order = original.order,
                seq = nextSeq,
                tick = original.tick,
                repaired = true
            });
            return Advance();
        }

        public ushort Advance()
        {
            ushort seq = nextSeq;
            nextSeq += 1;
            nextOrder += 1;
            return seq;
        }

        private static List<NetworkID> CopyExcluded(List<NetworkID> excluded)
        {
            if (excluded == null || excluded.Count == 0)
                return null;

            var copy = ListPool<NetworkID>.Instantiate();
            copy.AddRange(excluded);
            return copy;
        }

        // The leader already covered these anchors for this follower.
        public void DropDueAnchors(ushort tick, int delay, NTRepairCache repairs = null)
        {
            var deferred = deferredAnchors;
            int writeIndex = 0;
            for (int i = 0; i < deferred.Count; i++)
            {
                var anchor = deferred[i];
                if ((short)(tick - anchor.tick) < delay)
                {
                    deferred[writeIndex++] = anchor;
                    continue;
                }

                if (Decide(anchor.seq) == NTAnchorDecision.Optimistic)
                    MarkOptimistic(anchor.seq);

                NTSharedEntries.Release(anchor.entries);
                anchor.ReleasePayload(repairs);
            }

            deferred.RemoveRange(writeIndex, deferred.Count - writeIndex);
        }

        public void ReleaseDeferred(NTRepairCache repairs = null)
        {
            for (int i = 0; i < deferredAnchors.Count; i++)
            {
                NTSharedEntries.Release(deferredAnchors[i].entries);
                deferredAnchors[i].ReleasePayload(repairs);
            }
            deferredAnchors.Clear();
        }
    }
}
