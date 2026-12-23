using PurrNet.Packing;
using PurrNet.Transports;
using System;
using System.Collections.Generic;

namespace PurrNet.Modules
{
    public delegate void BroadcastDelegate<in T>(Connection conn, T data, bool asServer);

    // Each dispatch sees its original prefix. Appending is safe, but removing
    // callbacks must leave that prefix intact for all active dispatches.
    [DontPack]
    internal sealed class BroadcastCallbacks<T>
    {
        private List<T> _items = new();
        private int _readers;

        public int Count => _items.Count;
        public T this[int index] => _items[index];
        public void Add(T callback) => _items.Add(callback);

        private List<T> ForRemoval()
        {
            if (_readers != 0)
                _items = new List<T>(_items);
            return _items;
        }

        public void RemoveAt(int index) => ForRemoval().RemoveAt(index);
        public void RemoveAll(Predicate<T> match) => ForRemoval().RemoveAll(match);

        // Callers read up to the initial Count and release in finally.
        public List<T> BeginDispatch()
        {
            _readers++;
            return _items;
        }

        public void EndDispatch() => _readers--;
    }

    internal readonly partial struct BroadcastCallback<T> : IBroadcastCallback
    {
        readonly BroadcastDelegate<T> callback;

        public BroadcastCallback(BroadcastDelegate<T> callback)
        {
            this.callback = callback;
        }

        public bool IsSame(object callbackToCmp)
        {
            return callbackToCmp is BroadcastDelegate<T> action && action == callback;
        }

        public void TriggerCallback(Connection conn, BitPacker data, bool asServer)
        {
            var result = default(T);
            Packer<T>.Read(data, ref result);
            RecordReceived(conn, in result);
            callback?.Invoke(conn, result, asServer);
        }

        partial void RecordReceived(Connection conn, in T data);

        public void Subscribe(BroadcastModule module)
        {
            module.Subscribe(callback);
        }
    }
}
