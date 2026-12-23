using System;
using System.Collections.Generic;
using PurrNet.Transports;
using UnityEngine;

namespace PurrNet
{
    public sealed partial class NetworkManager
    {
        // Registrations outlive the modules. Reconnect replays the same callbacks on a new broadcaster.
        private sealed class NetworkSubscriptions
        {
            private readonly List<RegisterEventsDelegate> _onStart = new();
            private readonly List<RegisterEventsDelegate> _onStop = new();
            private readonly Dictionary<Type, IBroadcastHandlers> _server = new();
            private readonly Dictionary<Type, IBroadcastHandlers> _client = new();
            private bool _serverRegistered;
            private bool _clientRegistered;
            private bool _started;

            public void Register(NetworkManager manager, RegisterEventsDelegate subscribe, RegisterEventsDelegate unsubscribe)
            {
                if (subscribe != null)
                {
                    // Snapshot both roles before the first callback can stop the other one.
                    bool server = manager.serverState == ConnectionState.Connected;
                    bool client = manager.clientState == ConnectionState.Connected;
                    _onStart.Add(subscribe);
                    if (server) subscribe(manager, true);
                    if (client) subscribe(manager, false);
                }

                if (unsubscribe != null)
                    _onStop.Add(unsubscribe);
            }

            public void Unregister(RegisterEventsDelegate subscribe, RegisterEventsDelegate unsubscribe)
            {
                if (subscribe != null) _onStart.Remove(subscribe);
                if (unsubscribe != null) _onStop.Remove(unsubscribe);
            }

            public void Start(NetworkManager manager, bool asServer)
            {
                if (asServer) _serverRegistered = true;
                else _clientRegistered = true;

                if (!_started)
                {
                    _started = true;
                    manager.onNetworkStartedSimple?.Invoke(manager);
                }

                manager.onNetworkStarted?.Invoke(manager, asServer);
                Dispatch(_onStart, manager, asServer);
            }

            public void Stop(NetworkManager manager, bool asServer)
            {
                bool registered = asServer ? _serverRegistered : _clientRegistered;
                if (!registered) return;

                if (asServer) _serverRegistered = false;
                else _clientRegistered = false;
                NotifyShutdown(manager, asServer);
            }

            // Module cleanup also sends this notification, independently of the transport's Stop call.
            // Only the simple event is shared by both roles.
            public void NotifyShutdown(NetworkManager manager, bool asServer)
            {
                if (_started)
                {
                    _started = false;
                    manager.onNetworkShutdownSimple?.Invoke(manager);
                }

                manager.onNetworkShutdown?.Invoke(manager, asServer);
                Dispatch(_onStop, manager, asServer);
            }

            private static void Dispatch(List<RegisterEventsDelegate> callbacks, NetworkManager manager, bool asServer)
            {
                // Registration changes made by a callback take effect during this same dispatch.
                for (var i = 0; i < callbacks.Count; i++)
                {
                    try
                    {
                        callbacks[i](manager, asServer);
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                }
            }

            public void ClearBroadcasts(NetworkManager manager)
            {
                if (manager.TryGetModule(out PlayersBroadcaster server, true))
                    server.ClearManagerSubscriptions();
                if (manager.TryGetModule(out PlayersBroadcaster client, false))
                    client.ClearManagerSubscriptions();
                _server.Clear();
                _client.Clear();
            }

            public void Subscribe<T>(NetworkManager manager, PlayerBroadcastDelegate<T> callback, bool asServer) where T : new()
            {
                if (callback == null)
                    return;

                var handlers = asServer ? _server : _client;
                if (!handlers.TryGetValue(typeof(T), out var group))
                {
                    group = new BroadcastHandlers<T>();
                    handlers.Add(typeof(T), group);
                }

                if (!((BroadcastHandlers<T>)group).TryAdd(callback))
                    return;

                if (manager.TryGetModule(out PlayersBroadcaster broadcaster, asServer))
                    broadcaster.Subscribe(callback, fromManager: true);
            }

            public void Unsubscribe<T>(NetworkManager manager, PlayerBroadcastDelegate<T> callback, bool asServer) where T : new()
            {
                var handlers = asServer ? _server : _client;
                if (!handlers.TryGetValue(typeof(T), out var group) || !((BroadcastHandlers<T>)group).Remove(callback))
                    return;

                if (manager.TryGetModule(out PlayersBroadcaster broadcaster, asServer))
                    broadcaster.Unsubscribe(callback, fromManager: true);
            }

            public void Replay(NetworkManager manager, bool asServer)
            {
                if (!manager.TryGetModule(out PlayersBroadcaster broadcaster, asServer))
                    return;

                var handlers = asServer ? _server : _client;
                foreach (var group in handlers.Values)
                    group.Subscribe(broadcaster);
            }

            public void Promote(NetworkManager manager)
            {
                // The new server inherits the client's broadcaster, including client-only handlers.
                if (manager.TryGetModule(out PlayersBroadcaster broadcaster, true))
                    broadcaster.ClearManagerSubscriptions();

                Replay(manager, true);
            }

            // Store one typed callback list per message type, avoiding a wrapper for each subscription.
            private interface IBroadcastHandlers
            {
                void Subscribe(PlayersBroadcaster broadcaster);
            }

            private sealed class BroadcastHandlers<T> : IBroadcastHandlers where T : new()
            {
                private readonly List<PlayerBroadcastDelegate<T>> _callbacks = new();

                public bool TryAdd(PlayerBroadcastDelegate<T> callback)
                {
                    if (_callbacks.Contains(callback))
                        return false;
                    _callbacks.Add(callback);
                    return true;
                }

                public bool Remove(PlayerBroadcastDelegate<T> callback) => _callbacks.Remove(callback);

                public void Subscribe(PlayersBroadcaster broadcaster)
                {
                    foreach (var callback in _callbacks)
                        broadcaster.Subscribe(callback, fromManager: true);
                }
            }
        }
    }
}
