using System.Collections.Generic;
using PurrNet.Pooling;

namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
        // The delay is shared across senders in this scene. ACK windows, retained
        // entries and pending transforms stay with their individual streams.
        [DontPack]
        private struct BaselineAdoption
        {
            private float[] _ackLags;
            public int delay { get; private set; }

            public static BaselineAdoption Create() => new BaselineAdoption
            {
                _ackLags = new float[16],
                delay = 1
            };

            public bool IsDue(ushort tick, ushort sentTick) => (short)(tick - sentTick) >= delay;

            // Every peer adopts a sent anchor at the same delay. Waiting for the median ack lag means
            // most acks (and so most losses) are known by then; the rest adopt optimistically.
            public void UpdateDelay(in SendGroups sendGroups)
            {
                int count = 0;
                foreach (var stream in sendGroups.Values)
                {
                    float lag = stream.delivery.anchorAckLag;
                    if (lag <= 0)
                        continue;
                    if (count == _ackLags.Length)
                        System.Array.Resize(ref _ackLags, count * 2);
                    int j = count++;
                    for (; j > 0 && _ackLags[j - 1] > lag; j--)
                        _ackLags[j] = _ackLags[j - 1];
                    _ackLags[j] = lag;
                }

                if (count == 0)
                    return;

                float median = _ackLags[(count - 1) / 2];
                delay = System.Math.Clamp((int)System.Math.Ceiling(median) + 1, 2, NTUnreliable.ANCHOR_REFRESH_AGE);
            }

            public bool SameDueAnchors(ushort tick, NTUnreliableSendStream follower, NTUnreliableSendStream leader)
            {
                var followerAnchors = follower.delivery.deferredAnchors;
                var leaderAnchors = leader.delivery.deferredAnchors;
                int f = 0;
                int l = 0;
                while (true)
                {
                    while (f < followerAnchors.Count && !IsDue(tick, followerAnchors[f].tick))
                        f++;
                    while (l < leaderAnchors.Count && !IsDue(tick, leaderAnchors[l].tick))
                        l++;

                    bool fe = f >= followerAnchors.Count;
                    bool le = l >= leaderAnchors.Count;
                    if (fe || le)
                        return fe && le;

                    var fa = followerAnchors[f];
                    var la = leaderAnchors[l];
                    if (!ReferenceEquals(fa.entries, la.entries))
                        return false;

                    var fd = follower.delivery.Decide(fa.seq);
                    var ld = leader.delivery.Decide(la.seq);
                    if (fd != ld && (fd == NTAnchorDecision.Lost || ld == NTAnchorDecision.Lost ||
                                     AnyCompletes(leader, la.entries)))
                        return false;

                    f++;
                    l++;
                }
            }

            public static void ProcessAck(NetworkTransformModule module, NTUnreliableSendStream stream,
                ushort seq, uint ackBits)
            {
                // Reject the entire mask if its head was never sent on this stream.
                // A delayed ACK from the previous scene can otherwise confirm fresh packets.
                ref readonly var head = ref stream.delivery.ring[seq % NTUnreliable.RING_SIZE];
                if (!head.used || head.seq != seq)
                    return;

                stream.delivery.ObserveAck(seq, ackBits);

                using var _ = _processAckMarker.Auto();
                List<int> completed = null;

                try
                {
                    TryAdoptAck(module, stream, seq, ref completed);
                    for (int i = 0; i < 32; i++)
                    {
                        if ((ackBits & (1u << i)) != 0)
                            TryAdoptAck(module, stream, (ushort)(seq - 1 - i), ref completed);
                    }

                    if (completed != null)
                        RemovePendingCompleted(stream, completed);
                }
                finally
                {
                    if (completed != null)
                        ListPool<int>.Destroy(completed);
                }
            }

            public static void RemovePendingCompleted(NTUnreliableSendStream stream, List<int> completed)
            {
                if (completed.Count == 0)
                    return;

                var flags = stream.slots.ackCompleted;
                for (int i = 0; i < completed.Count; i++)
                    flags[completed[i]] = true;

                var pending = stream.pending;
                int writeIndex = 0;
                for (int readIndex = 0; readIndex < pending.Count; readIndex++)
                {
                    var nt = pending[readIndex];
                    int index = nt is null ? -1 : nt.registration.GetIndex(stream.asServer);
                    if (index >= 0 && index < flags.Length && flags[index])
                    {
                        stream.slots.pendingByIndex[index] = false;
                        continue;
                    }

                    pending[writeIndex++] = nt;
                }

                if (writeIndex < pending.Count)
                    pending.RemoveRange(writeIndex, pending.Count - writeIndex);

                for (int i = 0; i < completed.Count; i++)
                    flags[completed[i]] = false;
            }

            private static void TryAdoptAck(NetworkTransformModule module, NTUnreliableSendStream stream,
                ushort seq, ref List<int> completed)
            {
                ref var slot = ref stream.delivery.ring[seq % NTUnreliable.RING_SIZE];
                if (!slot.used || slot.seq != seq || slot.acked)
                    return;

                slot.acked = true;

                // Fan-out streams adopt anchors at a fixed delay after the anchor tick instead of on
                // arrival: every peer whose ack landed inside the window switches on the same tick,
                // so their baselines (and therefore their packets) stay identical.
                // The deferred record takes over the slot entries, since the ring may wrap first.
                if (slot.anchor && stream.asServer)
                {
                    stream.delivery.ObserveLag(module._currentTick, slot.tick);

                    // Adopted before its ack arrived: the ack now confirms delivery, so transforms
                    // whose final state it carried can complete.
                    if (slot.optimistic && (stream.leader != module._global || slot.patch))
                        CompleteAdopted(module, stream, slot.entries, ref completed);

                    NTSharedEntries.Release(slot.entries);
                    slot.entries = null;
                    return;
                }

                // Repair slots and shared packets may track delivery without owning
                // per-peer state. Their ACK is valid even after a follower detaches.
                if (slot.entries == null)
                    return;

                // A global fan-out peer takes the shared packets' baselines from the shared stream; only
                // its own patch packets carry state it adopts itself.
                if (stream.leader == module._global && module._global != null)
                {
                    if (!slot.patch)
                    {
                        NTSharedEntries.Release(slot.entries);
                        slot.entries = null;
                        return;
                    }
                }
                // First-baseline adoption is per-peer state: split the peer from its leader or followers.
                else if (slot.entries is not NTSharedEntries { hasAbsolute: false })
                    module.sendGroups.Detach(stream);

                AdoptEntries(module, stream, slot.entries, slot.order, slot.anchor, true, ref completed);
                slot.entries = null;
            }

            public void AdoptDeferredAnchors(NetworkTransformModule module, NTUnreliableSendStream stream)
            {
                var deferred = stream.delivery.deferredAnchors;
                if (deferred.Count == 0)
                    return;

                List<int> completed = null;

                try
                {
                    int writeIndex = 0;
                    for (int i = 0; i < deferred.Count; i++)
                    {
                        var anchor = deferred[i];
                        if (!IsDue(module._currentTick, anchor.tick))
                        {
                            deferred[writeIndex++] = anchor;
                            continue;
                        }

                        switch (stream.delivery.Decide(anchor.seq))
                        {
                            case NTAnchorDecision.Lost:
                                NTSharedEntries.Release(anchor.entries);
                                break;
                            case NTAnchorDecision.Acked:
                                AdoptEntries(module, stream, anchor.entries, anchor.order, true, true, ref completed);
                                break;
                            default:
                                stream.delivery.MarkOptimistic(anchor.seq);
                                AdoptEntries(module, stream, anchor.entries, anchor.order, true, false, ref completed);
                                break;
                        }
                        anchor.ReleasePayload(module._repairs);
                    }

                    deferred.RemoveRange(writeIndex, deferred.Count - writeIndex);

                    if (completed != null)
                        RemovePendingCompleted(stream, completed);
                }
                finally
                {
                    if (completed != null)
                        ListPool<int>.Destroy(completed);
                }
            }

            private static bool CanComplete(NTUnreliableSendStream state, in NTUnreliableEntry entry, NetworkTransform nt,
                int index)
            {
                bool restSettled = !nt.hasSyncStrategy ||
                                   state.slots.adaptiveByIndex[index] is not { } lastWrite ||
                                   (lastWrite.restConfirmed && lastWrite.redundancy == 0);
                return entry.genEpoch == nt.sendGenEpoch && entry.revision == nt.capturedRevision && restSettled;
            }

            // Completes transforms whose optimistically adopted baseline is the acknowledged entry.
            private static void CompleteAdopted(NetworkTransformModule module, NTUnreliableSendStream stream,
                List<NTUnreliableEntry> list, ref List<int> completed)
            {
                if (list == null)
                    return;

                var state = stream.leader == module._global && module._global != null ? stream : stream.leader ?? stream;
                int start = completed?.Count ?? 0;

                for (int i = 0; i < list.Count; i++)
                {
                    var entry = list[i];
                    var nt = entry.transform;
                    if (!module.IsLive(nt) || !nt.registration.id.Equals(entry.nid) || entry.life != nt.registration.life)
                        continue;

                    int index = nt.registration.GetIndex(stream.asServer);
                    if (index < 0 || index >= state.slots.baselines.Length)
                        continue;

                    ref var baseline = ref state.slots.baselines[index];
                    if (!baseline.has || baseline.tick != entry.tick || baseline.revision != entry.revision ||
                        !state.slots.pendingByIndex[index] || !CanComplete(state, entry, nt, index))
                        continue;

                    completed ??= ListPool<int>.Instantiate();
                    completed.Add(index);
                }

                // Removing pending transforms is per-peer state.
                if (completed != null && completed.Count > start && stream.leader != module._global)
                    module.sendGroups.Detach(stream);
            }

            // Whether adopting these entries with completion would change the pending set.
            private static bool AnyCompletes(NTUnreliableSendStream state, List<NTUnreliableEntry> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var entry = list[i];
                    var nt = entry.transform;
                    if (nt is null || nt.registration.GetIndex(state.asServer) < 0 || !nt.registration.id.Equals(entry.nid))
                        continue;

                    int index = nt.registration.GetIndex(state.asServer);
                    if (index < state.slots.pendingByIndex.Length && state.slots.pendingByIndex[index] &&
                        CanComplete(state, entry, nt, index))
                        return true;
                }

                return false;
            }

            public static void AdoptEntries(NetworkTransformModule module, NTUnreliableSendStream stream,
                List<NTUnreliableEntry> list, uint order, bool anchor, bool allowComplete, ref List<int> completed,
                List<NetworkID> excluded = null)
            {
                // Off-anchor packets only establish first baselines, and those entries are absolute.
                int count = anchor || list is not NTSharedEntries { hasAbsolute: false } ? list.Count : 0;
                for (int i = 0; i < count; i++)
                {
                    var entry = list[i];
                    if (excluded != null && excluded.Contains(entry.nid))
                        continue;

                    var nt = entry.transform;
                    if (!module.IsLive(nt) || !nt.registration.id.Equals(entry.nid))
                    {
                        if (!module._registry.TryGet(entry.nid, out nt))
                            continue;
                    }

                    // Entries of an earlier registration (pooled respawn, or another instance under
                    // the same id) never become baselines of the current one.
                    if (entry.transform is not null && (!ReferenceEquals(entry.transform, nt) || entry.life != nt.registration.life))
                        continue;

                    // ACK slots are processed newest-first. Once a newer state for this transform was
                    // adopted, older retransmissions cannot improve its baseline or complete a newer
                    // revision, so skip the registration/generation work entirely.
                    int index = nt.registration.GetIndex(stream.asServer);
                    ref var currentBaseline = ref stream.slots.baselines[index];
                    // Ticks order adoptions in any peer's packet numbering (follower state is copied
                    // between peers); the packet order only breaks ties within a tick.
                    if (currentBaseline.has && ((short)(entry.tick - currentBaseline.tick) < 0 ||
                                                (entry.tick == currentBaseline.tick && order <= currentBaseline.order)))
                        continue;

                    // Only anchor packets move an established baseline, even when an off-anchor packet
                    // already carries the current revision: every peer then holds the same baseline tick
                    // and the per-peer share keys converge.
                    if (currentBaseline.has && !anchor)
                        continue;

                    uint expectedEpoch = stream.generationOverrides.Count > 0 &&
                                         stream.generationOverrides.TryGetValue(entry.nid, out var generation)
                        ? generation.epoch
                        : nt.sendGenEpoch;

                    bool restSettled = !nt.hasSyncStrategy ||
                                       stream.slots.adaptiveByIndex[index] is not { } lastWrite ||
                                       (lastWrite.restConfirmed && lastWrite.redundancy == 0);

                    bool completes = entry.genEpoch == expectedEpoch && entry.revision == nt.capturedRevision &&
                                     restSettled;

                    if (currentBaseline.hasFloor && (short)(entry.tick - currentBaseline.floorTick) <= 0)
                        continue;

                    if (stream.slots.prevBaselines != null)
                        stream.slots.prevBaselines[index] = currentBaseline;

                    currentBaseline.has = true;
                    currentBaseline.hasFloor = false;
                    currentBaseline.state = entry.state;
                    currentBaseline.velocity = entry.velocity;
                    currentBaseline.tick = entry.tick;
                    currentBaseline.gen = entry.gen;
                    currentBaseline.genEpoch = entry.genEpoch;
                    currentBaseline.revision = entry.revision;
                    currentBaseline.order = order;

                    if (completes && allowComplete)
                    {
                        completed ??= ListPool<int>.Instantiate();
                        completed.Add(index);
                    }
                }

                // Once this packet is acknowledged, every state needed for future deltas lives
                // in stream.slots.baselines. Retaining the packet's full snapshots until ring wrap makes
                // clean-link memory scale with 64 packets instead of the actual in-flight window.
                NTSharedEntries.Release(list);
            }
        }
    }
}
