using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Modules;
using PurrNet.Transports;
using PurrNet.Utils;

namespace PurrNet
{
    public partial class RawNetManager
    {
        [DontPack]
        private struct RoleBindings
        {
            public ModulesCollection modules;
            public TickManager ticks { get; private set; }
            public BroadcastModule broadcast { get; private set; }
            public bool isTicking { get; private set; }

            private bool _isCleaning;
            private Dictionary<uint, List<IBroadcastCallback>> _subscriptions;

            // Subscriptions can arrive before Awake creates the role's module collection.
            public static RoleBindings Create() => new RoleBindings { _subscriptions = new() };

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public readonly ConnectionState GetConnectionState(ConnectionState state) =>
                state == ConnectionState.Disconnected && _isCleaning ? ConnectionState.Disconnecting : state;

            public void Register()
            {
                isTicking = false;
                modules.RegisterModules();
            }

            public void Bind(RawNetManager manager, in ModulesCollection target, bool asServer)
            {
                var broadcaster = new BroadcastModule(manager, asServer);
                var next = new TickManager(manager._tickRate, manager, broadcaster, asServer);
                if (asServer)
                    BindTicks(next, manager.OnServerPreTick, manager.OnServerTick, manager.OnServerPostTick);
                else
                    BindTicks(next, manager.OnClientPreTick, manager.OnClientTick, manager.OnClientPostTick);

                broadcast = broadcaster;
                target.AddModule(next);
                target.AddModule(broadcaster);

                if (!modules.TryGetModule(out BroadcastModule active))
                    return;

                foreach (var callbacks in _subscriptions.Values)
                {
                    for (int i = 0; i < callbacks.Count; i++)
                        callbacks[i].Subscribe(active);
                }
            }

            private void BindTicks(TickManager next, Action preTick, Action tick, Action postTick)
            {
                if (ticks != null)
                {
                    ticks.onPreTick -= preTick;
                    ticks.onTick -= tick;
                    ticks.onPostTick -= postTick;
                }

                ticks = next;
                isTicking = true;
                next.onPreTick += preTick;
                next.onTick += tick;
                next.onPostTick += postTick;
            }

            public void Subscribe<T>(BroadcastDelegate<T> callback)
            {
                var type = Hasher.GetStableHashU32<T>();
                if (!_subscriptions.TryGetValue(type, out var callbacks))
                {
                    callbacks = new List<IBroadcastCallback>();
                    _subscriptions[type] = callbacks;
                }

                // Raw subscriptions preserve duplicate callbacks and their insertion order.
                callbacks.Add(new BroadcastCallback<T>(callback));
                if (modules.TryGetModule(out BroadcastModule active))
                    active.Subscribe(callback);
            }

            public void Unsubscribe<T>(BroadcastDelegate<T> callback)
            {
                if (_subscriptions.TryGetValue(Hasher.GetStableHashU32<T>(), out var callbacks))
                {
                    for (int i = 0; i < callbacks.Count; i++)
                    {
                        if (!callbacks[i].IsSame(callback))
                            continue;
                        callbacks.RemoveAt(i);
                        break;
                    }
                }

                if (modules.TryGetModule(out BroadcastModule active))
                    active.Unsubscribe(callback);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void FinishCleanup()
            {
                if (!_isCleaning || !modules.Cleanup())
                    return;

                isTicking = false;
                modules.UnregisterModules();
                _isCleaning = false;
            }
        }
    }
}
