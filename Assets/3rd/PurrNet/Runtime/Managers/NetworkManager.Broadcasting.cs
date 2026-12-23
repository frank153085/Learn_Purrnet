using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Transports;

namespace PurrNet
{
    public delegate void RegisterEventsDelegate(NetworkManager manager, bool asServer);

    public interface IPurrEvents
    {
        void Subscribe(NetworkManager manager, bool asServer);

        void Unsubscribe(NetworkManager manager, bool asServer);
    }

    public delegate void OnSubscribeDelegate(NetworkManager manager, bool asServer);

    public delegate void OnSubscribeSimpleDelegate(NetworkManager manager);

    public sealed partial class NetworkManager
    {
        private readonly NetworkSubscriptions _subscriptions = new();

        /// <summary>
        /// Event called when the network is started.
        /// This should be used to subscribe to network events.
        /// This is called twice, once for the server and once for the client.
        /// </summary>
        public event OnSubscribeDelegate onNetworkStarted;

        /// <summary>
        /// Event called when the network is shutdown.
        /// This should be used to unsubscribe from network events.
        /// This is called twice, once for the server and once for the client.
        /// </summary>
        public event OnSubscribeDelegate onNetworkShutdown;

        /// <summary>
        /// Event called when the network is started.
        /// This should be used to subscribe to network events.
        /// This is called once even if the network is started as both server and client.
        /// </summary>
        public event OnSubscribeSimpleDelegate onNetworkStartedSimple;

        /// <summary>
        /// Event called when the network is shutdown.
        /// This should be used to unsubscribe from network events.
        /// This is called once even if the network is started as both server and client.
        /// </summary>
        public event OnSubscribeSimpleDelegate onNetworkShutdownSimple;

        /// <summary>
        /// Register events to be called when the manager is initialized.
        /// This ensures the modules are present and ready to be used.
        /// If the manager is already initialized the events will be called immediately.
        /// </summary>
        /// <param name="subscribe">Subscribe callback</param>
        /// <param name="unsubscribe">Unsubscribe callback</param>
        public void RegisterEvents(RegisterEventsDelegate subscribe, RegisterEventsDelegate unsubscribe)
            => _subscriptions.Register(this, subscribe, unsubscribe);

        /// <summary>
        /// Unregister events from the manager.
        /// </summary>
        /// <param name="subscribe">Subscribe callback</param>
        /// <param name="unsubscribe">Unsubscribe callback</param>
        public void UnregisterEvents(RegisterEventsDelegate subscribe, RegisterEventsDelegate unsubscribe)
            => _subscriptions.Unregister(subscribe, unsubscribe);

        /// <summary>
        /// Register events to be called when the manager is initialized.
        /// This ensures the modules are present and ready to be used.
        /// If the manager is already initialized the events will be called immediately.
        /// </summary>
        /// <param name="events">Events to register</param>
        public void RegisterEvents(IPurrEvents events)
        {
            RegisterEvents(events.Subscribe, events.Unsubscribe);
        }

        /// <summary>
        /// Unregister events from the manager.
        /// </summary>
        /// <param name="events">Events to unregister</param>
        public void UnregisterEvents(IPurrEvents events)
        {
            UnregisterEvents(events.Subscribe, events.Unsubscribe);
        }

        /// <summary>
        /// Subscribe to a broadcast once per message type, callback and role.
        /// Repeating a subscription preserves its original callback order.
        /// </summary>
        /// <param name="callback">The callback of the broadcast upon receiving data</param>
        /// <param name="asServer">Whether it's the server or client listening for data</param>
        /// <typeparam name="T">The data type to broadcast</typeparam>
        [UsedImplicitly]
        public void Subscribe<T>(PlayerBroadcastDelegate<T> callback, bool asServer) where T : new()
            => _subscriptions.Subscribe(this, callback, asServer);

        /// <summary>
        /// Subscribe to a broadcast on both roles. Existing subscriptions are kept in place.
        /// </summary>
        /// <param name="callback">The callback of the broadcast upon receiving data</param>
        /// <typeparam name="T">The data type to broadcast</typeparam>
        [UsedImplicitly]
        public void Subscribe<T>(PlayerBroadcastDelegate<T> callback) where T : new()
        {
            Subscribe(callback, true);
            Subscribe(callback, false);
        }

        /// <summary>
        /// Unsubscribe to a broadcast
        /// </summary>
        /// <param name="callback">The callback of the broadcast upon receiving data</param>
        /// <param name="asServer">Whether it's the server or client listening for data</param>
        /// <typeparam name="T">The data type to broadcast</typeparam>
        [UsedImplicitly]
        public void Unsubscribe<T>(PlayerBroadcastDelegate<T> callback, bool asServer) where T : new()
            => _subscriptions.Unsubscribe(this, callback, asServer);

        /// <summary>
        /// Unsubscribe from a broadcast
        /// </summary>
        /// <param name="callback">The callback of the broadcast upon receiving data</param>
        /// <typeparam name="T">The data type to broadcast</typeparam>
        [UsedImplicitly]
        public void Unsubscribe<T>(PlayerBroadcastDelegate<T> callback) where T : new()
        {
            Unsubscribe(callback, true);
            Unsubscribe(callback, false);
        }

        /// <summary>
        /// Send a broadcast to a given player
        /// </summary>
        /// <param name="player">player to send the broadcast to</param>
        /// <param name="data">Data to send with the broadcast</param>
        /// <param name="method">The channel to use for broadcasting</param>
        /// <typeparam name="T">The data type to send with the broadcast</typeparam>
        [UsedImplicitly]
        public void Send<T>(PlayerID player, T data, Channel method = Channel.ReliableOrdered)
        {
            var broadcaster = GetModule<PlayersBroadcaster>(true);
            broadcaster.Send(player, data, method);
        }


        /// <summary>
        /// Send a broadcast to a given set of players
        /// </summary>
        /// <param name="playersCollection">dataset of players to send the broadcast to</param>
        /// <param name="data">Data to send with the broadcast</param>
        /// <param name="method">The channel to use for broadcasting</param>
        /// <typeparam name="T">The data type to send with the broadcast</typeparam>
        [UsedImplicitly]
        public void Send<T>(IReadOnlyList<PlayerID> playersCollection, T data, Channel method = Channel.ReliableOrdered)
        {
            var broadcaster = GetModule<PlayersBroadcaster>(true);
            broadcaster.Send(playersCollection, data, method);
        }

        /// <summary>
        /// Send a broadcast to everyone within a given scene
        /// </summary>
        /// <param name="sceneId">Scene ID which you want to broadcast to</param>
        /// <param name="data">Data to send with the broadcast</param>
        /// <param name="method">The channel to use for broadcasting</param>
        /// <typeparam name="T">The data type to send with the broadcast</typeparam>
        [UsedImplicitly]
        public void SendToScene<T>(SceneID sceneId, T data, Channel method = Channel.ReliableOrdered)
        {
            var broadcaster = GetModule<PlayersBroadcaster>(true);
            var scenePlayers = GetModule<ScenePlayersModule>(true);

            if (scenePlayers.TryGetPlayersInScene(sceneId, out var playersInScene))
                broadcaster.Send(playersInScene, data, method);
        }

        // ReSharper disable Unity.PerformanceAnalysis
        /// <summary>
        /// Send a broadcast to the server
        /// </summary>
        /// <param name="data">Data to send with the broadcast</param>
        /// <param name="method">The channel to use for broadcasting</param>
        /// <typeparam name="T">The data type to send with the broadcast</typeparam>
        [UsedImplicitly]
        public void SendToServer<T>(T data, Channel method = Channel.ReliableOrdered)
        {
            var broadcaster = GetModule<PlayersBroadcaster>(false);
            broadcaster.SendToServer(data, method);
        }

        // ReSharper disable Unity.PerformanceAnalysis
        /// <summary>
        /// Send a broadcast to everyone listening. Only possible as the server
        /// </summary>
        /// <param name="data">Data to send with the broadcast</param>
        /// <param name="method">The channel to use for broadcasting</param>
        /// <typeparam name="T">The data type to send with the broadcast</typeparam>
        [UsedImplicitly]
        public void SendToAll<T>(T data, Channel method = Channel.ReliableOrdered)
        {
            if (!isServer)
            {
                PurrLogger.LogWarning($"Can't send broadcast to all as non-server.");
                return;
            }

            var broadcaster = GetModule<PlayersBroadcaster>(true);
            broadcaster.SendToAll(data, method);
        }
    }
}
