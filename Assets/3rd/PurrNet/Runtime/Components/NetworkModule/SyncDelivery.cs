using System.Collections.Generic;
using PurrNet.Packing;
using UnityEngine;

namespace PurrNet
{
    internal interface ISyncSender<T> : ITickListener
    {
        bool ownerAuth { get; }
        float sendIntervalInSeconds { get; }
        void SendChange(T change);
        void SendSnapshot(PlayerID player);
    }

    // A joining observer must not see any delta already represented by its snapshot.
    // RPC dispatch can itself add an observer, mutate the collection or recycle its module.
    [DontPack, PackerDependencies]
    internal sealed class SyncDelivery<T>
    {
        private readonly List<T> _changes;
        private int _next;
        private Queue<PlayerID> _snapshots;
        private ModuleTickSubscription _ticks;
        private int _generation;
        private bool _flushing;
        private bool _resend;

        internal readonly ObserverSnapshots waiting = new();
        internal bool hasChanges => _changes.Count != 0;
        internal float lastSendTime;

        internal SyncDelivery(List<T> changes = null) => _changes = changes ?? new List<T>();

        internal void Enqueue<TModule>(TModule module, T change, bool immediate = false)
            where TModule : NetworkModule, ISyncSender<T>
        {
            _changes.Add(change);
            if (immediate)
                Flush(module);
            else if (module.isSpawned && !_flushing)
                _ticks.Subscribe(module);
        }

        internal void Schedule<TModule>(TModule module) where TModule : NetworkModule, ISyncSender<T>
        {
            if (hasChanges || _resend || _snapshots is { Count: > 0 })
                _ticks.Subscribe(module);
            else
                _ticks.Unsubscribe(module);
        }

        internal void Cancel(ITickListener module)
        {
            ++_generation;
            _flushing = _resend = false;
            _next = 0;
            _changes.Clear();
            while (_snapshots is { Count: > 0 })
                waiting.Remove(_snapshots.Dequeue());
            _ticks.Unsubscribe(module);
        }

        internal void CatchUp<TModule>(TModule module, PlayerID player, bool skip = false, bool resend = false)
            where TModule : NetworkModule, ISyncSender<T>
        {
            if (skip || (module.ownerOnly && module.owner != player))
            {
                waiting.Remove(player);
                return;
            }

            waiting.Add(player);
            (_snapshots ??= new Queue<PlayerID>()).Enqueue(player);
            Flush(module, resend, module.IsController(module.ownerAuth));
        }

        internal bool Due<TModule>(TModule module) where TModule : NetworkModule, ISyncSender<T>
        {
            if (_flushing) return false;
            if (!module.isSpawned || !module.IsController(module.ownerAuth) || (!module.isServer && !module.isClient))
            {
                Cancel(module);
                return false;
            }

            return module.parent.isFullySpawned && Time.time - lastSendTime >= module.sendIntervalInSeconds;
        }

        internal void Flush<TModule>(TModule module, bool resend = false, bool controller = true)
            where TModule : NetworkModule, ISyncSender<T>
        {
            if (_flushing) return;
            _flushing = true;
            int generation = _generation;
            try
            {
                while (generation == _generation)
                {
                    if (controller && hasChanges)
                    {
                        var change = _changes[_next++];
                        if (_next == _changes.Count)
                        {
                            _next = 0;
                            _changes.Clear();
                        }
                        module.SendChange(change);
                        if (generation != _generation) break;
                        lastSendTime = Time.time;
                        _resend = resend;
                        continue;
                    }
                    if (_snapshots == null || _snapshots.Count == 0) break;
                    var player = _snapshots.Peek();
                    try
                    {
                        if (waiting.HasAdmissionSnapshot(player))
                            module.SendSnapshot(player);
                    }
                    finally
                    {
                        if (generation == _generation)
                            waiting.Remove(_snapshots.Dequeue());
                    }
                }
            }
            finally
            {
                if (generation == _generation)
                {
                    _flushing = false;
                    Schedule(module);
                }
            }
        }

        internal bool TakeResend(ITickListener module)
        {
            if (!_resend || hasChanges) return false;
            _resend = false;
            _ticks.Unsubscribe(module);
            return true;
        }
    }
}
