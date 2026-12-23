using System;
using System.Collections;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine;

namespace PurrNet
{
    [AddComponentMenu("PurrNet/Raw Net Manager")]
    public partial class RawNetManager : MonoBehaviour, IRegisterModules, INetworkManager
    {
        [Header("Auto Start Settings")]
        [Tooltip("The flags to determine when the server should automatically start.")]
        [SerializeField]
        private StartFlags _startServerFlags = StartFlags.ServerBuild | StartFlags.Editor;

        [Tooltip("The flags to determine when the client should automatically start.")]
        [SerializeField]
        private StartFlags _startClientFlags = StartFlags.ClientBuild | StartFlags.Editor | StartFlags.Clone;

        [Header("Network Settings")]
        [SerializeField] private GenericTransport _transport;

        [Tooltip("Number of target ticks per second.")]
        [Range(1, 128)]
        [SerializeField, PurrLock]
        private int _tickRate = 20;

        [Tooltip("What to do when a packet exceeds the MTU on an unreliable channel.")]
        [SerializeField]
        private MTUExceededBehaviour _mtuExceededBehaviour = MTUExceededBehaviour.Fragment;

        [NonSerialized] private RoleBindings _server = RoleBindings.Create();
        [NonSerialized] private RoleBindings _client = RoleBindings.Create();

        private ref RoleBindings Role(bool asServer) => ref (asServer ? ref _server : ref _client);

        /// <summary>
        /// The start flags of the server.
        /// This is used to determine when the server should automatically start.
        /// </summary>
        public StartFlags startServerFlags
        {
            get => _startServerFlags;
            set => _startServerFlags = value;
        }

        /// <summary>
        /// The start flags of the client.
        /// This is used to determine when the client should automatically start.
        /// </summary>
        public StartFlags startClientFlags
        {
            get => _startClientFlags;
            set => _startClientFlags = value;
        }

        /// <summary>
        /// Whether the server should automatically start.
        /// </summary>
        public bool shouldAutoStartServer => _transport && NetworkManager.ShouldStart(_startServerFlags);

        /// <summary>
        /// Whether the client should automatically start.
        /// </summary>
        public bool shouldAutoStartClient => _transport && NetworkManager.ShouldStart(_startClientFlags);

        private ITransport _transportLayer;

        public ITransport rawTransport
        {
            get
            {
                EnsureTransportLayer();
                return _transportLayer;
            }
        }

        private void EnsureTransportLayer()
        {
            if (_transportLayer == null && _transport)
            {
                _transportLayer = _transport.transport;
                if (_transportLayer == null)
                    throw new InvalidOperationException(PurrLogger.FormatMessage("Transport is not set (null)."));
            }
        }

        /// <summary>
        /// What to do when a packet exceeds the MTU on an unreliable channel.
        /// </summary>
        public MTUExceededBehaviour mtuExceededBehaviour
        {
            get => _mtuExceededBehaviour;
            set => _mtuExceededBehaviour = value;
        }

        /// <summary>
        /// The state of the server connection.
        /// This is based on the transport listener state.
        /// </summary>
        public ConnectionState serverState => _server.GetConnectionState(
            _transportLayer == null ? ConnectionState.Disconnected : _transportLayer.listenerState);

        /// <summary>
        /// The state of the client connection.
        /// This is based on the transport client state.
        /// </summary>
        public ConnectionState clientState => _client.GetConnectionState(
            _transportLayer == null ? ConnectionState.Disconnected : _transportLayer.clientState);

        public bool isOffline => !isServer && !isClient;
        public bool isServer => _transportLayer != null && _transportLayer.listenerState == ConnectionState.Connected;
        public bool isClient => _transportLayer != null && _transportLayer.clientState == ConnectionState.Connected;
        public NetworkRules networkRules => null;
        public TickManager tickModule => _server.ticks ?? _client.ticks;

        /// <summary>
        /// This event is triggered before the tick.
        /// It may be triggered multiple times if you are both a server and a client.
        /// The parameter is true if the network manager is a server.
        /// </summary>
        public event OnTickDelegate onPreTick;

        /// <summary>
        /// This event is triggered on tick.
        /// It may be triggered multiple times if you are both a server and a client.
        /// The parameter is true if the network manager is a server.
        /// </summary>
        public event OnTickDelegate onTick;

        /// <summary>
        /// This event is triggered after the tick.
        /// It may be triggered multiple times if you are both a server and a client.
        /// The parameter is true if the network manager is a server.
        /// </summary>
        public event OnTickDelegate onPostTick;

        /// <summary>
        /// The players broadcaster of the network manager.
        /// Defaults to the server players broadcaster if the server is active.
        /// Otherwise it defaults to the client players broadcaster.
        /// </summary>
        public BroadcastModule broadcastModule => _server.broadcast ?? _client.broadcast;

        private void Awake()
        {
            _server.modules = new ModulesCollection(this, true);
            _client.modules = new ModulesCollection(this, false);
            EnsureTransportLayer();
        }

        private void OnDestroy()
        {
            _transportLayer = null;
        }

        private void Start()
        {
            if (shouldAutoStartServer)
            {
#if !UNITY_EDITOR
                PurrLogger.Log("Auto-Starting server...");
#endif
                if (ApplicationContext.isServerBuild)
                {
                    QualitySettings.vSyncCount = 0;
                    Application.targetFrameRate = _tickRate;
                }
                StartServer();
            }

            if (shouldAutoStartClient)
            {
#if !UNITY_EDITOR
                PurrLogger.Log("Auto-Starting client...");
#endif
                StartClient();
            }
        }

        public void Subscribe<T>(BroadcastDelegate<T> callback) where T : new()
        {
            Subscribe(callback, true);
            Subscribe(callback, false);
        }

        public void Subscribe<T>(BroadcastDelegate<T> callback, bool asServer) =>
            Role(asServer).Subscribe(callback);

        public void Unsubscribe<T>(BroadcastDelegate<T> callback)
        {
            Unsubscribe(callback, true);
            Unsubscribe(callback, false);
        }

        public void Unsubscribe<T>(BroadcastDelegate<T> callback, bool asServer) =>
            Role(asServer).Unsubscribe(callback);

        /// <summary>
        /// Starts the server.
        /// This will start the transport server.
        /// </summary>
        public void StartServer()
        {
            if (!_transport)
                PurrLogger.Throw<InvalidOperationException>("Transport is not set (null).");
            _transport.StartServer(this);
        }

        private Coroutine _clientCoroutine;

        /// <summary>
        /// Starts the client.
        /// This will start the transport client.
        /// </summary>
        public void StartClient()
        {
            if (!_transport)
                PurrLogger.Throw<InvalidOperationException>("Transport is not set (null).");

            if (_clientCoroutine != null)
            {
                StopCoroutine(_clientCoroutine);
                _clientCoroutine = null;
            }

            _clientCoroutine = StartCoroutine(StartClientCoroutine());
        }

        IEnumerator StartClientCoroutine()
        {
            while (serverState is ConnectionState.Disconnecting or ConnectionState.Connecting)
                yield return null;

            _transport.StartClient(this);
        }

        /// <summary>
        /// Starts as both a server and a client.
        /// isServer and isClient will both be true after connection is established.
        /// </summary>
        public void StartHost()
        {
            StartServer();
            StartClient();
        }

        /// <summary>
        /// Stops the server.
        /// This will stop the transport server.
        /// </summary>
        public void StopServer()
        {
            _transport.StopServer(this);
        }

        /// <summary>
        /// Stops the client.
        /// This will stop the transport client.
        /// </summary>
        public void StopClient()
        {
            if (_clientCoroutine != null)
            {
                StopCoroutine(_clientCoroutine);
                _clientCoroutine = null;
            }

            _transport.StopClient(this);
        }

        public void InternalRegisterClientModules() => _client.Register();

        public void InternalRegisterServerModules() => _server.Register();

        // Raw transport stops retain both bindings. The next registration replaces the modules.
        public void InternalUnregisterClientModules()
        {
        }

        public void InternalUnregisterServerModules()
        {

        }

        /// <summary>
        /// Tries to get the module of the given type.
        /// </summary>
        /// <param name="module">The module if found, otherwise the default value of the type.</param>
        /// <param name="asServer">Whether to get the server module or the client module.</param>
        public bool TryGetModule<T>(out T module, bool asServer) where T : INetworkModule
        {
            return Role(asServer).modules.TryGetModule(out module);
        }

        public bool HasModule<T>(bool asServer) where T : INetworkModule
        {
            return TryGetModule<T>(out _, asServer);
        }

        private void Update()
        {
            _server.modules.TriggerOnUpdate();
            _client.modules.TriggerOnUpdate();

            if (_sendFlushRequested)
            {
                _sendFlushRequested = false;
                SendMessagesNow();
            }

            // No Update-phase transport poll here: RawNetManager has no receive deferral
            // layer, so polling per frame would dispatch transport events outside the tick.
        }

        public void RegisterModules(ModulesCollection modules, bool asServer)
        {
            Role(asServer).Bind(this, in modules, asServer);
        }

        public bool isPromotingToServer => false;

        public bool isTranferingToNewServer => false;

        public ITransport currentTransport => _transport ? _transport.transport : null;

        private double _lastSendTime;

        private void SendMessagesNow()
        {
            if (_transportLayer == null)
                return;

            var now = UnityEngine.Time.unscaledTimeAsDouble;
            var sendDelta = _lastSendTime > 0 ? (float)(now - _lastSendTime) : tickModule.tickDelta;
            _lastSendTime = now;
            _transportLayer.SendMessages(sendDelta);
        }

        private bool _sendFlushRequested;

        public void RequestSendFlushThisFrame() => _sendFlushRequested = true;

        private void OnTick()
        {
            // Cleanup only distinguishes disconnected from disconnecting. Snapshot the
            // two connected roles before callbacks can change the transport state.
            bool serverConnected = isServer;
            bool clientConnected = isClient;

            if (serverConnected)
                _server.modules.TriggerOnPreFixedUpdate();

            if (clientConnected)
                _client.modules.TriggerOnPreFixedUpdate();

            if (_transportLayer != null)
                _transportLayer.ReceiveMessages(tickModule.tickDelta);

            if (serverConnected)
                _server.modules.TriggerOnFixedUpdate();

            if (clientConnected)
                _client.modules.TriggerOnFixedUpdate();

            if (serverConnected)
                _server.modules.TriggerOnPostFixedUpdate();

            if (clientConnected)
                _client.modules.TriggerOnPostFixedUpdate();

            SendMessagesNow();

            _client.FinishCleanup();
            _server.FinishCleanup();
        }

        private void OnDrawGizmos()
        {
            bool serverConnected = serverState == ConnectionState.Connected;
            bool clientConnected = clientState == ConnectionState.Connected;

            if (serverConnected)
                _server.modules.TriggerOnDrawGizmos();

            if (clientConnected)
                _client.modules.TriggerOnDrawGizmos();
        }

        private void OnServerPreTick() => onPreTick?.Invoke(true);

        private void OnServerPostTick() => onPostTick?.Invoke(true);

        private void OnClientPreTick() => onPreTick?.Invoke(false);

        private void OnServerTick()
        {
            OnTick();
            onTick?.Invoke(true);
        }

        private void OnClientTick()
        {
            if (!_server.isTicking)
                OnTick();
            onTick?.Invoke(false);
        }

        private void OnClientPostTick() => onPostTick?.Invoke(false);
    }
}
