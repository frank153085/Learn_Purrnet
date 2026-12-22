using System;
using JetBrains.Annotations;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;

namespace PurrNet
{
    [AddComponentMenu("PurrNet/Statistics Manager")]
    public partial class StatisticsManager : MonoBehaviour
    {
        [Range(0.05f, 1f)] public float checkInterval = 0.33f;
        [SerializeField] private StatisticsPlacement placement = StatisticsPlacement.None;
        [SerializeField] private StatisticsDisplayType _displayType = StatisticsDisplayType.Ping | StatisticsDisplayType.Usage;
        [SerializeField] private StatisticsDisplayTarget _displayTarget = StatisticsDisplayTarget.Editor | StatisticsDisplayTarget.Build;
        [SerializeField] private float fontSize = 13f;
        [SerializeField] private Color textColor = Color.white;
        [SerializeField] private int _highPingThreshold = 250;
        [SerializeField] private int _highPingRecoveryThreshold = 180;
        [SerializeField] private int _highJitterThreshold = 80;
        [SerializeField] private int _highJitterRecoveryThreshold = 50;
        [SerializeField, Range(0, 100)] private int _highPacketLossThreshold = 10;
        [SerializeField, Range(0, 100)] private int _highPacketLossRecoveryThreshold = 5;
        [SerializeField] private float _qualityChangeDuration = 2f;
        [SerializeField] private float _connectionStallThreshold = 2f;

        public int ping { get; private set; }
        public int jitter { get; private set; }
        public int packetLoss { get; private set; }
        public float upload { get; private set; }
        public float download { get; private set; }
        /// <summary>
        /// False until the warmup has enough clean samples to publish a ping. While it is false
        /// <see cref="ping"/> and <see cref="jitter"/> are 0 and no quality flag can raise, so a UI
        /// can hide a readout rather than show a zero it would have to explain.
        /// </summary>
        [PublicAPI] public bool hasPingEstimate { get; private set; }

        [PublicAPI] public bool isHighPing => _highPing.isActive;
        [PublicAPI] public bool isHighJitter => _highJitter.isActive;
        [PublicAPI] public bool isHighPacketLoss => _highPacketLoss.isActive;
        [PublicAPI] public bool isConnectionStalled { get; private set; }

        public delegate void HighPingChanged(bool isHigh, int ping);
        public delegate void HighJitterChanged(bool isHigh, int jitter);
        public delegate void HighPacketLossChanged(bool isHigh, int packetLoss);
        public delegate void ConnectionStalledChanged(bool isStalled, float secondsSinceLastReceived);

        [PublicAPI] public event HighPingChanged onHighPingChanged;
        [PublicAPI] public event HighJitterChanged onHighJitterChanged;
        [PublicAPI] public event HighPacketLossChanged onHighPacketLossChanged;
        [PublicAPI] public event ConnectionStalledChanged onConnectionStalledChanged;

        private NetworkManager _networkManager;
        private PlayersBroadcaster _playersClientBroadcaster;
        private PlayersBroadcaster _playersServerBroadcaster;
        private TickManager _tickManager;
        [NonSerialized] private StatisticsOverlay _overlay = StatisticsOverlay.Create();
        private float LineHeight => fontSize * 1.25f;

        public bool connectedServer { get; private set; }
        public bool connectedClient { get; private set; }

        private const int DEFAULT_PACKETS_PER_SEC = 20;
        private const uint MAX_VALID_PING_MS = 60000;

        [NonSerialized] private PingEstimator _pingEstimator = PingEstimator.Create();
        [NonSerialized] private PacketLossWindow _packetLoss = PacketLossWindow.Create();
        [NonSerialized] private TrafficCounter _traffic;

        [NonSerialized] private NetworkQualityTransition _highPing = NetworkQualityTransition.Create();
        [NonSerialized] private NetworkQualityTransition _highJitter = NetworkQualityTransition.Create();
        [NonSerialized] private NetworkQualityTransition _highPacketLoss = NetworkQualityTransition.Create();

        private float _connectionTime;
        private int _packetsToSendPerSec = DEFAULT_PACKETS_PER_SEC;
        private float _lastPacketSendTime;
        private float _lastPingSendTime;

        private float _lastClientDataReceivedTime;

        private void Awake()
        {
            _networkManager = NetworkManager.main;
            if (!_networkManager)
                return;
            _networkManager.onServerConnectionState += OnServerConnectionState;
            _networkManager.onClientConnectionState += OnClientConnectionState;
        }

        private void OnEnable()
        {
            PurrOnGUI.Subscribe(DrawStatisticsGUI);
        }

        private void OnDisable()
        {
            PurrOnGUI.Unsubscribe(DrawStatisticsGUI);
        }

        private void Start()
        {
            if (!_networkManager)
            {
                PurrLogger.LogError($"StatisticsManager failed to find a NetworkManager in the scene. Disabling...");
                enabled = false;
                return;
            }

            if (_networkManager.isServer && !connectedServer)
                OnServerConnectionState(ConnectionState.Connected);
            if (_networkManager.isClient && !connectedClient)
                OnClientConnectionState(ConnectionState.Connected);

            _overlay.EnsureLabelStyle(this);
        }

        private void OnValidate()
        {
            _highPingThreshold = Mathf.Max(0, _highPingThreshold);
            _highPingRecoveryThreshold = Mathf.Clamp(_highPingRecoveryThreshold, 0, _highPingThreshold);
            _highJitterThreshold = Mathf.Max(0, _highJitterThreshold);
            _highJitterRecoveryThreshold = Mathf.Clamp(_highJitterRecoveryThreshold, 0, _highJitterThreshold);
            _highPacketLossThreshold = Mathf.Clamp(_highPacketLossThreshold, 0, 100);
            _highPacketLossRecoveryThreshold = Mathf.Clamp(_highPacketLossRecoveryThreshold, 0, _highPacketLossThreshold);
            _qualityChangeDuration = Mathf.Max(0f, _qualityChangeDuration);
            _connectionStallThreshold = Mathf.Max(0f, _connectionStallThreshold);

#if UNITY_EDITOR
            if (!Application.isPlaying)
                _overlay.EnsureLabelStyle(this, reset: true);
#endif
        }

        private void OnDestroy()
        {
            if (_networkManager)
            {
                _networkManager.onServerConnectionState -= OnServerConnectionState;
                _networkManager.onClientConnectionState -= OnClientConnectionState;
                var rt = _networkManager.rawTransport;
                if (rt != null)
                {
                    rt.onDataReceived -= OnDataReceived;
                    rt.onDataSent -= OnDataSent;
                }
            }

            if (_playersServerBroadcaster != null)
            {
                _playersServerBroadcaster.Unsubscribe<PingMessage>(ReceivePing);
                _playersServerBroadcaster.Unsubscribe<PacketMessage>(ReceivePacket);
            }

            if (_playersClientBroadcaster != null)
            {
                _playersClientBroadcaster.Unsubscribe<PingMessage>(ReceivePing);
                _playersClientBroadcaster.Unsubscribe<PacketMessage>(ReceivePacket);
            }

            ServerUnsubscribe_ServerStats();
            ClientUnsubscribe_ServerStats();
        }

        private void DrawStatisticsGUI() => _overlay.Draw(this);

        private void Update()
        {
            _pingEstimator.TrackFrame(Time.realtimeSinceStartup);

            if (_traffic.IsDue(Time.unscaledTime))
            {
                _traffic.Sample(Time.unscaledTime, out var received, out var sent);
                download = received;
                upload = sent;
            }

            if (connectedClient)
            {
                packetLoss = _packetLoss.Calculate(Time.unscaledTime, _connectionTime, _pingEstimator.smoothedPing);
                UpdateNetworkQuality();
            }

            ServerStatsUpdate();
        }

        private void OnServerConnectionState(ConnectionState state)
        {
            connectedServer = state == ConnectionState.Connected;

            switch (state)
            {
                case ConnectionState.Disconnected:
                    if (_playersServerBroadcaster == null)
                        return;
                    _playersServerBroadcaster.Unsubscribe<PingMessage>(ReceivePing);
                    _playersServerBroadcaster.Unsubscribe<PacketMessage>(ReceivePacket);
                    _playersServerBroadcaster = null;
                    if (_networkManager.TryGetModule<PlayersManager>(true, out var serverPlayersCleanup))
                    {
                        serverPlayersCleanup.UnregisterImmediateType<PingMessage>();
                        serverPlayersCleanup.UnregisterImmediateType<PacketMessage>();
                    }
                    var rt = _networkManager.rawTransport;
                    if (rt != null)
                    {
                        rt.onDataReceived -= OnDataReceived;
                        rt.onDataSent -= OnDataSent;
                    }
                    ServerUnsubscribe_ServerStats();
                    return;
                case ConnectionState.Connected:
                    _playersServerBroadcaster = _networkManager.GetModule<PlayersBroadcaster>(true);
                    _playersServerBroadcaster.Subscribe<PingMessage>(ReceivePing);
                    _playersServerBroadcaster.Subscribe<PacketMessage>(ReceivePacket);
                    if (_networkManager.TryGetModule<PlayersManager>(true, out var serverPlayers))
                    {
                        serverPlayers.RegisterImmediateType<PingMessage>();
                        serverPlayers.RegisterImmediateType<PacketMessage>();
                    }
                    _networkManager.rawTransport.onDataReceived += OnDataReceived;
                    _networkManager.rawTransport.onDataSent += OnDataSent;
                    ServerSubscribe_ServerStats();
                    break;
                case ConnectionState.Connecting:
                case ConnectionState.Disconnecting:
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(state), state, null);
            }
        }

        private void OnClientConnectionState(ConnectionState state)
        {
            if (!_networkManager.TryGetModule<TickManager>(false, out _tickManager))
                return;

            _playersClientBroadcaster = _networkManager.GetModule<PlayersBroadcaster>(false);

            connectedClient = state == ConnectionState.Connected;

            if (state != ConnectionState.Connected)
            {
                _playersClientBroadcaster.Unsubscribe<PingMessage>(ReceivePing);
                _playersClientBroadcaster.Unsubscribe<PacketMessage>(ReceivePacket);
                if (_networkManager.TryGetModule<PlayersManager>(false, out var clientPlayersCleanup))
                {
                    clientPlayersCleanup.UnregisterImmediateType<PingMessage>();
                    clientPlayersCleanup.UnregisterImmediateType<PacketMessage>();
                }
                if (!connectedServer)
                {
                    var rt = _networkManager.rawTransport;
                    if (rt != null)
                    {
                        rt.onDataReceived -= OnDataReceived;
                        rt.onDataSent -= OnDataSent;
                    }
                }

                ClientUnsubscribe_ServerStats();
                ResetStatistics();
                return;
            }

            _playersClientBroadcaster.Subscribe<PingMessage>(ReceivePing);
            _playersClientBroadcaster.Subscribe<PacketMessage>(ReceivePacket);
            if (_networkManager.TryGetModule<PlayersManager>(false, out var clientPlayers))
            {
                clientPlayers.RegisterImmediateType<PingMessage>();
                clientPlayers.RegisterImmediateType<PacketMessage>();
            }

            if (!connectedServer)
            {
                _networkManager.rawTransport.onDataReceived += OnDataReceived;
                _networkManager.rawTransport.onDataSent += OnDataSent;
            }

            _packetsToSendPerSec = DEFAULT_PACKETS_PER_SEC;
            if (_tickManager.tickRate < _packetsToSendPerSec)
                _packetsToSendPerSec = Mathf.Max(5, _tickManager.tickRate / 2);

            ClientSubscribe_ServerStats();
            ResetStatistics();
        }

        private void ResetStatistics()
        {
            ping = 0;
            jitter = 0;
            packetLoss = 0;
            _pingEstimator.Reset();
            hasPingEstimate = false;
            _connectionTime = Time.unscaledTime;
            _lastPingSendTime = 0;
            _lastPacketSendTime = 0;
            _lastClientDataReceivedTime = Time.unscaledTime;
            _packetLoss.Reset();

            _overlay.labels.ResetSamples();

            ResetNetworkQuality();
            ResetStatistics_ServerStats();
        }

        private void LateUpdate()
        {
            if (!connectedClient || _playersClientBroadcaster == null)
                return;

            float now = Time.unscaledTime;

            if (now - _lastPingSendTime >= checkInterval)
                SendPingCheck(now);

            if (now - _lastPacketSendTime >= 1f / _packetsToSendPerSec)
                SendPacketCheck(now);
        }

        private static uint NowMilliseconds()
        {
            return (uint)(Time.unscaledTimeAsDouble * 1000.0);
        }

        private void SendPingCheck(float now)
        {
            _playersClientBroadcaster.SendToServer(
                new PingMessage {
                    sendTime = NowMilliseconds(),
                    realSendTime = Time.realtimeSinceStartup
                },
                Channel.Unreliable);
            _lastPingSendTime = now;
        }

        private void ReceivePing(PlayerID sender, PingMessage msg, bool asServer)
        {
            if (asServer)
            {
                _playersServerBroadcaster.Send(sender,
                    new PingMessage {
                        sendTime = msg.sendTime,
                        realSendTime = msg.realSendTime
                    },
                    Channel.Unreliable);
                return;
            }

            if (_pingEstimator.CrossedStall(msg.realSendTime))
                return;

            uint elapsedMs = NowMilliseconds() - msg.sendTime;
            if (elapsedMs > MAX_VALID_PING_MS)
                return;

            int currentPing = (int)elapsedMs;
            if (!hasPingEstimate)
            {
                if (!_pingEstimator.TryWarmUp(currentPing, _connectionTime))
                    return;
                hasPingEstimate = true;
            }
            else
            {
                _pingEstimator.Sample(currentPing);
            }

            ping = Mathf.RoundToInt(_pingEstimator.smoothedPing);
            jitter = Mathf.RoundToInt(_pingEstimator.smoothedJitter);
        }

        private void SendPacketCheck(float now)
        {
            _lastPacketSendTime = now;
            var sequence = _packetLoss.RecordSent(now);
            _playersClientBroadcaster.SendToServer(new PacketMessage { sequenceId = sequence }, Channel.Unreliable);
        }

        private void UpdateNetworkQuality()
        {
            float now = Time.unscaledTime;

            if (hasPingEstimate)
            {
                if (_highPing.Update(ping, _highPingThreshold, _highPingRecoveryThreshold, now, _qualityChangeDuration))
                    onHighPingChanged?.Invoke(_highPing.isActive, ping);

                if (_highJitter.Update(jitter, _highJitterThreshold, _highJitterRecoveryThreshold, now, _qualityChangeDuration))
                    onHighJitterChanged?.Invoke(_highJitter.isActive, jitter);
            }

            if (_highPacketLoss.Update(packetLoss, _highPacketLossThreshold, _highPacketLossRecoveryThreshold, now, _qualityChangeDuration))
                onHighPacketLossChanged?.Invoke(_highPacketLoss.isActive, packetLoss);

            UpdateConnectionStall(now);
        }

        private void UpdateConnectionStall(float now)
        {
            if (_connectionStallThreshold <= 0f)
            {
                SetConnectionStalled(false, 0f);
                return;
            }

            float secondsSinceLastReceived = now - _lastClientDataReceivedTime;

            if (!isConnectionStalled && secondsSinceLastReceived >= _connectionStallThreshold)
                SetConnectionStalled(true, secondsSinceLastReceived);
        }

        private void SetConnectionStalled(bool isStalled, float secondsSinceLastReceived)
        {
            if (isConnectionStalled == isStalled)
                return;

            isConnectionStalled = isStalled;
            onConnectionStalledChanged?.Invoke(isStalled, secondsSinceLastReceived);
        }

        private void ResetNetworkQuality()
        {
            // Clear all pending transitions before a change callback can re-enter.
            _highPing.ResetTransition();
            _highJitter.ResetTransition();
            _highPacketLoss.ResetTransition();

            if (_highPing.Deactivate())
                onHighPingChanged?.Invoke(false, ping);

            if (_highJitter.Deactivate())
                onHighJitterChanged?.Invoke(false, jitter);

            if (_highPacketLoss.Deactivate())
                onHighPacketLossChanged?.Invoke(false, packetLoss);

            SetConnectionStalled(false, 0f);
        }

        private void ReceivePacket(PlayerID sender, PacketMessage msg, bool asServer)
        {
            if (asServer)
            {
                _playersServerBroadcaster.Send(sender, new PacketMessage { sequenceId = msg.sequenceId }, Channel.Unreliable);
                return;
            }

            _packetLoss.Acknowledge(msg.sequenceId);
        }

        private void OnDataReceived(Connection conn, ByteData data, bool asServer)
        {
            _traffic.RecordReceived(data.length);

            if (asServer)
                return;

            _lastClientDataReceivedTime = Time.unscaledTime;
            SetConnectionStalled(false, 0f);
        }

        private void OnDataSent(Connection conn, ByteData data, bool asServer)
        {
            _traffic.RecordSent(data.length);
        }

        public struct PingMessage : Packing.IPackedAuto
        {
            public uint sendTime;
            public float realSendTime;
        }

        public struct PacketMessage : Packing.IPackedAuto
        {
            public uint sequenceId;
        }

        public enum StatisticsPlacement
        {
            None,
            TopLeft,
            TopRight,
            BottomLeft,
            BottomRight
        }

        [Flags]
        public enum StatisticsDisplayType
        {
            Ping = 1 << 0,
            Usage = 1 << 1,
            ServerStats = 1 << 2,
            Version = 1 << 3,
            Connection = 1 << 4,
        }

        [Flags]
        public enum StatisticsDisplayTarget
        {
            Editor = 1 << 1,
            Build = 1 << 2,
        }
    }
}
