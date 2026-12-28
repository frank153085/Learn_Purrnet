using System.Collections.Generic;

namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
        // Wire order and stream slot order have different lifetimes. Inserting by ID must
        // never shift an existing slot, including during host promotion.
        [DontPack]
        private readonly struct TransformRegistry
        {
            private readonly NetworkTransformModule _module;
            private readonly List<NetworkTransform> _ordered;
            private readonly List<NetworkTransform> _byIndex;
            private readonly Stack<int> _freeIndices;

            public TransformRegistry(NetworkTransformModule module)
            {
                _module = module;
                _ordered = new();
                _byIndex = new();
                _freeIndices = new();
            }

            public int Count => _ordered.Count;
            public NetworkTransform this[int position] => _ordered[position];
            public int slotCount => _byIndex.Count;
            public NetworkTransform AtSlot(int index) => _byIndex[index];

            public void PromoteToServer()
            {
                for (int i = 0; i < _ordered.Count; i++)
                    _ordered[i].registration.PromoteToServer(_module);
            }

            public void ResetStreams()
            {
                for (int i = 0; i < _ordered.Count; i++)
                    _ordered[i].ResetUnreliableStream();
            }

            public void Register(NetworkTransform networkTransform)
            {
                InsertOrdered(networkTransform);

                int registeredIndex = networkTransform.registration.GetIndex(_module._asServer);
                if (registeredIndex < 0)
                {
                    int index;
                    if (_freeIndices.Count > 0)
                    {
                        index = _freeIndices.Pop();
                        _byIndex[index] = networkTransform;
                    }
                    else
                    {
                        index = _byIndex.Count;
                        _byIndex.Add(networkTransform);
                        foreach (var stream in _module._sendStreams.Values)
                            stream.slots.EnsureCapacity(_byIndex.Count);
                    }

                    networkTransform.registration.Register(_module, _module._asServer, index, networkTransform.id.Value);
                }
            }

            private void InsertOrdered(NetworkTransform networkTransform)
            {
                if (networkTransform.registration.GetIndex(_module._asServer) < 0 && networkTransform.id.HasValue)
                {
                    var id = networkTransform.id.Value;
                    int lo = 0, hi = _ordered.Count;
                    while (lo < hi)
                    {
                        int mid = (lo + hi) >> 1;
                        var midId = _ordered[mid].id;
                        if (midId != null && midId.Value > id)
                            hi = mid;
                        else
                            lo = mid + 1;
                    }

                    _ordered.Insert(lo, networkTransform);
                    return;
                }

                if (_ordered.Contains(networkTransform))
                    return;

                for (int i = 0; i < _ordered.Count; i++)
                {
                    var networkID = _ordered[i].id;
                    if (networkID != null && networkTransform.id != null &&
                        networkID.Value > networkTransform.id.Value)
                    {
                        _ordered.Insert(i, networkTransform);
                        return;
                    }
                }

                _ordered.Add(networkTransform);
            }

            // Keep the slot reserved until the module has removed all pending sends.
            public int BeginUnregister(NetworkTransform networkTransform)
            {
                _ordered.Remove(networkTransform);

                networkTransform.unreliableEncodeCache?.Dispose();
                networkTransform.unreliableEncodeCache = null;
                networkTransform.unreliableRecvHistory?.Clear();

                int index = networkTransform.registration.GetIndex(_module._asServer);
                return index >= 0 && index < _byIndex.Count && ReferenceEquals(_byIndex[index], networkTransform)
                    ? index
                    : -1;
            }

            public void FinishUnregister(NetworkTransform networkTransform, int index)
            {
                _byIndex[index] = null;
                _module._fanout.ForgetDemotion(index);
                _freeIndices.Push(index);
                networkTransform.registration.Unregister(_module, _module._asServer);
            }

            public bool TryGet(NetworkID nid, out NetworkTransform result)
            {
                int lo = 0;
                int hi = _ordered.Count - 1;

                while (lo <= hi)
                {
                    int mid = (lo + hi) >> 1;
                    var nt = _ordered[mid];
                    if (!nt || !nt.id.HasValue)
                    {
                        result = null;
                        return false;
                    }

                    var midNid = nt.id.Value;
                    if (midNid.Equals(nid))
                    {
                        result = nt;
                        return true;
                    }

                    if (midNid < nid)
                        lo = mid + 1;
                    else
                        hi = mid - 1;
                }

                result = null;
                return false;
            }
        }
    }
}
