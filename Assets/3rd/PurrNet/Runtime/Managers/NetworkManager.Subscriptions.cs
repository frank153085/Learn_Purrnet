using System;
using System.Collections.Generic;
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
            private int _dispatchDepth;
            private readonly HashSet<(RegisterEventsDelegate callback, bool asServer)> _starting = new();

            public void Register(NetworkManager manager, RegisterEventsDelegate subscribe, RegisterEventsDelegate unsubscribe)
            {
                // A live subscribe callback may immediately unregister its pair.
                if (unsubscribe != null)
                    _onStop.Add(unsubscribe);

                if (subscribe != null)
                {
                    _onStart.Add(subscribe);
                    if (_serverRegistered) InvokeStart(subscribe, manager, true);
                    if (_clientRegistered && _onStart.Contains(subscribe)) InvokeStart(subscribe, manager, false);
                }
            }

            private void InvokeStart(RegisterEventsDelegate callback, NetworkManager manager, bool asServer)
            {
                // Re-registering from inside this callback only affects future starts.
                var key = (callback, asServer);
                if (!_starting.Add(key)) return;
                try { callback(manager, asServer); }
                finally { _starting.Remove(key); }
            }

            public void Unregister(RegisterEventsDelegate subscribe, RegisterEventsDelegate unsubscribe)
            {
                if (subscribe != null) Remove(_onStart, subscribe);
                if (unsubscribe != null) Remove(_onStop, unsubscribe);
            }

            private void Remove(List<RegisterEventsDelegate> callbacks, RegisterEventsDelegate callback)
            {
                int index = callbacks.IndexOf(callback);
                if (index < 0) return;
                // Preserve every active iterator's indices, including a nested shutdown.
                if (_dispatchDepth == 0) callbacks.RemoveAt(index);
                else callbacks[index] = null;
            }

            public void Start(NetworkManager manager, bool asServer)
            {
                if (asServer ? _serverRegistered : _clientRegistered)
                    return;
                bool firstRole = !_serverRegistered && !_clientRegistered;
                if (asServer) _serverRegistered = true;
                else _clientRegistered = true;

                Dispatch(manager, asServer, true, firstRole);
            }

            public void Stop(NetworkManager manager, bool asServer)
            {
                bool registered = asServer ? _serverRegistered : _clientRegistered;
                if (!registered) return;

                if (asServer) _serverRegistered = false;
                else _clientRegistered = false;

                Dispatch(manager, asServer, false, !_serverRegistered && !_clientRegistered);
            }

            private void Dispatch(NetworkManager manager, bool asServer, bool starting, bool notifySimple)
            {
                var callbacks = starting ? _onStart : _onStop;
                int count = callbacks.Count;
                ++_dispatchDepth;
                try
                {
                    if (starting)
                    {
                        if (notifySimple) manager.onNetworkStartedSimple?.Invoke(manager);
                        manager.onNetworkStarted?.Invoke(manager, asServer);
                    }
                    else
                    {
                        if (notifySimple) manager.onNetworkShutdownSimple?.Invoke(manager);
                        manager.onNetworkShutdown?.Invoke(manager, asServer);
                    }

                    // Newly registered listeners already caught up in Register.
                    for (var i = 0; i < count; i++)
                    {
                        var callback = callbacks[i];
                        if (callback == null) continue;
                        try
                        {
                            if (starting) InvokeStart(callback, manager, asServer);
                            else callback(manager, asServer);
                        }
                        catch (Exception e) { Debug.LogException(e); }
                    }
                }
                finally
                {
                    if (--_dispatchDepth == 0)
                    {
                        _onStart.RemoveAll(static callback => callback == null);
                        _onStop.RemoveAll(static callback => callback == null);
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
