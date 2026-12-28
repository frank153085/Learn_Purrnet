using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Packing;
using PurrNet.Transports;

namespace PurrNet.Modules
{
    public sealed partial class RPCBatch
    {
        // Stable slots let the recipient cache recognize a group until its membership
        // changes. Only this component writes both members and batch.groupPlusOne.
        [DontPack]
        private struct SharedGroups
        {
            private readonly List<SharedRPCBatch> _slots;
            private readonly Stack<SharedRPCBatch> _free;
            private readonly List<int> _newGroup;
            private readonly List<int> _groupScratch;
            private ulong[] _batchOp;
            private ulong _queueOp;

            public SharedGroups(int batchCapacity)
            {
                _slots = new();
                _free = new();
                _newGroup = new();
                _groupScratch = new();
                _batchOp = new ulong[batchCapacity];
                _queueOp = 0;
            }

            public SharedRPCBatch this[int index] => _slots[index];

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool Matches(int index, SharedRPCBatch group, int revision, int count) =>
                index >= 0 && index < _slots.Count && _slots[index] == group &&
                group.modCount == revision && group.members.Count == count;

            public bool hasPending
            {
                get
                {
                    for (int i = 0; i < _slots.Count; i++)
                    {
                        if (_slots[i] != null && _slots[i].batchCount > 0)
                            return true;
                    }

                    return false;
                }
            }

            public void Resize(int batchCapacity) => Array.Resize(ref _batchOp, batchCapacity);

            public void DisposeBuffers()
            {
                while (_free.Count > 0)
                    _free.Pop().data?.Dispose();
            }

            public bool Flush(RPCBatch owner, Channel? only = null)
            {
                uint version = owner._clearVersion;
                for (int g = 0; g < _slots.Count; g++)
                {
                    var group = _slots[g];
                    if (group == null || (only.HasValue && group.channel != only.Value))
                        continue;

                    owner.SendGroup(group);
                    // A synchronous transport can stop the role during Send. Clear has
                    // already recycled the group and may have reused this slot.
                    if (version != owner._clearVersion)
                        return false;
                    Release(owner._batches, g);
                }

                if (!only.HasValue)
                    _slots.Clear();
                return true;
            }

            public void Clear(PendingBatchedData[] batches)
            {
                for (int g = 0; g < _slots.Count; g++)
                {
                    if (_slots[g] != null)
                        Release(batches, g);
                }

                _slots.Clear();
            }

            // Channel compaction only moves the batch slots. Recipient identities stay put.
            public void RemapMember(int groupPlusOne, int previous, int current)
            {
                var group = _slots[groupPlusOne - 1];
                if (group == null)
                    return;

                for (int m = 0; m < group.members.Count; m++)
                {
                    if (group.members[m] != previous)
                        continue;
                    group.members[m] = current;
                    break;
                }
            }

            private void Recycle(int groupIndex, SharedRPCBatch group)
            {
                group.ResetContent();
                _slots[groupIndex] = null;
                _free.Push(group);
            }

            // Detaches every member (their own batches stay empty) and recycles the group.
            private void Release(PendingBatchedData[] batches, int groupIndex)
            {
                var group = _slots[groupIndex];
                for (int m = 0; m < group.members.Count; m++)
                    batches[group.members[m]].groupPlusOne = 0;

                group.members.Clear();
                group.modCount++;
                Recycle(groupIndex, group);
            }

            // Gives one member its own copy of the group content, then leaves the group.
            public void Detach(PendingBatchedData[] batches, int batchIdx)
            {
                ref var batch = ref batches[batchIdx];
                int groupIndex = batch.groupPlusOne - 1;
                var group = _slots[groupIndex];

                batch.groupPlusOne = 0;
                batch.batchedData ??= BitPackerPool.Get();
                batch.batchedData.ResetPositionAndMode(false);
                if (group.data.positionInBits > 0)
                    batch.batchedData.WriteBitsWithoutConsumingItUnchecked(group.data, group.data.positionInBits);
                batch.batchCount = group.batchCount;
                batch.lastHeader = group.lastHeader;
                batch.lastDataLen = group.lastDataLen;
                batch.stateVersion = group.stateVersion;

                group.members.Remove(batchIdx);
                group.modCount++;
                if (group.members.Count == 1)
                    Detach(batches, group.members[0]);
                else if (group.members.Count == 0)
                    Recycle(groupIndex, group);
            }

            private SharedRPCBatch CreateGroup(PendingBatchedData[] batches, Channel channel, int mtu)
            {
                var group = _free.Count > 0 ? _free.Pop() : new SharedRPCBatch();
                group.data ??= BitPackerPool.Get();
                group.ResetContent();
                group.channel = channel;
                group.cachedMTU = mtu;
                group.hitOp = 0;
                group.appendOp = 0;
                group.splitOp = 0;

                int index = _slots.Count;
                _slots.Add(group);
                group.modCount++;
                for (int i = 0; i < _newGroup.Count; i++)
                {
                    group.members.Add(_newGroup[i]);
                    batches[_newGroup[i]].groupPlusOne = index + 1;
                }

                return group;
            }

            private ulong CountHits(PendingBatchedData[] batches, List<int> targets)
            {
                ulong op = ++_queueOp;

                for (int i = 0; i < targets.Count; i++)
                {
                    _batchOp[targets[i]] = op;
                    int g = batches[targets[i]].groupPlusOne - 1;
                    if (g < 0)
                        continue;

                    var group = _slots[g];
                    if (group.hitOp != op)
                    {
                        group.hitOp = op;
                        group.hits = 0;
                    }

                    group.hits++;
                }
                return op;
            }

            private void DetachSkipped(PendingBatchedData[] batches, int groupIndex, SharedRPCBatch group, ulong op)
            {
                group.splitOp = op;
                _groupScratch.Clear();
                for (int m = 0; m < group.members.Count; m++)
                {
                    if (_batchOp[group.members[m]] != op)
                        _groupScratch.Add(group.members[m]);
                }

                for (int m = 0; m < _groupScratch.Count; m++)
                {
                    if (batches[_groupScratch[m]].groupPlusOne == groupIndex + 1)
                        Detach(batches, _groupScratch[m]);
                }
            }

            // Whole groups get the entry once. Empty batches form a new group.
            // Read owner._batches again after sending in case a callback grew the array.
            public void Queue(RPCBatch owner, List<int> targets, in UnionRPCHeader header, in BitData content,
                Size contentLen, Channel channel, ulong stateVersion, MTUBehaviour mtuOverride)
            {
                ulong op = CountHits(owner._batches, targets);
                _newGroup.Clear();
                int newGroupMtu = 0;

                for (int i = 0; i < targets.Count; i++)
                {
                    int idx = targets[i];
                    int g = owner._batches[idx].groupPlusOne - 1;

                    if (g >= 0)
                    {
                        var group = _slots[g];

                        // Mostly targeted (an observers RPC that skips its owner, say): the members it
                        // skips take their own copy and the group keeps the shared buffer.
                        if (group.hits < group.members.Count && group.hits * 2 >= group.members.Count &&
                            group.splitOp != op)
                        {
                            DetachSkipped(owner._batches, g, group, op);

                            // A split of two leaves a single member, which dissolves the group.
                            if (owner._batches[idx].groupPlusOne != g + 1)
                            {
                                owner.QueueCached(owner._batches[idx].key.playerId, header, content, contentLen, channel,
                                    stateVersion, mtuOverride);
                                continue;
                            }
                        }

                        if (group.hits == group.members.Count)
                        {
                            if (group.appendOp == op)
                                continue;

                            group.appendOp = op;
                            if (owner.TryAppendToGroup(group, header, content, contentLen, stateVersion))
                                continue;

                            // The previous packet has been flushed. Let this loop visit each
                            // recipient once, including those still ahead of the current index.
                            Release(owner._batches, g);
                        }
                        else
                            Detach(owner._batches, idx);
                    }

                    ref var batch = ref owner._batches[idx];
                    // Reliable streams can share the smallest packet budget even while peers
                    // discover different path MTUs. A single oversized entry still falls
                    // back to each member's own MTU. Keep unreliable packet boundaries intact.
                    if (batch.batchCount == 0 && (_newGroup.Count == 0 || batch.cachedMTU == newGroupMtu ||
                                                  !IsUnreliable(channel)))
                    {
                        newGroupMtu = _newGroup.Count == 0 ? batch.cachedMTU : Math.Min(newGroupMtu, batch.cachedMTU);
                        _newGroup.Add(idx);
                        continue;
                    }

                    owner.QueueCached(batch.key.playerId, header, content, contentLen, channel, stateVersion, mtuOverride);
                }

                if (_newGroup.Count >= 2)
                {
                    var group = CreateGroup(owner._batches, channel, newGroupMtu);
                    group.appendOp = op;
                    if (owner.TryAppendToGroup(group, header, content, contentLen, stateVersion))
                        return;

                    int groupIndex = owner._batches[_newGroup[0]].groupPlusOne - 1;
                    Release(owner._batches, groupIndex);
                }

                for (int i = 0; i < _newGroup.Count; i++)
                {
                    ref var batch = ref owner._batches[_newGroup[i]];
                    owner.QueueCached(batch.key.playerId, header, content, contentLen, channel, stateVersion, mtuOverride);
                }
            }
        }
    }
}
