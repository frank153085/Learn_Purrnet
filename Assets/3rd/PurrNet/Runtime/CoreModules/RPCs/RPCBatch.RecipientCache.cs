using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Transports;

namespace PurrNet.Modules
{
    public sealed partial class RPCBatch
    {
        // A cached recipient list is only valid while both the group slot and its
        // membership revision still match. The caller can mutate a list in place.
        private struct RecipientCache
        {
            private PlayerID[] _targets;
            private int _count;
            private Channel _channel;
            private SharedRPCBatch _group;
            private int _index;
            private int _revision;

            public static RecipientCache Create() => new RecipientCache { _targets = new PlayerID[16], _index = -1 };

            public void Invalidate() => _group = null;

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public SharedRPCBatch Find(IReadOnlyList<PlayerID> targets, Channel channel, List<SharedRPCBatch> groups)
            {
                var group = _group;
                if (group == null || channel != _channel || targets.Count != _count ||
                    _index < 0 || _index >= groups.Count || groups[_index] != group ||
                    group.modCount != _revision || group.members.Count != _count)
                    return null;

                return Matches(targets) ? group : null;
            }

            private bool Matches(IReadOnlyList<PlayerID> targets)
            {
                // NetworkIdentity observers are lists. Avoid an interface call per observer on
                // every RPC, but still compare all IDs: the list can change in place.
                if (targets is List<PlayerID> observers)
                {
                    for (int i = 0; i < _count; i++)
                        if (observers[i] != _targets[i])
                            return false;
                }
                else
                {
                    for (int i = 0; i < _count; i++)
                        if (targets[i] != _targets[i])
                            return false;
                }

                return true;
            }

            public void Remember(RPCBatch owner, IReadOnlyList<PlayerID> targets, Channel channel)
            {
                _group = null;
                if (targets.Count < 3)
                    return;

                int first = owner.GetBatchIndex(targets[0], channel);
                int groupPlusOne = owner._batches[first].groupPlusOne;
                if (groupPlusOne == 0)
                    return;

                var group = owner._groups[groupPlusOne - 1];
                if (group.members.Count != targets.Count)
                    return;

                for (int i = 1; i < targets.Count; i++)
                {
                    if (owner._batches[owner.GetBatchIndex(targets[i], channel)].groupPlusOne != groupPlusOne)
                        return;
                }

                if (_targets.Length < targets.Count)
                    _targets = new PlayerID[Math.Max(targets.Count, _targets.Length * 2)];
                for (int i = 0; i < targets.Count; i++)
                    _targets[i] = targets[i];

                _count = targets.Count;
                _channel = channel;
                _group = group;
                _index = groupPlusOne - 1;
                _revision = group.modCount;
            }
        }
    }
}
