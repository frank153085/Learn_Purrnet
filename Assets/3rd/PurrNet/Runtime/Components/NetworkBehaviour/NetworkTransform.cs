using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Utils;
using Unity.Mathematics;
using UnityEngine;

namespace PurrNet
{
    [AddComponentMenu("PurrNet/Network Transform")]
    [PackerDependencies(typeof(NetworkID), typeof(SceneID))]
    public sealed partial class NetworkTransform : NetworkIdentity, INetworkTransform
    {
        public static INetworkTransformPositionTransform defaultPositionTransform { get; set; }

        public static float defaultPositionTolerance { get; set; } = DEFAULT_POSITION_TOLERANCE;

        public static float defaultRotationTolerance { get; set; }

        private float? _positionTolerance;
        private float? _rotationTolerance;

        public float positionTolerance
        {
            get => _positionTolerance ?? defaultPositionTolerance;
            set => _positionTolerance = Mathf.Max(0f, value);
        }

        public float rotationTolerance
        {
            get => _rotationTolerance ?? defaultRotationTolerance;
            set => _rotationTolerance = Mathf.Max(0f, value);
        }

        public void ResetTolerances()
        {
            _positionTolerance = null;
            _rotationTolerance = null;
        }

        [SerializeField, InspectorName("Sync Channels")]
        private ChannelSettings _channels = ChannelSettings.Default;

        [SerializeField, InspectorName("Interpolation")]
        private InterpolationSettings _buffer = InterpolationSettings.Default;

        [SerializeField, InspectorName("Authority and Timing")]
        private AuthoritySettings _authority = AuthoritySettings.Default;

        private bool _adaptiveDebugDump;

        [NonSerialized] private NetworkTransformStrategyState _strategy = NetworkTransformStrategyState.Create();

        /// <summary>
        /// Whether to sync the parent of the transform. Only works if the parent is a NetworkIdentity.
        /// </summary>
        public bool syncParent => _channels.syncParent;

        public int ticksBehind => _buffers.TicksBehind(this);

        /// <summary>
        /// Whether to sync the position of the transform.
        /// </summary>
        public bool syncPosition => _channels.syncPosition != SyncMode.No;

        /// <summary>
        /// Whether to sync the rotation of the transform.
        /// </summary>
        public bool syncRotation => _channels.syncRotation != SyncMode.No;

        /// <summary>
        /// Whether to sync the scale of the transform.
        /// </summary>
        public bool syncScale => _channels.syncScale;

        /// <summary>
        /// Whether to interpolate the position of the transform.
        /// </summary>
        public bool interpolatePosition => (_buffer.interpolateSettings & TransformSyncMode.Position) != 0;

        /// <summary>
        /// Whether to interpolate the rotation of the transform.
        /// </summary>
        public bool interpolateRotation => (_buffer.interpolateSettings & TransformSyncMode.Rotation) != 0;

        /// <summary>
        /// Whether to interpolate the scale of the transform.
        /// </summary>
        public bool interpolateScale => (_buffer.interpolateSettings & TransformSyncMode.Scale) != 0;

        /// <summary>
        /// Whether the client controls the transform if they are the owner.
        /// </summary>
        public bool ownerAuth => _authority.ownerAuth;

        /// <summary>
        /// Whether adaptive reduced-rate syncing is active.
        /// </summary>
        public bool hasSyncStrategy => _strategy.active != null;

        internal NetworkTransformSyncStrategy activeStrategy => _strategy.active;

        /// <summary>
        /// Whether adaptive reduced-rate syncing is enabled. Setting true selects
        /// <see cref="AdaptiveSyncLevel.Balanced"/>; use <see cref="adaptiveSyncLevel"/> for
        /// finer control.
        /// </summary>
        public bool adaptiveSync
        {
            get => _authority.adaptiveSynchronization != AdaptiveSyncLevel.Off;
            set => adaptiveSyncLevel = value ? AdaptiveSyncLevel.Balanced : AdaptiveSyncLevel.Off;
        }

        /// <summary>
        /// How aggressively adaptive sync skips sends. Uses the built-in default strategy tuned
        /// for the level unless a custom strategy is injected via <see cref="SetSyncStrategy"/>;
        /// injected strategies keep their own tuning (see
        /// <see cref="NetworkTransformSyncStrategy.ApplyLevel"/>) and any level other than
        /// <see cref="AdaptiveSyncLevel.Off"/> activates them unchanged.
        /// Setting this at runtime re-initializes the sync stream locally; it is NOT replicated
        /// to other peers — set it everywhere yourself. Changing the value in the inspector
        /// during play mode does replicate, so all peers stay consistent while tuning.
        /// </summary>
        public AdaptiveSyncLevel adaptiveSyncLevel
        {
            get => _authority.adaptiveSynchronization;
            set => ApplyAdaptiveLevelInternal(value);
        }

        private void ApplyAdaptiveLevelInternal(AdaptiveSyncLevel level)
        {
            if (_authority.adaptiveSynchronization == level)
                return;

            _authority.adaptiveSynchronization = level;
#if UNITY_EDITOR
            _inspectorAdaptiveSync = level;
#endif
            ApplyStrategySettings();

            if (isSpawned)
                ResetUnreliableStream();
        }

        [ServerRpc(requireOwnership: false)]
        private void RequestAdaptiveLevelChange(AdaptiveSyncLevel level)
        {
            SyncAdaptiveLevelChange(level);
        }

        [ObserversRpc(runLocally: true, bufferLast: true)]
        private void SyncAdaptiveLevelChange(AdaptiveSyncLevel level)
        {
            ApplyAdaptiveLevelInternal(level);
        }

#if UNITY_EDITOR
        private AdaptiveSyncLevel _inspectorAdaptiveSync;

        private void OnValidate()
        {
            _updates.RefreshFrame(_authority.interpolationTiming);

            if (!Application.isPlaying || !isSpawned)
            {
                _inspectorAdaptiveSync = _authority.adaptiveSynchronization;
                return;
            }

            if (_authority.adaptiveSynchronization == _inspectorAdaptiveSync)
                return;

            var level = _authority.adaptiveSynchronization;
            _authority.adaptiveSynchronization = _inspectorAdaptiveSync;

            if (isServer)
                SyncAdaptiveLevelChange(level);
            else
                RequestAdaptiveLevelChange(level);
        }
#endif

        [NonSerialized] internal NetworkTransformPredictionCache prediction;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool CanSkipCached(NTLastAdaptiveWrite lastWrite, ushort currentTick,
            in NetworkTransformState current) => prediction.CanSkip(this, lastWrite, currentTick, current);

        /// <summary>
        /// Injects a custom sync strategy. Pass null to revert to the built-in default strategy.
        /// Call before spawning for full effect; when called on a spawned transform the new
        /// strategy applies immediately. Sharing one instance across transforms is safe as
        /// long as any strategy state is input-keyed memoization, as in the built-in strategies.
        /// </summary>
        public void SetSyncStrategy(NetworkTransformSyncStrategy strategy)
        {
            _strategy.custom = strategy;
            ApplyStrategySettings();
        }

        private void ApplyStrategySettings()
        {
            _resting = false;
            _playback.Wake();
            _strategy.Select(_authority.adaptiveSynchronization);

            var nm = networkManager;
            if (!nm || nm.tickModule == null)
                return;

            _strategy.ResolveBufferSizes(nm.tickModule.tickRate, _buffer.minBufferSize,
                out int minSize, out int maxSize, _buffer.maxBufferSize);

            _buffers.SetLimits(minSize, maxSize);
        }

        [NonSerialized] private InterpolationBuffers _buffers;

        public Vector3 latestReadPosition
        {
            get
            {
                if (_receive.latest.absolutePosition.HasValue &&
                    TryResolvePositionTransform(out var trs))
                    return trs.ToLocal(this, _receive.latest.absolutePosition.Value);
                return _receive.latest.position.GetValueOrDefault();
            }
        }

        public Quaternion latestReadRotation => _receive.latest.rotation;

        public Vector3 latestReadScale => _receive.latest.scale;

        private Transform _trs;
        private const float DEFAULT_POSITION_TOLERANCE = 1e-4f;
        [NonSerialized] private ObserverPose _observerPose;

        public Vector3 position { get; private set; }
        public Quaternion rotation { get; private set; }
        public Vector3 localScale { get; private set; }

        [NonSerialized] private UpdateSubscriptions _updates;

        private bool _resting;
        [NonSerialized] private NetworkTransformSendState _send;

        private bool _positionTransformExplicit;
        private bool _useAbsoluteFrame;

        public INetworkTransformPositionTransform positionTransform { get; private set; }

        /// <summary>
        /// Changes the position converter, or selects the current default when passed null.
        /// A spawned transform keeps its rendered pose when the coordinate frame changes.
        /// </summary>
        public void SetPositionTransform(INetworkTransformPositionTransform transform)
        {
            var previous = positionTransform;
            positionTransform = transform;
            _positionTransformExplicit = transform != null;
            bool frameChanged = ResolvePositionTransform();
            if (isSpawned && _buffers.hasPosition && syncPosition &&
                (frameChanged || (_useAbsoluteFrame && !ReferenceEquals(previous, positionTransform))))
                RebasePositionFrame();
        }

        private bool ResolvePositionTransform()
        {
            if (!_positionTransformExplicit)
                positionTransform = defaultPositionTransform;

            bool wasAbsolute = _useAbsoluteFrame;
            _useAbsoluteFrame = positionTransform != null &&
                                (_channels.syncPosition == SyncMode.World ||
                                 (_channels.syncPosition == SyncMode.Local && _trs && !_trs.parent));
            return wasAbsolute != _useAbsoluteFrame;
        }

        private void RebasePositionFrame()
        {
            _resting = false;
            CacheCurrentPose();
            RefreshCurrentState();

            // Drop samples expressed in the old frame, but keep packet order and generation.
            _receive.InvalidateSample();
            _receive.latest.position = _send.current.data.position;
            _receive.latest.absolutePosition = _send.current.data.absolutePosition;
            _playback.Reset();
            _buffers.SnapTargets(this, _channels.syncPosition == SyncMode.Local ? _trs.localPosition : position,
                null, null);

            _captureHistory.Release();
            prediction = default;
            unreliableEncodeCache?.Dispose();
            BumpSendGen();
            CaptureUnreliableState();
            _send.RequireNextCapture();
        }

        private void Awake()
        {
            _updates = new UpdateSubscriptions(this);
            _trs = transform;
            _observerPose.Bind(this);
            CacheCurrentPose();
        }

        private void OnEnable()
        {
            CacheCurrentPose();
            _resting = false;
            _updates.Enable(this);

            if (!_trs)
                return;

            if (_control.spawned)
            {
                if (_control.isLocal)
                {
                    ForceSync();
                }
                else
                {
                    RefreshCurrentState();
                    TeleportToData(_send.current.data);
                }
            }
        }

        private void OnDisable() => _updates.Disable();

        protected override void OnEarlySpawn()
        {
            _trs = transform;
            _receive.hasLivePose = false;
            InvalidateLatest();
            _resting = false;
            CacheCurrentPose();
            ResolvePositionTransform();
            _control.Refresh(this);

            float sendDelta = networkManager.tickModule.tickDelta;
            var p = _trs.parent;

            var data = GetCurrentTransformData();

            _buffers.Reset(this, p, sendDelta, data);

            _send.current.data = data;
            _send.latest.data = data;
            _receive.latest = data;
            _send.lastSentDelta = data;

            ResetUnreliableRecvState();
            BumpSendGen();
            _send.RefreshCurrentFrame(_trs.parent, _channels.syncParent);
            CaptureUnreliableState();
        }

        private Vector3WithParent MakePositionSample(Transform p, in NetworkTransformData data)
        {
            if (data.absolutePosition.HasValue)
            {
                if (TryResolvePositionTransform(out var trs))
                    return new Vector3WithParent(this, trs, data.absolutePosition.Value);

                PurrLogger.LogError(
                    $"'{name}' received an absolute-frame position but has no {nameof(INetworkTransformPositionTransform)} " +
                    $"to decode it. Assign one via {nameof(SetPositionTransform)} or {nameof(defaultPositionTransform)}.", this);
            }
            if (!data.position.HasValue)
            {
                PurrLogger.LogError(
                    $"'{name}' received a {nameof(NetworkTransformData)} with no position in either frame. " +
                    $"Holding the current transform instead of snapping to the parent origin.", this);
                bool local = _channels.syncPosition == SyncMode.Local;
                return new Vector3WithParent(p, local, local ? _trs.localPosition : _trs.position);
            }

            return new Vector3WithParent(p, _channels.syncPosition == SyncMode.Local, data.position.Value);
        }

        private bool TryResolvePositionTransform(out INetworkTransformPositionTransform transform)
        {
            transform = positionTransform ?? defaultPositionTransform;
            return transform != null;
        }

        protected override void OnOwnerReconnected(PlayerID ownerId)
        {
            OnOwnerChanged(ownerId, ownerId, isServer);
        }

        private ControlState _control;

        protected override void OnOwnerChanged(PlayerID? oldOwner, PlayerID? newOwner, bool asServer)
        {
            _control.ChangeOwner(this, asServer);
            if (!enabled || !_control.spawned || !_authority.ownerAuth)
                return;

            if (asServer)
            {
                var state = currentState;

                if (newOwner.HasValue && TryGetSendTarget(newOwner.Value, false, out var newTarget))
                    SendLatestState(newTarget, state, false, _send.generation);

                if (oldOwner.HasValue && newOwner != oldOwner && TryGetSendTarget(oldOwner.Value, false, out var oldTarget))
                    SendLatestState(oldTarget, state, false, _send.generation);
            }
            else if (newOwner == localPlayer && !isServer)
            {
                RefreshCurrentState();
                SendLatestStateToServer(currentState, _send.generation);
            }
        }

        protected override void OnSpawned(bool asServer)
        {
            _control.Spawn(this);

            if (!networkManager.TryGetModule<NetworkTransformFactory>(asServer, out var factory))
                return;

            if (!factory.TryGetModule(sceneId, out var ntModule))
                return;

            if (!asServer && !isServer && IsController(localPlayerForced, _authority.ownerAuth, false))
            {
                RefreshCurrentState();
                SendLatestStateToServer(currentState, _send.generation);
            }

            ntModule.Register(this);
        }

        protected override void OnDespawned(bool asServer)
        {
            _control.Despawn();
            ReleaseUnreliableHistory();

            if (!networkManager.TryGetModule<NetworkTransformFactory>(asServer, out var factory))
            {
                if (!networkManager.TryGetModule<NetworkTransformFactory>(true, out factory))
                    return;
            }

            if (!factory.TryGetModule(sceneId, out var ntModule))
                return;

            ntModule.Unregister(this);
        }

        internal int adaptiveSendSpacing => _strategy.spacing;

        protected override void OnSpawned()
        {
            ApplyStrategySettings();
        }

        protected override void OnObserverAdded(PlayerID player)
        {
            InvalidateObserverBaseline(player, true);
        }

        protected override void OnObserversAdded(IReadOnlyList<PlayerID> players, bool isSpawner)
        {
            if (!enabled || !id.HasValue)
                return;

            var targets = ListPool<PlayerID>.Instantiate();
            for (int i = 0; i < players.Count; i++)
            {
                if (TryGetSendTarget(players[i], _authority.ownerAuth, out var target))
                    targets.Add(target);
            }

            if (targets.Count == 1)
            {
                SendLatestState(targets[0], currentState, true, _send.generation);
            }
            else if (targets.Count > 1)
            {
                if (networkManager.TryGetModule<NetworkTransformFactory>(isServer, out var factory) &&
                    factory.TryGetModule(sceneId, out var ntModule))
                {
                    ntModule.SendInitialState(targets, id.Value, currentState, _send.generation);
                }
                else
                {
                    for (int i = 0; i < targets.Count; i++)
                        SendLatestState(targets[i], currentState, true, _send.generation);
                }
            }

            ListPool<PlayerID>.Destroy(targets);
        }

        protected override void OnObserverRemoved(PlayerID player)
        {
            InvalidateObserverBaseline(player, false);
        }

        private void InvalidateObserverBaseline(PlayerID player, bool enqueue)
        {
            if (!networkManager || !id.HasValue)
                return;

            var registered = isServer ? registration.server : registration.client;
            if (registered != null)
            {
                registered.InvalidateSendBaseline(player, this, enqueue);
                return;
            }

            if (registration.GetIndex(isServer) < 0)
                return;

            if (networkManager.TryGetModule<NetworkTransformFactory>(isServer, out var factory) &&
                factory.TryGetModule(sceneId, out var ntModule))
                ntModule.InvalidateSendBaseline(player, id.Value, enqueue);
        }

        /// <summary>
        /// Forces the latest NT state to target player, voiding compression and other optimizations
        /// </summary>
        public void ForceSync(PlayerID target)
        {
            if (!TryGetSendTarget(target, false, out var sendTarget))
                return;

            BumpSendGen(target);
            RefreshCurrentState();
            SendLatestState(sendTarget, currentState, true, _send.generation);
        }

        /// <summary>
        /// Forces the latest NT state to everyone, voiding compression and other optimizations
        /// </summary>
        public void ForceSync()
        {
            if (!_control.isLocal)
                return;

            BumpSendGen();
            RefreshCurrentState();
            SendCurrentState();
        }

        private void SendCurrentState()
        {
            _send.lastSentDelta = _send.current.data;
            var state = currentState;

            if (isServer)
            {
                int obCount = observers.Count;

                for (var i = 0; i < obCount; i++)
                {
                    if (TryGetSendTarget(observers[i], _authority.ownerAuth, out var target))
                        SendLatestState(target, state, true, _send.generation);
                }
            }
            else
            {
                ForceSyncServer(state, _send.generation);
            }
        }

        [ServerRpc]
        private void ForceSyncServer(NetworkTransformState state, byte gen, RPCInfo info = default)
        {
            if (!_authority.ownerAuth || !IsControlling(info.sender, false))
                return;

            if (!_receive.AdoptGeneration(gen))
                return;

            BumpSendGen();
            AdoptState(state);
            _send.lastSentDelta = state.data;
            TeleportToState(state);
            ApplyLerpedPosition();

            int obCount = observers.Count;

            for (var i = 0; i < obCount; i++)
            {
                if (TryGetSendTarget(observers[i], true, out var target))
                    SendLatestState(target, state, true, _send.generation);
            }
        }

        /// <summary>
        /// Clears interpolation and teleports the transform to the target position, rotation and scale.
        /// Works on both owner and non-owner clients. Also cancels any in-flight seam blending
        /// (e.g. from an ownership handoff) so the snap is not smoothed away.
        /// </summary>
        public void ClearInterpolation(Vector3? targetPos, Quaternion? targetRot, Vector3? targetScale)
        {
            _resting = false;
            _playback.ClearSmoothing();

            _buffers.SnapTargets(this, targetPos, targetRot, targetScale);
        }

        [ServerRpc]
        private void SendLatestStateToServer(NetworkTransformState state, byte gen, RPCInfo info = default)
        {
            if (!_authority.ownerAuth || !IsControlling(info.sender, false))
                return;

            if (!_receive.AdoptGeneration(gen))
                return;

            if (hasSyncStrategy && !_control.isLocal && _receive.hasLivePose)
            {
                // Teleporting to the new owner's render-delayed pose would bake a rewind into
                // the relayed stream; keep rendering from the current pose instead. The stream
                // stays continuous, so observer baselines stay valid without a gen bump.
                _receive.latest = state.data;
                return;
            }

            BumpSendGen();
            AdoptState(state);
            _send.lastSentDelta = state.data;
            TeleportToState(state);
            ApplyLerpedPosition();
        }

        [TargetRpc]
        private void SendLatestState(PlayerID player, NetworkTransformState state, bool applyPosition, byte gen)
        {
            TryApplyTargetedState(state, applyPosition, gen);
        }

        internal bool TryApplyTargetedState(in NetworkTransformState state, bool applyPosition, byte gen)
        {
            if (!_receive.AdoptGeneration(gen))
                return false;

            // Adopting on the controller would briefly replace the outgoing capture with a stale pose.
            if (_control.isLocal)
                return true;

            AdoptState(state);
            _receive.hasLivePose = true;

            if (applyPosition)
            {
                TeleportToState(state);
                ApplyLerpedPosition();
            }

            return true;
        }

#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
        private void LateFixedUpdate()
        {
            if (!isSpawned || _control.isLocal)
                return;

            _observerPose.Stabilize(this);
        }
#endif

        private void OnFrameUpdate()
        {
            UpdateNT();

            if (_adaptiveDebugDump && _trs)
            {
                var wp = _trs.position;
                DebugDumpLine($"frame,time={Time.unscaledTime:F4},controller={_control.isLocal}," +
                              $"pos={wp.x:F4}|{wp.y:F4}|{wp.z:F4}");
            }
        }

        private void CacheCurrentPose()
        {
            if (!_trs)
                return;

            position = _trs.position;
            rotation = _trs.rotation;
            localScale = _trs.localScale;

#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
            _observerPose.CapturePosition(this, position);
            _observerPose.CaptureRotation(this, rotation);
#endif
        }

        private void UpdateNT()
        {
            if (!isSpawned)
                return;

            bool isLocalController = _control.isLocal;

            if (!isLocalController)
            {
                if (_resting && _observerPose.IsDynamicBody())
                    return;

                if (_resting && IsRawPoseUnchanged())
                    return;

                _resting = false;
                ApplyLerpedPosition();
            }

            RefreshLatestData();

            if (!isLocalController)
                _resting = IsInterpolationSettled();
        }

        private bool IsRawPoseUnchanged()
        {
            ReadRawPose(out var pos, out var rot, out var scale);
            return _send.MatchesRawPose(pos, rot, scale);
        }

        private void InvalidateLatest()
        {
            _send.Invalidate();
        }

        private void RefreshLatestData()
        {
            ReadRawPose(out var pos, out var rot, out var scale);

            if (!_useAbsoluteFrame && _send.MatchesRawPose(pos, rot, scale))
                return;

            _send.RememberRawPose(pos, rot, scale);
            _send.latest.data = BuildTransformData(pos, rot, scale);
        }

        private bool IsInterpolationSettled()
        {
            if (TryResolvePositionTransform(out _))
                return false;

            return _buffers.IsSettled(this);
        }

        private void ApplyLerpedPosition() => _observerPose.Apply(this);

        private NetworkTransformData GetCurrentTransformData()
        {
            ReadRawPose(out var pos, out var rot, out var scale);
            return BuildTransformData(pos, rot, scale);
        }

        private void ReadRawPose(out Vector3 pos, out Quaternion rot, out Vector3 scale)
        {
            if (_channels.syncPosition == _channels.syncRotation)
            {
                switch (_channels.syncPosition)
                {
                    case SyncMode.World:
                        _trs.GetPositionAndRotation(out pos, out rot);
                        break;
                    case SyncMode.Local:
                        _trs.GetLocalPositionAndRotation(out pos, out rot);
                        break;
                    case SyncMode.No:
                    default:
                        pos = Vector3.zero;
                        rot = Quaternion.identity;
                        break;
                }
            }
            else
            {
                pos = _channels.syncPosition switch
                {
                    SyncMode.World => _trs.position,
                    SyncMode.Local => _trs.localPosition,
                    _ => Vector3.zero
                };

                rot = _channels.syncRotation switch
                {
                    SyncMode.World => _trs.rotation,
                    SyncMode.Local => _trs.localRotation,
                    _ => Quaternion.identity
                };
            }

            scale = _channels.syncScale ? _trs.localScale : default;
        }

        private NetworkTransformData BuildTransformData(Vector3 pos, Quaternion rot, Vector3 scale)
        {
            if (_useAbsoluteFrame)
                return new NetworkTransformData(null, positionTransform.ToAbsolute(this, pos), rot, scale);

            return new NetworkTransformData((CompressedVector3)pos, null, rot, scale);
        }

        void OnTransformParentChanged()
        {
            _resting = false;
            InvalidateLatest();

            if (!isSpawned)
                return;

            if (_channels.syncPosition == SyncMode.Local && ResolvePositionTransform() && _buffers.hasPosition)
            {
                RebasePositionFrame();
                if (_control.isLocal && !_isIgnoringParentChanges)
                    SendCurrentState();
            }
            else if (_control.isLocal && !_isIgnoringParentChanges)
            {
                _send.latest.data = GetCurrentTransformData();
                _send.RefreshLatestFrame(_trs.parent, _channels.syncParent);
            }

            if (_isIgnoringParentChanges || !_channels.syncParent)
                return;

            HandleParentChanged(_trs.parent);
        }

        private void HandleParentChanged(Transform parent)
        {
            if (networkManager.TryGetModule<HierarchyFactory>(isServer, out var factory) &&
                factory.TryGetHierarchy(sceneId, out var hierarchy))
            {
                hierarchy.OnParentChanged(this, parent);
            }
        }

        private bool _isIgnoringParentChanges;

        public void StartIgnoringParentChanges()
        {
            _isIgnoringParentChanges = true;
        }

        public void StopIgnoringParentChanges()
        {
            _isIgnoringParentChanges = false;
        }

        private void TeleportToData(NetworkTransformData data)
        {
            _resting = false;
            _buffers.Apply(this, _trs.parent, data, teleport: true);
        }

        [NonSerialized] private NetworkTransformReceiveState _receive;

        public void GatherState() => _send.current = _send.latest;

        public bool HasChanges() => !_send.current.data.Equals(_send.lastSentDelta);

        public void DeltaSave() => _send.lastSentDelta = _send.current.data;

        internal ref readonly NetworkTransformState capturedState => ref _send.captured;
        internal uint capturedRevision => _send.revision;
        internal byte sendGen => _send.generation;
        internal uint sendGenEpoch => _send.epoch;

        internal NTEncodeCache unreliableEncodeCache;

        internal NTRecvHistory unreliableRecvHistory;

        [NonSerialized] internal NetworkTransformRegistration registration = NetworkTransformRegistration.Empty;

        private void BumpSendGen()
        {
            _send.BumpGeneration();

            if (TryGetNetworkTransformModule(out var ntModule) && id.HasValue)
                ntModule.ClearGenerationOverrides(id.Value);
        }

        private void BumpSendGen(PlayerID target)
        {
            if (TryGetNetworkTransformModule(out var ntModule) && id.HasValue)
                ntModule.PrepareTargetedReset(target, id.Value, _send.generation, _send.epoch);

            _send.BumpGeneration();
        }

        private bool TryGetNetworkTransformModule(out NetworkTransformModule ntModule)
        {
            ntModule = null;

            return networkManager &&
                   networkManager.TryGetModule<NetworkTransformFactory>(isServer, out var factory) &&
                   factory.TryGetModule(sceneId, out ntModule);
        }

        private void ResetUnreliableRecvState()
        {
            _receive.ResetStream();
            _playback.Reset();
        }

        [NonSerialized] private NetworkTransformPlayback _playback;

        internal bool needsAdaptiveRender => hasSyncStrategy && !_control.isLocal && _playback.needsRender;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void SetAdaptiveAnchor(in NetworkTransformState state, in NetworkTransformVelocity velocity)
        {
            var nm = networkManager;
            uint localTick = nm && nm.tickModule != null ? nm.tickModule.localTick : 0u;
            _playback.SetAnchor(state, velocity, localTick);
        }

        [NonSerialized] private NetworkTransformDebug _debug;

        internal bool adaptiveDebugDumpEnabled => _adaptiveDebugDump;

        /// <summary>
        /// Diagnostic: writes a per-tick adaptive sync log for this transform to
        /// <c>&lt;temp&gt;/purrnet_nt_debug/</c> until disabled. Enable at runtime on the
        /// sender's own transform and on the observer's remote transform while reproducing
        /// an issue, then send the files to support. Also available from the component's
        /// context menu.
        /// </summary>
        public void SetAdaptiveDebugDump(bool enabled)
        {
            if (_adaptiveDebugDump == enabled)
                return;

            _adaptiveDebugDump = enabled;

            if (enabled)
            {
                PurrLogger.Log($"[NT DEBUG] dump enabled for '{name}'", this);
            }
            else if (_debug.Close())
            {
                PurrLogger.Log($"[NT DEBUG] dump disabled for '{name}', file closed", this);
            }
        }

        [ContextMenu("Adaptive Debug Dump/Enable")]
        private void EnableAdaptiveDebugDump() => SetAdaptiveDebugDump(true);

        [ContextMenu("Adaptive Debug Dump/Disable")]
        private void DisableAdaptiveDebugDump() => SetAdaptiveDebugDump(false);

        internal static string DebugPos(in NetworkTransformState state) => NetworkTransformDebug.FormatPosition(state);

        protected override void OnDestroy()
        {
            base.OnDestroy();
            _debug.Close();
        }

        internal void DebugDumpLine(string line)
        {
            if (_adaptiveDebugDump)
                _debug.Write(this, _control.isLocal, line);
        }

        internal bool TryTickAdaptiveRender(uint localTick, ushort vouchedTick, bool hasVouched,
            out NetworkTransformState state)
        {
            if (!hasSyncStrategy || _control.isLocal)
            {
                state = default;
                return false;
            }

            return _playback.TryRender(this, localTick, vouchedTick, hasVouched, out state);
        }

        private void SeedSeamCorrection(in NetworkTransformState state, Transform p)
        {
            if (!syncPosition)
                return;

            Vector3 posOffset;

            if (state.data.absolutePosition.HasValue)
            {
                if (!TryResolvePositionTransform(out var frame))
                    return;

                var d = frame.ToAbsolute(this, position) - state.data.absolutePosition.Value;
                posOffset = new Vector3((float)d.x, (float)d.y, (float)d.z);
            }
            else if (state.data.position.HasValue)
            {
                bool isLocal = _channels.syncPosition == SyncMode.Local && p;
                var renderedPos = isLocal ? p.InverseTransformPoint(position) : position;
                var sp = state.data.position.Value;
                posOffset = renderedPos - new Vector3(sp.x.value, sp.y.value, sp.z.value);
            }
            else
            {
                return;
            }

            if (NetworkTransformCorrection.IsTeleport(posOffset))
                return;

            var renderedRot = _channels.syncRotation == SyncMode.Local && p
                ? Quaternion.Inverse(p.rotation) * rotation
                : rotation;
            var tr = state.data.rotation;
            var rotOffset = renderedRot *
                            Quaternion.Inverse(new Quaternion(tr.x, tr.y, tr.z, tr.w).normalized);

            _playback.SeedCorrection(state, posOffset, rotOffset);
        }

        internal void ApplyAdaptiveSample(in NetworkTransformState state, NetworkIdentity frameParent)
        {
            if (_adaptiveDebugDump)
                DebugDumpLine($"sample,pos={DebugPos(state)},seam={_playback.seamMagnitude:F4}");

            var p = state.frame switch
            {
                NetworkTransformFrame.LocalIdentity => frameParent.transform,
                NetworkTransformFrame.LocalStatic => _trs.parent,
                _ => null
            };

            if (syncPosition && state.data.position.HasValue)
            {
                var quantized = state.data.position.Value;
                var localPos = new Vector3(quantized.x.value, quantized.y.value, quantized.z.value);
                bool isLocal = _channels.syncPosition == SyncMode.Local && p;
                var world = isLocal ? p.TransformPoint(localPos) : localPos;

                if (_playback.BlendFrameChange(state, ref world))
                {
                    var adjusted = state;
                    adjusted.data.position = (CompressedVector3)(isLocal ? p.InverseTransformPoint(world) : world);
                    AddStateToBuffers(adjusted, p);
                    return;
                }
            }

            AddStateToBuffers(state, p);
        }

        private void TeleportBuffers(in NetworkTransformState state, Transform p)
        {
            _resting = false;
            _buffers.Apply(this, p, state.data, teleport: true);
        }

        private void AddStateToBuffers(in NetworkTransformState state, Transform p)
        {
            _resting = false;
            _buffers.Apply(this, p, state.data, teleport: false);
        }

        internal void ResetUnreliableStream()
        {
            BumpSendGen();
            ResetUnreliableRecvState();
        }

        [NonSerialized] private NetworkTransformCaptureHistory _captureHistory;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryGetCapturedAt(ushort tick, out NetworkTransformState state)
        {
            return _captureHistory.TryGet(tick, out state);
        }

        internal bool IsChordInterpolable(in NetworkTransformState from, ushort fromTick, ushort currentTick,
            in NetworkTransformState current)
        {
            return _captureHistory.IsChordInterpolable(from, fromTick, currentTick, current, activeStrategy);
        }

        internal void CaptureUnreliableState()
        {
            var nm = networkManager;
            ushort tick = nm && nm.tickModule != null ? (ushort)nm.tickModule.localTick : (ushort)0;
            CaptureUnreliableState(tick, false);
        }

        internal void CaptureUnreliableState(ushort tick)
        {
            CaptureUnreliableState(tick, true);
        }

        private void CaptureUnreliableState(ushort tick, bool recordHistory)
        {
            var state = currentState;

            if (!syncPosition)
            {
                state.data.position = default(CompressedVector3);
                state.data.absolutePosition = null;
            }

            if (!syncRotation)
                state.data.rotation = Quaternion.identity;

            if (!syncScale)
                state.data.scale = default;

            if (!usesNetworkFrame)
            {
                state.frame = NetworkTransformFrame.World;
                state.parentId = default;
            }

            _send.Capture(state);

            if (recordHistory)
                _captureHistory.Record(tick, _send.captured);
        }

        internal void GatherAndCapture(ushort tick)
        {
            // A reparent applied by HierarchyV2 inside the tick only invalidates the pose, so the frame
            // refreshed below would otherwise be paired with a position still expressed in the old frame.
            if (!_send.hasRawPose)
                RefreshLatestData();

            _send.RefreshLatestFrame(_trs.parent, _channels.syncParent);

            if (_send.canReuseCapture)
            {
                _captureHistory.Record(tick, _send.captured);
                return;
            }

            _send.GatherForCapture();
            CaptureUnreliableState(tick, true);
            DeltaSave();
        }

        private void ReleaseUnreliableHistory()
        {
            _playback.ReleaseHistory();
            _captureHistory.Release();
        }

        private bool usesNetworkFrame => _channels.syncPosition == SyncMode.Local ||
                                         _channels.syncRotation == SyncMode.Local ||
                                         _channels.syncScale;

        private NetworkTransformState currentState => _send.current;

        private void RefreshCurrentState()
        {
            InvalidateLatest();
            _send.current.data = GetCurrentTransformData();
            _send.latest.data = _send.current.data;
            _send.RefreshCurrentFrame(_trs.parent, _channels.syncParent);
        }

        private void AdoptState(in NetworkTransformState state)
        {
            InvalidateLatest();
            _receive.InvalidateSample();
            _playback.Reset();
            _receive.latest = state.data;
            _send.current = state;
            _send.latest = state;
        }

        private Transform ResolveFrameParent(in NetworkTransformState state)
        {
            switch (state.frame)
            {
                case NetworkTransformFrame.LocalIdentity:
                    if (networkManager.TryGetModule<HierarchyFactory>(isServer, out var factory) &&
                        factory.TryGetIdentity(sceneId, state.parentId, out var identity) && identity)
                        return identity.transform;
                    return _trs.parent;
                case NetworkTransformFrame.LocalStatic:
                    return _trs.parent;
                case NetworkTransformFrame.World:
                default:
                    return null;
            }
        }

        private void TeleportToState(in NetworkTransformState state)
        {
            _resting = false;
            _buffers.Apply(this, ResolveFrameParent(state), state.data, teleport: true);
        }

        internal bool CanDeltaAgainst(in NetworkTransformState baseline)
        {
            return baseline.data.absolutePosition.HasValue == _send.captured.data.absolutePosition.HasValue;
        }

        internal void WriteAbsoluteState(BitPacker packer)
        {
            var state = _send.captured;

            if (usesNetworkFrame)
            {
                packer.WriteBits((ulong)state.frame, 2);
                if (state.frame == NetworkTransformFrame.LocalIdentity)
                    Packer<NetworkID>.Write(packer, state.parentId);
            }

            if (syncPosition)
            {
                bool isAbsolute = state.data.absolutePosition.HasValue;
                packer.WriteBits(isAbsolute ? 1UL : 0UL, 1);

                if (isAbsolute)
                    Packer<double3>.Write(packer, state.data.absolutePosition.Value);
                else
                    Packer<CompressedVector3>.Write(packer, state.data.position.GetValueOrDefault());
            }

            if (syncRotation)
                Packer<PackedQuaternion>.Write(packer, state.data.rotation);

            if (syncScale)
                Packer<CompressedVector3>.Write(packer, state.data.scale);
        }

        internal NetworkTransformState ReadAbsoluteState(BitPacker packer)
        {
            var state = default(NetworkTransformState);

            if (usesNetworkFrame)
            {
                state.frame = (NetworkTransformFrame)packer.ReadBits(2);
                if (state.frame == NetworkTransformFrame.LocalIdentity)
                    Packer<NetworkID>.Read(packer, ref state.parentId);
            }
            else
            {
                state.frame = NetworkTransformFrame.World;
            }

            if (syncPosition)
            {
                bool isAbsolute = packer.ReadBits(1) == 1;
                if (isAbsolute)
                {
                    double3 pos = default;
                    Packer<double3>.Read(packer, ref pos);
                    state.data.absolutePosition = pos;
                }
                else
                {
                    CompressedVector3 pos = default;
                    Packer<CompressedVector3>.Read(packer, ref pos);
                    state.data.position = pos;
                }
            }
            else
            {
                state.data.position = default(CompressedVector3);
            }

            if (syncRotation)
                Packer<PackedQuaternion>.Read(packer, ref state.data.rotation);
            else
                state.data.rotation = Quaternion.identity;

            if (syncScale)
                Packer<CompressedVector3>.Read(packer, ref state.data.scale);

            return state;
        }

        // Prediction residuals are mostly a few hundred millimetres: Exp-Golomb grows one bit per
        // doubling instead of a byte per seven bits.
        private const int RESIDUAL_GOLOMB_K = 5;

        internal static void WriteResidual(BitPacker packer, int residual)
        {
            if (residual == 0)
            {
                packer.WriteBit(false);
                return;
            }

            packer.WriteBit(true);
            long r = residual;
            ulong x = (ulong)((r << 1) ^ (r >> 63)) - 1 + (1UL << RESIDUAL_GOLOMB_K);
            int high = 63 - PackingIntegers.CountLeadingZeroBits(x);
            int q = high - RESIDUAL_GOLOMB_K;
            for (int i = 0; i < q; i++)
                packer.WriteBit(false);
            packer.WriteBit(true);
            packer.WriteBits(x & ((1UL << high) - 1), (byte)high);
        }

        internal static int ReadResidual(BitPacker packer)
        {
            if (!packer.ReadBit())
                return 0;

            int q = 0;
            while (!packer.ReadBit())
            {
                if (++q > 40)
                    throw new System.OverflowException("Position residual too long");
            }

            int high = q + RESIDUAL_GOLOMB_K;
            ulong x = (1UL << high) | packer.ReadBits((byte)high);
            ulong z = x - (1UL << RESIDUAL_GOLOMB_K) + 1;
            long r = (long)(z >> 1) ^ -(long)(z & 1);
            return (int)r;
        }

        private static void WritePositionResidual(BitPacker packer, in CompressedVector3 predicted, in CompressedVector3 value)
        {
            WriteResidual(packer, value.x.rounded - predicted.x.rounded);
            WriteResidual(packer, value.y.rounded - predicted.y.rounded);
            WriteResidual(packer, value.z.rounded - predicted.z.rounded);
        }

        private static CompressedVector3 ReadPositionResidual(BitPacker packer, in CompressedVector3 predicted)
        {
            int x = predicted.x.rounded + ReadResidual(packer);
            int y = predicted.y.rounded + ReadResidual(packer);
            int z = predicted.z.rounded + ReadResidual(packer);
            return new CompressedVector3(new CompressedFloat(x), new CompressedFloat(y), new CompressedFloat(z));
        }

        internal void WriteDeltaState(BitPacker packer, in NetworkTransformState baseline, in NetworkTransformState predicted)
        {
            var state = _send.captured;

            if (usesNetworkFrame)
            {
                bool sameFrame = state.frame == baseline.frame && state.parentId.Equals(baseline.parentId);
                packer.WriteBits(sameFrame ? 1UL : 0UL, 1);
                if (!sameFrame)
                {
                    packer.WriteBits((ulong)state.frame, 2);
                    if (state.frame == NetworkTransformFrame.LocalIdentity)
                        DeltaPacker<NetworkID>.Write(packer, baseline.parentId, state.parentId);
                }
            }

            if (syncPosition)
            {
                if (state.data.absolutePosition.HasValue)
                {
                    var oldPos = baseline.data.absolutePosition.GetValueOrDefault();
                    var newPos = state.data.absolutePosition.GetValueOrDefault();
                    bool changed = !oldPos.Equals(newPos);
                    packer.WriteBits(changed ? 1UL : 0UL, 1);
                    if (changed)
                        DeltaPacker<double3>.Write(packer, oldPos, newPos);
                }
                else
                {
                    var newPos = state.data.position.GetValueOrDefault();
                    bool changed = !baseline.data.position.GetValueOrDefault().Equals(newPos);
                    packer.WriteBits(changed ? 1UL : 0UL, 1);
                    if (changed)
                        WritePositionResidual(packer, predicted.data.position.GetValueOrDefault(), newPos);
                }
            }

            if (syncRotation)
            {
                bool changed = !state.data.rotation.Equals(baseline.data.rotation);
                packer.WriteBits(changed ? 1UL : 0UL, 1);
                if (changed)
                    DeltaPacker<PackedQuaternion>.Write(packer, predicted.data.rotation, state.data.rotation);
            }

            if (syncScale)
            {
                bool changed = !state.data.scale.Equals(baseline.data.scale);
                packer.WriteBits(changed ? 1UL : 0UL, 1);
                if (changed)
                    DeltaPacker<CompressedVector3>.Write(packer, predicted.data.scale, state.data.scale);
            }
        }

        internal NetworkTransformState ReadDeltaState(BitPacker packer, in NetworkTransformState baseline, in NetworkTransformState predicted)
        {
            var state = default(NetworkTransformState);

            if (usesNetworkFrame)
            {
                bool sameFrame = packer.ReadBits(1) == 1;
                if (sameFrame)
                {
                    state.frame = baseline.frame;
                    state.parentId = baseline.parentId;
                }
                else
                {
                    state.frame = (NetworkTransformFrame)packer.ReadBits(2);
                    if (state.frame == NetworkTransformFrame.LocalIdentity)
                    {
                        state.parentId = baseline.parentId;
                        DeltaPacker<NetworkID>.Read(packer, baseline.parentId, ref state.parentId);
                    }
                }
            }
            else
            {
                state.frame = NetworkTransformFrame.World;
            }

            state.data = baseline.data;

            if (syncPosition && packer.ReadBits(1) == 1)
            {
                if (baseline.data.absolutePosition.HasValue)
                {
                    var oldPos = baseline.data.absolutePosition.Value;
                    var newPos = oldPos;
                    DeltaPacker<double3>.Read(packer, oldPos, ref newPos);
                    state.data.absolutePosition = newPos;
                }
                else
                {
                    state.data.position = ReadPositionResidual(packer, predicted.data.position.GetValueOrDefault());
                }
            }

            if (syncRotation && packer.ReadBits(1) == 1)
            {
                state.data.rotation = predicted.data.rotation;
                DeltaPacker<PackedQuaternion>.Read(packer, predicted.data.rotation, ref state.data.rotation);
            }

            if (syncScale && packer.ReadBits(1) == 1)
            {
                var refScale = predicted.data.scale;
                var newScale = refScale;
                DeltaPacker<CompressedVector3>.Read(packer, refScale, ref newScale);
                state.data.scale = newScale;
            }

            return state;
        }

        internal bool TryApplyUnreliableState(in NetworkTransformState state, byte gen, long packetOrder,
            ushort senderTick, NetworkIdentity frameParent, bool isAbsolute)
        {
            if (_control.isLocal)
                return true;

            if (!_receive.AcceptGeneration(gen, isAbsolute, out bool replacedStream))
                return false;

            if (replacedStream)
            {
                // A new owner's packet can precede the reliable handoff. Hold the
                // displayed pose while its parent resolves, without predicting from
                // the old owner's anchors or draining the previous interpolation queue.
                _playback.Reset();
                TeleportToData(GetCurrentTransformData());
            }

            if (!_receive.ShouldApply(packetOrder))
                return true;

            if (state.frame == NetworkTransformFrame.LocalIdentity && !frameParent)
                return false;

            var p = state.frame switch
            {
                NetworkTransformFrame.LocalIdentity => frameParent.transform,
                NetworkTransformFrame.LocalStatic => _trs.parent,
                _ => null
            };

            int gap = 0;
            var velocity = hasSyncStrategy && !isAbsolute
                ? _receive.DeriveVelocity(state, senderTick, _playback.senderTick, out gap)
                : default;

            _playback.AdvanceSenderTick(senderTick);
            bool hadLivePose = _receive.hasLivePose;
            _receive.Commit(state, packetOrder);

            if (hasSyncStrategy)
            {
                if (isAbsolute)
                {
                    // Mid-stream absolutes (ownership change, stream reset, baseline recovery)
                    // blend instead of teleporting.
                    bool smooth = hadLivePose;

                    if (!smooth)
                    {
                        _playback.Reset();
                        SetAdaptiveAnchor(state, default);
                        TeleportBuffers(state, p);
                    }
                    else
                    {
                        if (!_playback.hasAnchor)
                            SeedSeamCorrection(state, p);
                        SetAdaptiveAnchor(state, default);
                    }

                    if (_adaptiveDebugDump)
                        DebugDumpLine($"apply,senderTick={senderTick},abs=True,order={packetOrder}," +
                                      $"smooth={smooth},pos={DebugPos(state)}");
                }
                else
                {
                    SetAdaptiveAnchor(state, velocity);

                    if (_adaptiveDebugDump)
                        DebugDumpLine($"apply,senderTick={senderTick},abs=False,order={packetOrder},gap={gap}," +
                                      $"velY={velocity.posY},pos={DebugPos(state)}");
                }

                _playback.RecordSample(senderTick, state);
                return true;
            }

            AddStateToBuffers(state, p);

            return true;
        }

        internal bool HasRemoteController => _authority.ownerAuth && hasConnectedOwner;

        protected override void OnOwnerDisconnected(PlayerID ownerId)
        {
            _control.Disconnect(this);
        }

        public bool IsControlling(PlayerID player, bool asServer)
        {
            if (!HasRemoteController)
                return asServer;

            if (player == owner)
                return true;

            return asServer;
        }
    }
}
