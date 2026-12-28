using System;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using Unity.Mathematics;
using UnityEngine;
using Half = PurrNet.Packing.Half;

namespace PurrNet
{
    public enum RigidbodyTransformSpace : byte
    {
        Local = 0,
        World = 1
    }

    /// <summary>
    /// How a receiver drives its rigidbody towards the synced rotation.
    /// </summary>
    public enum RigidbodyRotationCorrection : byte
    {
        /// <summary>
        /// Kinematic when the body has any rotation axis constrained, torque otherwise.
        /// Constraining a rotation axis means the rotation is authored rather than simulated,
        /// and torque cannot reproduce authored rotation without lag.
        /// </summary>
        Auto = 0,
        /// <summary>Chase the target rotation with a torque spring. Rotation stays physically reactive but lags behind fast authored turns.</summary>
        Torque = 1,
        /// <summary>Follow the target rotation exactly with MoveRotation. No lag and no jitter, but remote bodies no longer spin from local collisions.</summary>
        Kinematic = 2
    }

    /// <summary>
    /// Reference frame a wire position was encoded in. Travels with the state so
    /// the receiver decodes the correct field regardless of whether the parent
    /// identity reference has resolved yet, or whether a position transform is
    /// installed on the receiving peer.
    /// </summary>
    public enum RigidbodyPositionFrame : byte
    {
        /// <summary>Parent-local; the value lives in the <c>position</c> field.</summary>
        ParentLocal = 0,
        /// <summary>Peer-agnostic absolute (via a position transform); the value lives in <c>absolutePosition</c>.</summary>
        Absolute = 1,
        /// <summary>Raw Unity world space; the value lives in the <c>position</c> field.</summary>
        World = 2
    }

    public enum NetworkForceMode : byte
    {
        Force = 0,
        Impulse = 1,
        VelocityChange = 2,
        Acceleration = 5
    }

    public struct AppliedForce
    {
        public HalfVector3 force;
        /// <summary>Legacy Unity world-space application point, used without an origin converter.</summary>
        public CompressedVector3? position;
        public NetworkForceMode mode;
        public bool isTorque;
        /// <summary>Origin-invariant application point. When present, takes precedence over
        /// <see cref="position"/> and is decoded using the receiving peer's current origin.</summary>
        public double3? absolutePosition;
    }

    public struct RigidbodyStateData
    {
        /// <summary>Quantized position. Carries the value for the ParentLocal and
        /// World frames; default otherwise.</summary>
        public CompressedVector3 position;
        /// <summary>Absolute peer-agnostic position. Carries the value for the
        /// Absolute frame; default otherwise. Delta-packed, so it costs nothing
        /// on the legacy path.</summary>
        public double3 absolutePosition;
        /// <summary>Frame the position fields were encoded in. Decode keys on this
        /// rather than on parent-reference resolution or receiver-side state.</summary>
        public RigidbodyPositionFrame positionFrame;
        public PackedQuaternion rotation;
        public HalfVector3 linearVelocity;
        public HalfVector3 angularVelocity;
        public NetworkIdentity parent;
        /// <summary>True when <see cref="parent"/> is a soft-parent override the receiver should
        /// adopt as its own (vs the real Unity parent). Delta-packs away when unused.</summary>
        public bool isSoftParent;
        /// <summary>Capture time on the server's unscaled clock. A remote controller stamps its own
        /// clock and the server restamps it onto its clock before relaying, so every observer
        /// receives one timebase. Receivers map it onto their own clock so snapshot spacing
        /// reflects the send cadence instead of arrival timing. 0 means unstamped (legacy sender).</summary>
        public double time;
        /// <summary>Monotonic state order. Controllers assign source order and the server replaces it
        /// with canonical relay order. Zero is reserved for an authority anchor.</summary>
        public uint sequence;
        /// <summary>Canonical controller generation assigned by the server before relay.</summary>
        public uint authorityEpoch;
    }

    public struct RigidbodyTeleportData
    {
        public CompressedVector3 position;
        public double3 absolutePosition;
        public RigidbodyPositionFrame positionFrame;
        public PackedQuaternion rotation;
        public HalfVector3 linearVelocity;
        public HalfVector3 angularVelocity;
        public NetworkIdentity parent;
        public bool isSoftParent;
        public uint sequence;
        public uint authorityEpoch;
    }

    public struct RigidbodySettingsData
    {
        public Half mass;
        public Half drag;
        public Half angularDrag;
        public bool useGravity;
        public Half gravityScale;
        public bool isKinematic;
    }

    internal struct RigidbodyCorrectionData
    {
        public Component body;
        public Vector3 previousPosition;
        public Quaternion previousRotation;
        public Vector3 targetPosition;
        public Quaternion targetRotation;
        public Vector3 targetLinearVelocity;
        public Vector3 targetAngularVelocity;
        public float positionError;
        public float rotationError;
        public float drag;
        public float positionStrength;
        public float correctionRange;
        public float rotationStrength;
        public float hardSnapDistance;
        public float hardSnapAngle;
        public float acceptableRotationError;
        public bool useKinematicRotation;

        // Recovery already moved the body. A hard snap and a spring step are mutually exclusive.
        public readonly (bool snap, bool correct) SelectDefaultRotation(bool recovering)
        {
            if (recovering)
                return (false, false);
            if (useKinematicRotation)
                return (false, true);
            bool enabled = acceptableRotationError >= 0f;
            if (enabled && hardSnapAngle >= 0f && rotationError > hardSnapAngle)
                return (true, false);
            return (false, enabled && rotationError > acceptableRotationError);
        }
    }

    internal interface IRigidbodyCorrectionInstance
    {
        bool ShouldTeleport(in RigidbodyCorrectionData data);
        bool ShouldSnapRotation(in RigidbodyCorrectionData data);
        bool ShouldCorrectRotation(in RigidbodyCorrectionData data);
        void ApplyHardCorrection(in RigidbodyCorrectionData data);
        void ApplyPositionCorrection(in RigidbodyCorrectionData data);
        void ApplyRotationCorrection(in RigidbodyCorrectionData data);
        void OnReset(in RigidbodyCorrectionData data);
        void OnDespawned();
    }

    public abstract partial class NetworkRigidbodyBase : NetworkIdentity, ITick
    {
        [SerializeField, InspectorName("Authority")]
        private RigidbodyAuthoritySettings _authority = RigidbodyAuthoritySettings.Default;

        [SerializeField, InspectorName("Interpolation and Prediction")]
        private RigidbodyPlaybackSettings _smoothing = RigidbodyPlaybackSettings.Default;

        [SerializeField, InspectorName("Correction")]
        private RigidbodySpringSettings _spring = RigidbodySpringSettings.Default;

        [SerializeField, InspectorName("Hard Snap")]
        private RigidbodySnapSettings _snap = RigidbodySnapSettings.Default;

        [SerializeField, InspectorName("Stall Recovery")]
        private RigidbodyRecoverySettings _recovery = RigidbodyRecoverySettings.Default;

        [SerializeField, InspectorName("Sync")]
        private RigidbodySyncThresholds _thresholds = RigidbodySyncThresholds.Default;

        // Serialized only so existing prefabs keep their old data without being rewritten.
        // Parent-local velocity semantics are automatic and never branch on this value.
#pragma warning disable 0414
        [SerializeField, HideInInspector] private bool _syncVelocityRelativeToParent = true;
#pragma warning restore 0414

        protected abstract Component bodyComponent { get; }
        protected abstract Vector3 bodyPosition { get; set; }
        protected abstract Quaternion bodyRotation { get; set; }
        protected abstract Vector3 bodyLinearVelocity { get; set; }
        protected abstract Vector3 bodyAngularVelocity { get; set; }
        protected abstract float bodyMass { get; set; }
        protected abstract float bodyDrag { get; set; }
        protected abstract float bodyAngularDrag { get; set; }
        protected abstract bool bodyIsKinematic { get; set; }
        protected abstract bool bodyIsSleeping { get; }
        protected abstract bool bodyHasFrozenRotation { get; }
        protected abstract bool canApplyDynamicMotion { get; }
        protected abstract void MoveBodyPosition(Vector3 position);
        protected abstract void MoveBodyRotation(Quaternion rotation);
        protected abstract void AddBodyForce(Vector3 force, NetworkForceMode mode);
        protected abstract void AddBodyForceAtPosition(Vector3 force, Vector3 position, NetworkForceMode mode);
        protected abstract void AddBodyTorque(Vector3 torque, NetworkForceMode mode);
        protected abstract void ApplyBodyPositionSpring(Vector3 targetPosition, Vector3 targetLinearVelocity, float positionError, float positionStrength, float correctionRange);
        protected abstract void ApplyBodyRotationSpring(Quaternion targetRotation, Vector3 targetAngularVelocity, float rotationStrength, bool kinematic);
        protected abstract RigidbodySettingsData GetCurrentSettings();
        protected abstract void ApplySettings(in RigidbodySettingsData settings);
        protected abstract bool TryGetParentBody(Transform parent, out Transform bodyTransform, out Vector3 position, out Quaternion rotation);
        protected abstract bool TryGetParentBodyMotion(Transform parent, out Vector3 linearVelocity, out Vector3 angularVelocity, out Vector3 worldCenterOfMass);
        protected abstract void ClearParentBodyCache();
        protected abstract UnityEngine.Object settingsOverrideAsset { get; }
        internal abstract IRigidbodyCorrectionInstance CreateSettingsInstance();
        internal abstract void RaiseTeleportCorrection(in RigidbodyCorrectionData data);

        protected bool hasBody => bodyComponent;

        private const float MAX_HARD_SNAP_ANGLE = 175f;
        [NonSerialized] private RigidbodyPlayback _playback = RigidbodyPlayback.Create();
        [NonSerialized] private RigidbodySyncTarget _target = RigidbodySyncTarget.Create();
        [NonSerialized] private RigidbodySendState _send = RigidbodySendState.Create();
        [NonSerialized] private RigidbodyCorrectionState _correction = RigidbodyCorrectionState.Create();
        [NonSerialized] private RigidbodyParentBinding _parentBinding;

        // The generated serializer uses this nested type's full name.
        internal enum BufferSampleModeKind : byte
        {
            None,
            WaitingForValidPositionFrame,
            Single,
            ClampOld,
            Extrap,
            ExtrapClamped,
            Interp,
            InterpReparent,
            InvalidStateRejected
        }

        /// <summary>
        /// Process-wide fallback used when a NetworkRigidbody has no runtime override
        /// and no sibling component implementing <see cref="INetworkRigidbodyPositionTransform"/>.
        /// Default null preserves legacy wire behaviour.
        /// </summary>
        public static INetworkRigidbodyPositionTransform defaultPositionTransform { get; set; }

        private INetworkRigidbodyPositionTransform _positionTransform;
        private bool _positionTransformExplicit;

        internal static double clockSkewForTests;

        private static double clockNow => Time.unscaledTimeAsDouble + clockSkewForTests;

        protected override void OnInitializeModules()
        {
            base.OnInitializeModules();
            _ordering.ResetPeer();
            if (isServer)
                _ordering.InitializeServer(connectedController);
        }

        protected override void OnEarlySpawn()
        {
            base.OnEarlySpawn();
            ResolvePositionTransform();
        }

        protected override void OnSpawned()
        {
            base.OnSpawned();

            ResolvePositionTransform();

            _target = new ControllerSample(this).sync;
            _send.SetBaseline(_target.position, _target.rotation, _target.linearVelocity, _target.angularVelocity, _target.parent);
            _send.wasSettled = !hasBody || bodyIsKinematic || bodyIsSleeping || _target.IsSettled(_thresholds.velocityStopThreshold);

            _playback.diagnostics.RecordRaw(_target.position, _target.parent, _target.positionFrame);
            ClearBuffer();

            EnsureSettingsInstance();

            if (_parentBinding.soft && IsController(_authority.ownerAuth) && isActiveAndEnabled)
                SendCurrentState(forceReliable: true);
        }

        protected override void OnObserverAdded(PlayerID player)
        {
            if (!hasBody)
                return;

            if (!TryGetSendTarget(player, _authority.ownerAuth, out var target))
                return;

            var stateData = CaptureCurrentState();
            bool validatedServerAnchor = false;
            if (isServer && _ordering.TryGetLatest(out var latestState))
                stateData = latestState;
            else if (isServer)
            {
                if (!TryStampAndCacheServerAuthorityAnchor(ref stateData, "initial observer state"))
                    return;
                validatedServerAnchor = true;
            }

            if (!validatedServerAnchor && !_validator.ValidateSnapshot(this, in stateData, "initial observer state", incoming: false))
                return;

            SendInitialStateToObserver(target, stateData, GetCurrentSettings());
        }

        protected override void OnDespawned()
        {
            base.OnDespawned();
            DisposeSettingsInstance();
            _positionTransform = null;
            _positionTransformExplicit = false;
            _parentBinding.soft = null;
            ClearParentBodyCache();
            _send.ForgetSettings();
            _ordering.Reset();
        }

        protected override void OnOwnerChanged(PlayerID? oldOwner, PlayerID? newOwner, bool asServer)
        {
            base.OnOwnerChanged(oldOwner, newOwner, asServer);
            RecreateSettingsInstance();

            if (!isSpawned || !hasBody)
                return;

            if (!_authority.ownerAuth)
                return;

            if (asServer)
            {
                BroadcastServerAuthorityTransition(newOwner, oldOwner);
                return;
            }

            if (newOwner == localPlayer && !isServer)
            {
                AdoptControllerStateFromRigidbody();
                return;
            }

            if (oldOwner == localPlayer && newOwner != localPlayer)
            {
                ClearBuffer();
                _send.ResetForceSyncWindow();
            }
        }

        protected override void OnOwnerDisconnected(PlayerID ownerId)
        {
            base.OnOwnerDisconnected(ownerId);
            BroadcastServerAuthorityTransition(null, null);
        }

        protected override void OnOwnerReconnected(PlayerID ownerId)
        {
            base.OnOwnerReconnected(ownerId);
            BroadcastServerAuthorityTransition(ownerId, null);
        }

        private RigidbodyStateData CaptureTargetState()
        {
            if (!IsPositionFrameAvailable(_target.positionFrame, _target.parent))
                return CaptureCurrentState();

            var parentIdentity = _target.parent ? _target.parent.GetComponent<NetworkIdentity>() : null;
            var isSoft = parentIdentity && _parentBinding.soft == parentIdentity;

            return _target.Encode(parentIdentity, isSoft, clockNow);
        }

        private RigidbodyStateData CaptureCurrentState()
        {
            var sample = new ControllerSample(this);
            return sample.sync.Encode(sample.identity, sample.soft, clockNow);
        }

        private void AdoptControllerStateFromRigidbody()
        {
            var sample = new ControllerSample(this);
            _target = sample.sync;
            _send.SetBaseline(_target.position, _target.rotation, _target.linearVelocity, _target.angularVelocity, _target.parent);
            _playback.diagnostics.RecordRaw(_target.position, _target.parent, _target.positionFrame);
            ClearBuffer();

            if (!isActiveAndEnabled)
                return;

            var stateData = sample.sync.Encode(sample.identity, sample.soft, clockNow, _ordering.NextSourceSequence());
            if (_validator.ValidateSnapshot(this, in stateData, "controller adoption", incoming: false))
                SendStateToServer(stateData);
        }

        protected void EnsureSettingsInstance() => _correction.EnsureSettings(this, settingsOverrideAsset);

        protected void DisposeSettingsInstance() => _correction.ReleaseSettings();

        private protected void RecreateSettingsInstance()
        {
            DisposeSettingsInstance();
            EnsureSettingsInstance();
        }

        public void OnTick(float delta)
        {
            if (!isActiveAndEnabled)
                return;

            if (IsController(_authority.ownerAuth))
                SendCurrentState(forceReliable: false);
            else
                NonControllerTick();

            TickForceSyncWindow();
        }

        private void SendCurrentState(bool forceReliable)
        {
            if (!hasBody)
                return;

            var sample = new ControllerSample(this);
            if (!sample.finite)
            {
                _validator.ValidateLocal(this, in sample, forceReliable ? "state send" : "controller tick", out _);
                return;
            }

            if (!sample.ShouldSend(this, forceReliable, out bool reliable, out bool settled))
                return;

            if (!_validator.ValidateLocal(this, in sample, "state send", out bool kinematicTeleport))
                return;

            var sent = sample.sync;
            if (settled || kinematicTeleport)
                sent.linearVelocity = sent.angularVelocity = Vector3.zero;

            _target = sent;
            var stateData = sent.Encode(sample.identity, sample.soft, clockNow, _ordering.NextSourceSequence());
            if (!TryDispatchState(ref stateData, reliable))
                return;

            // A local RPC callback may already have changed the live target.
            _send.SetBaseline(sent.position, sent.rotation, sent.linearVelocity, sent.angularVelocity, sent.parent);
            _send.wasSettled = sent.IsSettled(_thresholds.velocityStopThreshold);
        }

        private bool TryDispatchState(ref RigidbodyStateData stateData, bool reliable)
        {
            if (!_validator.ValidateSnapshot(this, in stateData, reliable ? "reliable state" : "unreliable state", incoming: false))
                return false;

            if (isServer)
            {
                if (!_ordering.TryRelay(ref stateData))
                    return false;
                if (reliable)
                    SyncReliableState(stateData);
                else
                    SyncState(stateData);
            }
            else if (reliable)
            {
                SendReliableStateToServer(stateData);
            }
            else
            {
                SendStateToServer(stateData);
            }

            return true;
        }

        private void NonControllerTick()
        {
            if (_correction.hasPendingTeleport)
                return;

            SnapshotSampler.Tick(this);
        }

        private void FixedUpdate()
        {
            if (!isFullySpawned || IsController(_authority.ownerAuth) || _correction.hasPendingTeleport)
                return;

            if (!hasBody)
                return;

            if (!IsPositionFrameAvailable(_target.positionFrame, _target.parent))
            {
                _correction.lastReason = "Waiting for valid position frame";
                return;
            }
            // Keep non-finite converter output in the existing correction validation below.
            TryToWorldPosition(_target.position, _target.parent, _target.positionFrame, out var worldTargetPos);
            var ctx = ResolveCorrectionTarget(worldTargetPos);
            if (!TryGetCorrectionErrors(ref ctx))
                return;

            EnsureSettingsInstance();
            ctx.previousPosition = bodyPosition;
            ctx.previousRotation = bodyRotation;
            ConfigureCorrection(ref ctx);
            CorrectionSolver.Step(this, in ctx);
        }

        private float effectiveHardSnapAngle => _snap.hardSnapAngle < 0f ? _snap.hardSnapAngle : Mathf.Min(_snap.hardSnapAngle, MAX_HARD_SNAP_ANGLE);

        /// <summary>
        /// True when this receiver should follow the target rotation with MoveRotation instead of
        /// torque. In Auto, any constrained rotation axis means the rotation is authored by the
        /// controller rather than simulated, so torque can only ever lag behind it.
        /// </summary>
        private bool useKinematicRotationCorrection
        {
            get
            {
                switch (_spring.rotationCorrection)
                {
                    case RigidbodyRotationCorrection.Kinematic:
                        return true;
                    case RigidbodyRotationCorrection.Torque:
                        return false;
                    default:
                        return hasBody && bodyHasFrozenRotation;
                }
            }
        }

        private RigidbodyCorrectionData ResolveCorrectionTarget(Vector3 worldPosition)
        {
            return new RigidbodyCorrectionData
            {
                targetPosition = worldPosition,
                targetRotation = ToWorldRotation(_target.rotation, _target.parent),
                targetLinearVelocity = ToWorldLinearVelocity(_target.linearVelocity, _target.parent, worldPosition),
                targetAngularVelocity = ToWorldAngularVelocity(_target.angularVelocity, _target.parent)
            };
        }

        private void ConfigureCorrection(ref RigidbodyCorrectionData ctx)
        {
            ctx.body = bodyComponent;
            ctx.drag = bodyDrag;
            ctx.positionStrength = _spring.positionStrength;
            ctx.correctionRange = _spring.correctionRange;
            ctx.rotationStrength = _spring.rotationStrength;
            ctx.hardSnapDistance = _snap.hardSnapDistance;
            ctx.hardSnapAngle = effectiveHardSnapAngle;
            ctx.acceptableRotationError = _snap.acceptableRotationError;
            ctx.useKinematicRotation = useKinematicRotationCorrection;
        }

        private static Quaternion NormalizeQuaternion(Quaternion q) => NetworkRigidbodyMath.NormalizeQuaternion(q);

        #region Snapshot Buffer

        private void ClearBuffer() => _playback.Clear(ref _correction);

        private void PushSnapshot(RigidbodyStateData data, bool orderAlreadyAccepted = false)
        {
            if (!_validator.ValidateSnapshot(this, in data, "snapshot", incoming: true))
                return;

            if (!TryResolveReceivedParent(data.parent, data.positionFrame, out var parentTrs))
                return;

            if (!orderAlreadyAccepted && !TryAcceptStateOrder(data.authorityEpoch, data.sequence))
                return;

            ApplyReceivedSoftParent(data.parent, data.isSoftParent);

            _playback.Push(this, ref _correction, in data, parentTrs, clockNow);
        }

        #endregion

        #region Parent sync

        public bool syncParent => _authority.syncParent;
        public bool ownerAuth => _authority.ownerAuth;
        public new bool isController => IsController(_authority.ownerAuth);

        /// <summary>Configured sync space. Local is relative to the current parent, World is absolute.</summary>
        public RigidbodyTransformSpace space => _authority.space;

        /// <summary>Configured rotation correction mode. See <see cref="RigidbodyRotationCorrection"/>.</summary>
        public RigidbodyRotationCorrection rotationCorrection
        {
            get => _spring.rotationCorrection;
            set => _spring.rotationCorrection = value;
        }

        /// <summary>
        /// True when this receiver follows the synced rotation with MoveRotation rather than torque,
        /// after resolving <see cref="rotationCorrection"/> against the rigidbody's constraints.
        /// </summary>
        public bool isRotationKinematic => useKinematicRotationCorrection;

        /// <summary>
        /// Parent-frame velocity is now always relative to the parent motion. This compatibility
        /// property remains temporarily so existing integrations continue to compile.
        /// </summary>
        [Obsolete("Parent-relative velocity is automatic whenever NetworkRigidbody uses a parent-local position frame. This property no longer changes behaviour.")]
        public bool syncVelocityRelativeToParent
        {
            get => true;
            set { }
        }

        /// <summary>
        /// When enabled, position error used by correction and hard-snap decisions is
        /// measured in the active parent or soft-parent frame. The correction target remains world-space.
        /// </summary>
        public bool useParentFramePositionError
        {
            get => _authority.useParentFramePositionError;
            set => _authority.useParentFramePositionError = value;
        }

        /// <summary>
        /// Active soft-parent: the identity this rigidbody syncs relative to without being a
        /// Unity child of it, or null when the sync frame comes from <see cref="space"/> and the
        /// real Unity parent (legacy behaviour). See <see cref="SetSoftParent"/>.
        /// </summary>
        public NetworkIdentity softParent => _parentBinding.activeSoft;

        /// <summary>
        /// The assigned or received soft-parent instance, even when it is not currently spawned.
        /// Use <see cref="softParent"/> when only the active sync parent matters.
        /// </summary>
        public NetworkIdentity softParentInstance => _parentBinding.soft;

        /// <summary>
        /// Soft-parent this rigidbody to <paramref name="identity"/>: its position, rotation and
        /// velocity sync in that identity's local frame, exactly as if parented there, but the
        /// Unity transform is left untouched — no real reparenting, no hierarchy sync. Overrides
        /// <see cref="space"/> while active. Pass null (or call <see cref="ClearSoftParent"/>) to revert.
        /// Linear and angular velocity are always relative to the parent Rigidbody's motion while
        /// this parent-local frame is active, so they remain valid derivatives for interpolation and
        /// extrapolation. With no sync parent, position and velocity remain in world/absolute space.
        /// </summary>
        public void SetSoftParent(NetworkIdentity identity)
        {
            if (identity == this)
            {
                PurrLogger.LogWarning($"Cannot soft-parent {gameObject.name} to itself. Ignored.", this);
                return;
            }

            if (_parentBinding.soft == identity)
                return;

            if (isSpawned && !IsController(_authority.ownerAuth))
            {
                PurrLogger.LogWarning($"SetSoftParent called on {gameObject.name} from a non-controller. Ignored.", this);
                return;
            }

            _parentBinding.soft = identity;

            if (isSpawned && hasBody && isActiveAndEnabled)
                SendCurrentState(forceReliable: true);
        }

        /// <summary>Clears the soft-parent set via <see cref="SetSoftParent"/>, reverting to the <see cref="space"/>-derived frame.</summary>
        public void ClearSoftParent() => SetSoftParent(null);

        public void StartIgnoringParentChanges()
        {
            _parentBinding.ignoringChanges = true;
        }

        public void StopIgnoringParentChanges()
        {
            _parentBinding.ignoringChanges = false;
        }

        private void OnTransformParentChanged()
        {
            _parentBinding.Invalidate();

            if (!isSpawned)
                return;

            if (_parentBinding.ignoringChanges)
                return;

            if (!_authority.syncParent)
                return;

            if (networkManager.TryGetModule<HierarchyFactory>(isServer, out var factory) &&
                factory.TryGetHierarchy(sceneId, out var hierarchy))
            {
                hierarchy.OnParentChanged(this, transform.parent);
            }
        }

        #endregion

        #region Helpers

        /// <summary>
        /// Interpolation delay actually used for sampling. With <c>_smoothing.autoInterpolationDelay</c> the
        /// configured value is floored at one send interval, since below that the render time is
        /// past the newest snapshot on every frame and the receiver can only ever extrapolate.
        /// </summary>
        internal float interpolationDelay
        {
            get
            {
                if (!_smoothing.autoInterpolationDelay)
                    return _smoothing.interpolationDelay;

                var manager = networkManager;
                if (!manager || manager.tickRate <= 0)
                    return _smoothing.interpolationDelay;

                return Mathf.Max(_smoothing.interpolationDelay, 1f / manager.tickRate);
            }
        }

        private NetworkIdentity GetSyncParentIdentity() => GetSyncParentIdentity(out _);

        private NetworkIdentity GetSyncParentIdentity(out bool isSoft) =>
            _parentBinding.Resolve(this, _authority.space, out isSoft);

        private static double3 ToD3(Vector3 v) => new double3(v.x, v.y, v.z);
        private static Vector3 ToV3(double3 v) => new Vector3((float)v.x, (float)v.y, (float)v.z);

        private void GetParentPose(Transform parent, out Vector3 position, out Quaternion rotation)
        {
            if (!TryGetParentBody(parent, out var bodyTransform, out var parentBodyPosition, out var parentBodyRotation))
            {
                position = parent.position;
                rotation = parent.rotation;
                return;
            }

            if (bodyTransform == parent)
            {
                position = parentBodyPosition;
                rotation = parentBodyRotation;
                return;
            }

            var localRotation = Quaternion.Inverse(bodyTransform.rotation) * parent.rotation;
            var localPosition = bodyTransform.InverseTransformPoint(parent.position);
            rotation = parentBodyRotation * localRotation;
            position = parentBodyPosition + parentBodyRotation * Vector3.Scale(bodyTransform.lossyScale, localPosition);
        }

        private Vector3 ParentTransformPoint(Transform parent, Vector3 local)
        {
            GetParentPose(parent, out var position, out var rotation);
            return position + rotation * Vector3.Scale(parent.lossyScale, local);
        }

        private Vector3 ParentInverseTransformPoint(Transform parent, Vector3 world)
        {
            GetParentPose(parent, out var position, out var rotation);
            return NetworkRigidbodyFrameMath.InverseScale(
                Quaternion.Inverse(rotation) * (world - position),
                parent.lossyScale);
        }

        private Quaternion ParentRotation(Transform parent)
        {
            GetParentPose(parent, out _, out var rotation);
            return rotation;
        }

        /// <summary>Converts a Unity world-space position into the wire fields (unparented).</summary>
        private void WorldToWire(Vector3 worldPos, out CompressedVector3 wirePos, out double3 wireAbs, out RigidbodyPositionFrame frame)
        {
            if (_positionTransform != null)
            {
                wirePos = default;
                wireAbs = _positionTransform.ToAbsolute(this, worldPos);
                frame = RigidbodyPositionFrame.Absolute;
            }
            else
            {
                wirePos = worldPos;
                wireAbs = default;
                frame = RigidbodyPositionFrame.World;
            }
        }

        /// <summary>
        /// Decodes the wire fields of a received state into the sync frame, keyed
        /// purely on the encoded <paramref name="frame"/> so it never depends on
        /// the parent reference resolving or on receiver-side state.
        /// </summary>
        internal double3 ExtractSyncPosition(RigidbodyPositionFrame frame, CompressedVector3 wirePos, double3 wireAbs)
        {
            return frame == RigidbodyPositionFrame.Absolute ? wireAbs : ToD3(wirePos);
        }

        private void ApplyReceivedSoftParent(NetworkIdentity parent, bool isSoftParent)
        {
            _parentBinding.soft = isSoftParent ? parent : null;
        }

        /// <summary>
        /// A parent-local payload is usable only with its own resolved wire parent.
        /// Neither the previous soft parent nor the local hierarchy identifies an
        /// unresolved reference in a new packet. Wait for a subsequent valid state.
        /// </summary>
        private static bool TryResolveReceivedParent(NetworkIdentity wireParent, RigidbodyPositionFrame frame, out Transform parent)
        {
            parent = frame == RigidbodyPositionFrame.ParentLocal && wireParent ? wireParent.transform : null;
            return IsPositionFrameAvailable(frame, parent);
        }

        internal static bool IsPositionFrameAvailable(RigidbodyPositionFrame frame, Transform parent)
        {
            return frame == RigidbodyPositionFrame.ParentLocal ? parent :
                frame == RigidbodyPositionFrame.Absolute || frame == RigidbodyPositionFrame.World;
        }

        private RigidbodyPositionFrame GetPositionFrame(Transform parent)
        {
            return parent ? RigidbodyPositionFrame.ParentLocal :
                _positionTransform != null ? RigidbodyPositionFrame.Absolute : RigidbodyPositionFrame.World;
        }

        /// <summary>Converts an unparented Unity world-space position into the sync frame.</summary>
        private double3 WorldToSyncNoParent(Vector3 worldPos)
        {
            if (_positionTransform != null)
                return _positionTransform.ToAbsolute(this, worldPos);
            return ToD3(worldPos);
        }

        /// <summary>
        /// Decodes the explicit frame; a missing parent must never turn its local
        /// offset into an absolute/world position. Raw World payloads bypass drivers.
        /// </summary>
        private bool TryToWorldPosition(double3 pos, Transform parent, RigidbodyPositionFrame frame, out Vector3 worldPosition)
        {
            worldPosition = default;
            if (!IsPositionFrameAvailable(frame, parent))
                return false;

            worldPosition = frame == RigidbodyPositionFrame.ParentLocal
                ? ParentTransformPoint(parent, ToV3(pos))
                : frame == RigidbodyPositionFrame.Absolute && _positionTransform != null
                    ? _positionTransform.ToLocal(this, pos)
                    : ToV3(pos);
            return IsFinite(worldPosition);
        }

        private float GetPositionError(Vector3 worldTargetPos)
        {
            if (_authority.useParentFramePositionError && _target.parent)
            {
                Vector3 localCurrent = ParentInverseTransformPoint(_target.parent, bodyPosition);
                return Vector3.Distance(localCurrent, ToV3(_target.position));
            }

            return Vector3.Distance(bodyPosition, worldTargetPos);
        }

        private Quaternion ToWorldRotation(Quaternion rot, Transform parent)
        {
            return parent ? ParentRotation(parent) * rot : rot;
        }

        private Vector3 ToWorldLinearVelocity(Vector3 v, Transform parent, Vector3 worldPoint)
        {
            if (!parent)
                return v;

            GetParentPose(parent, out _, out var parentRotation);
            return NetworkRigidbodyFrameMath.ToWorldLinearVelocity(
                v,
                GetParentPointVelocity(parent, worldPoint),
                parentRotation,
                parent.lossyScale);
        }

        private Vector3 ToWorldAngularVelocity(Vector3 v, Transform parent)
        {
            if (!parent)
                return v;

            return NetworkRigidbodyFrameMath.ToWorldAngularVelocity(
                v,
                GetParentAngularVelocity(parent),
                ParentRotation(parent));
        }

        private Vector3 GetParentPointVelocity(Transform parent, Vector3 worldPoint)
        {
            if (!parent || !TryGetParentBodyMotion(parent, out var linear, out var angular, out var centerOfMass))
                return Vector3.zero;

            return NetworkRigidbodyFrameMath.GetPointVelocity(linear, angular, centerOfMass, worldPoint);
        }

        private Vector3 GetParentAngularVelocity(Transform parent)
        {
            return parent && TryGetParentBodyMotion(parent, out _, out var angular, out _)
                ? angular
                : Vector3.zero;
        }

        /// <summary>
        /// Broadcasts the rigidbody settings only when they differ from what was last put on the
        /// wire. Compared against the last broadcast rather than the live rigidbody so a local
        /// write from outside this component cannot suppress a needed broadcast, while code that
        /// re-asserts the same value every frame no longer floods the reliable channel.
        /// </summary>
        protected void SyncSettingsIfChanged()
        {
            if (!hasBody)
                return;

            if (!IsController(_authority.ownerAuth) || !isActiveAndEnabled)
                return;

            var settings = GetCurrentSettings();
            if (_send.TryRecordSettings(in settings))
                SyncSettings(settings);
        }

        private void ApplyForce(AppliedForce force)
        {
            if (!hasBody)
                return;

            if (force.isTorque)
                AddBodyTorque(force.force, force.mode);
            else if (force.absolutePosition.HasValue || force.position.HasValue)
            {
                if (TryResolveForcePosition(in force, out var position))
                    AddBodyForceAtPosition(force.force, position, force.mode);
                else
                    PurrLogger.LogError(
                        $"Rejected {GetType().Name} force because its application point could not be decoded. " +
                        "Absolute positions require an INetworkRigidbodyPositionTransform, and decoded positions must be finite.", this);
            }
            else
                AddBodyForce(force.force, force.mode);
        }

        #endregion

        #region Public API

        internal IRigidbodyCorrectionInstance settingsInstanceInternal => _correction.settingsInstance;

        /// <summary>
        /// Active position transform for this rigidbody, or null when positions
        /// travel on the wire in this peer's own Unity world space (legacy behaviour).
        /// </summary>
        public INetworkRigidbodyPositionTransform positionTransform => _positionTransform;

        /// <summary>
        /// Install a position transform at runtime, overriding any sibling component
        /// or static default. Pass null to fall back to the resolution chain on the
        /// next spawn.
        /// </summary>
        public void SetPositionTransform(INetworkRigidbodyPositionTransform transform)
        {
            _positionTransform = transform;
            _positionTransformExplicit = transform != null;
        }

        private void ResolvePositionTransform()
        {
            if (_positionTransformExplicit)
                return;

            var sibling = GetComponent<INetworkRigidbodyPositionTransform>();
            _positionTransform = sibling ?? defaultPositionTransform;
        }

        public float mass
        {
            get => hasBody ? bodyMass : 0f;
            set
            {
                if (!hasBody)
                    return;
                bodyMass = value;
                SyncSettingsIfChanged();
            }
        }

        public float drag
        {
            get => hasBody ? bodyDrag : 0f;
            set
            {
                if (!hasBody)
                    return;
                bodyDrag = value;
                SyncSettingsIfChanged();
            }
        }

        public float linearDamping
        {
            get => drag;
            set => drag = value;
        }

        public float angularDrag
        {
            get => hasBody ? bodyAngularDrag : 0f;
            set
            {
                if (!hasBody)
                    return;
                bodyAngularDrag = value;
                SyncSettingsIfChanged();
            }
        }

        public float angularDamping
        {
            get => angularDrag;
            set => angularDrag = value;
        }

        public bool isKinematic
        {
            get => hasBody && bodyIsKinematic;
            set
            {
                if (!hasBody)
                    return;
                bodyIsKinematic = value;
                SyncSettingsIfChanged();
            }
        }

        protected void AddForceInternal(Vector3 force, NetworkForceMode mode)
        {
            if (!isSpawned || !hasBody)
                return;

            if (IsController(_authority.ownerAuth))
                AddBodyForce(force, mode);
            else if (isActiveAndEnabled)
                BroadcastForce(new AppliedForce { force = force, mode = mode });
        }

        protected void AddForceAtPositionInternal(Vector3 force, Vector3 position, NetworkForceMode mode)
        {
            if (!isSpawned || !hasBody)
                return;

            if (IsController(_authority.ownerAuth))
                AddBodyForceAtPosition(force, position, mode);
            else if (isActiveAndEnabled)
                BroadcastForce(EncodeForceAtPosition(force, position, mode));
        }

        protected void AddTorqueInternal(Vector3 torque, NetworkForceMode mode)
        {
            if (!isSpawned || !hasBody)
                return;

            if (IsController(_authority.ownerAuth))
                AddBodyTorque(torque, mode);
            else if (isActiveAndEnabled)
                BroadcastForce(new AppliedForce { force = torque, mode = mode, isTorque = true });
        }

        /// <summary>
        /// Instantly teleports the local rigidbody to a new position and rotation, zeroing its
        /// linear and angular velocity, clearing the interpolation buffer, and syncing the teleport.
        /// A non-controller also forwards a teleport request to the controller. Use this for respawns, portals,
        /// or any instant repositioning. For regular physics movement, use position/rotation
        /// setters, MovePosition/MoveRotation, or AddForce instead.
        /// </summary>
        public void TeleportTo(Vector3 position, Quaternion rotation)
        {
            if (!hasBody)
                return;

            var sample = ApplyLocalTeleport(position, rotation);

            if (IsController(_authority.ownerAuth))
            {
                if (isActiveAndEnabled)
                    BroadcastTeleport(in sample);
            }
            else if (isActiveAndEnabled)
            {
                WorldToWire(position, out var wirePos, out var wireAbs, out var wireFrame);
                RequestTeleport(wirePos, wireAbs, wireFrame, rotation);
            }
        }

        /// <summary>
        /// Instantly teleports the rigidbody to a new position, clearing the interpolation
        /// buffer and syncing the teleport. Preserves current rotation and zeros the local
        /// rigidbody's linear and angular velocity, as the position-and-rotation overload does.
        /// </summary>
        public void TeleportTo(Vector3 position)
        {
            if (!hasBody)
                return;
            TeleportTo(position, bodyRotation);
        }

        /// <summary>
        /// Locally repositions the rigidbody and resets all interpolation/correction state
        /// (target pose, lastSynced mirrors, snapshot buffer) without sending any RPCs.
        /// Zeros the rigidbody's linear and angular velocity.
        /// Use this when the caller is already handling network sync separately, or to fix
        /// up a single peer's view (e.g. a late-joining client snapping to a known pose).
        /// </summary>
        public void TeleportLocal(Vector3 position, Quaternion rotation)
        {
            if (!hasBody)
                return;

            ApplyLocalTeleport(position, rotation);
        }

        /// <summary>
        /// Locally repositions the rigidbody and resets interpolation/correction state without
        /// sending any RPCs. Preserves current rotation and zeros linear and angular velocity.
        /// </summary>
        public void TeleportLocal(Vector3 position)
        {
            if (!hasBody)
                return;
            TeleportLocal(position, bodyRotation);
        }

        private ControllerSample ApplyLocalTeleport(Vector3 position, Quaternion rotation)
        {
            bodyPosition = position;
            bodyRotation = rotation;
            bodyLinearVelocity = Vector3.zero;
            bodyAngularVelocity = Vector3.zero;

            var sample = new ControllerSample(this);
            _target = sample.sync;
            _send.SetBaseline(_target.position, _target.rotation, _target.linearVelocity, _target.angularVelocity, _target.parent);
            _send.wasSettled = _target.IsSettled(_thresholds.velocityStopThreshold);

            ClearBuffer();
            return sample;
        }

        /// <summary>
        /// True while a force-sync window is active. The controller uses it to bypass
        /// change-threshold gating on outgoing state; receivers can query it from their
        /// correction code (e.g. to bypass weak-axis logic) for the duration.
        /// </summary>
        public bool isInForceSyncWindow
        {
            get
            {
                if (_send.forceSyncOneShot)
                    return true;
                return clockNow < _send.forceSyncWindowEndTime;
            }
        }

        /// <summary>Seconds remaining in the active force-sync window, or 0 if inactive / one-shot.</summary>
        public float forceSyncWindowRemaining
        {
            get
            {
                if (_send.forceSyncOneShot || _send.forceSyncWindowEndTime <= 0)
                    return 0f;
                return Mathf.Max(0f, (float)(_send.forceSyncWindowEndTime - clockNow));
            }
        }

        /// <summary>Fired when <see cref="isInForceSyncWindow"/> transitions from false to true.</summary>
        public event Action onForceSyncWindowOpened;

        /// <summary>Fired when <see cref="isInForceSyncWindow"/> transitions from true to false.</summary>
        public event Action onForceSyncWindowClosed;

        /// <summary>
        /// Opens a force-sync window. While the window is open, the controller bypasses
        /// the change thresholds and ships state every tick, and observers can query
        /// <see cref="isInForceSyncWindow"/> to adjust local correction behaviour.
        /// Opening the window also sends the current state reliably once.
        /// </summary>
        /// <param name="seconds">Window duration in seconds. Pass -1 (default) for a one-tick window.</param>
        public void ForceSyncFor(float seconds = -1f)
        {
            if (!isSpawned)
                return;

            if (!IsController(_authority.ownerAuth))
            {
                PurrLogger.LogWarning($"ForceSyncFor called on {gameObject.name} from a non-controller. Ignored.", this);
                return;
            }

            OpenForceSyncWindowLocal(seconds);

            if (isActiveAndEnabled)
            {
                SyncForceSyncWindow(seconds);
                SendCurrentState(forceReliable: true);
            }
        }

        private void OpenForceSyncWindowLocal(float seconds)
        {
            bool wasOpen = isInForceSyncWindow;

            if (seconds < 0f)
                _send.forceSyncOneShot = true;
            else
                _send.ExtendForceSyncWindow(clockNow + seconds);

            bool isOpen = isInForceSyncWindow;
            if (!wasOpen && isOpen)
                onForceSyncWindowOpened?.Invoke();
            _send.wasInForceSyncWindow = isOpen;
        }

        private void TickForceSyncWindow()
        {
            bool wasOpen = _send.wasInForceSyncWindow;

            if (_send.forceSyncOneShot)
                _send.forceSyncOneShot = false;

            bool isOpen = isInForceSyncWindow;

            if (wasOpen && !isOpen)
                onForceSyncWindowClosed?.Invoke();

            _send.wasInForceSyncWindow = isOpen;
        }

        #endregion

        #region RPCs

        [TargetRpc(channel: Channel.ReliableOrdered, deltaPacked: true)]
        private void SendInitialStateToObserver(PlayerID player, RigidbodyStateData data, RigidbodySettingsData settings)
        {
            if (IsController(_authority.ownerAuth))
                return;

            if (!hasBody)
                return;

            if (!_validator.ValidateSnapshot(this, in data, "initial observer state", incoming: true))
                return;

            ApplySettings(in settings);

            // Settings remain usable even if this first pose arrives before its parent.
            if (!TryResolveReceivedParent(data.parent, data.positionFrame, out var parentTrs))
                return;
            var syncPos = ExtractSyncPosition(data.positionFrame, data.position, data.absolutePosition);
            if (!TryToWorldPosition(syncPos, parentTrs, data.positionFrame, out var worldPos))
                return;

            if (!TryAcceptStateOrder(data.authorityEpoch, data.sequence))
                return;

            ApplyReceivedSoftParent(data.parent, data.isSoftParent);

            bodyPosition = worldPos;
            bodyRotation = NormalizeQuaternion(ToWorldRotation(data.rotation, parentTrs));
            bodyLinearVelocity = ToWorldLinearVelocity(data.linearVelocity, parentTrs, worldPos);
            bodyAngularVelocity = ToWorldAngularVelocity(data.angularVelocity, parentTrs);

            AdoptReceivedBaseline(in data, syncPos, parentTrs);
        }

        [TargetRpc(channel: Channel.ReliableOrdered, deltaPacked: true)]
        private void SendHandoffState(PlayerID player, RigidbodyStateData data)
        {
            if (IsController(_authority.ownerAuth))
                return;

            if (!hasBody)
                return;

            if (!_validator.ValidateSnapshot(this, in data, "ownership handoff", incoming: true))
                return;

            if (!TryResolveReceivedParent(data.parent, data.positionFrame, out var parentTrs))
                return;

            if (!TryAcceptStateOrder(data.authorityEpoch, data.sequence))
                return;

            ApplyReceivedSoftParent(data.parent, data.isSoftParent);

            var syncPos = ExtractSyncPosition(data.positionFrame, data.position, data.absolutePosition);

            AdoptReceivedBaseline(in data, syncPos, parentTrs);
        }

        private void AdoptReceivedBaseline(in RigidbodyStateData data, double3 syncPos, Transform parentTrs)
        {
            _target.Set(syncPos, data.rotation, data.linearVelocity, data.angularVelocity, parentTrs, data.positionFrame);
            _send.SetBaseline(syncPos, data.rotation, data.linearVelocity, data.angularVelocity, parentTrs);
            _send.wasSettled = _target.IsSettled(_thresholds.velocityStopThreshold);

            ClearBuffer();
            PushSnapshot(data, true);
        }

        [ObserversRpc(channel: Channel.Unreliable, deltaPacked: true, runLocally: true)]
        private void SyncState(RigidbodyStateData data)
        {
            if (IsController(_authority.ownerAuth))
                return;

            PushSnapshot(data);
        }

        [ServerRpc(channel: Channel.Unreliable, deltaPacked: true)]
        private void SendStateToServer(RigidbodyStateData data, RPCInfo info = default)
        {
            if (TryRelayControllerState(ref data, in info, "server receive"))
                SyncState(data);
        }

        [ObserversRpc(channel: Channel.ReliableOrdered, deltaPacked: true, runLocally: true)]
        private void SyncReliableState(RigidbodyStateData data)
        {
            if (IsController(_authority.ownerAuth))
                return;

            PushSnapshot(data);
        }

        [ServerRpc(channel: Channel.ReliableOrdered, deltaPacked: true)]
        private void SendReliableStateToServer(RigidbodyStateData data, RPCInfo info = default)
        {
            if (TryRelayControllerState(ref data, in info, "reliable server receive"))
                SyncReliableState(data);
        }

        [ObserversRpc(runLocally: true, channel: Channel.Unreliable)]
        private void BroadcastForce(AppliedForce force)
        {
            ApplyForce(force);
        }

        [ObserversRpc(excludeOwner: true, channel: Channel.Unreliable)]
        private void BroadcastForceToOthers(AppliedForce force)
        {
            ApplyForce(force);
        }

        [ObserversRpc(deltaPacked: true, runLocally: true)]
        private void Teleport(RigidbodyTeleportData data)
        {
            ReceiveTeleport(in data);
        }

        private void ReceiveTeleport(in RigidbodyTeleportData data)
        {
            if (IsController(_authority.ownerAuth))
                return;

            if (!hasBody)
                return;

            if (!TryResolveReceivedParent(data.parent, data.positionFrame, out var parentTrs))
                return;
            var syncPos = ExtractSyncPosition(data.positionFrame, data.position, data.absolutePosition);
            if (!TryToWorldPosition(syncPos, parentTrs, data.positionFrame, out var worldPos))
                return;

            TryAcceptStateOrder(data.authorityEpoch, data.sequence);

            var previousPosition = bodyPosition;
            var previousRotation = bodyRotation;

            _correction.lastReason = "Teleport";
            _correction.hasPendingTeleport = true;

            ApplyReceivedSoftParent(data.parent, data.isSoftParent);

            bodyPosition = worldPos;
            bodyRotation = NormalizeQuaternion(ToWorldRotation(data.rotation, parentTrs));
            bodyLinearVelocity = ToWorldLinearVelocity(data.linearVelocity, parentTrs, worldPos);
            bodyAngularVelocity = ToWorldAngularVelocity(data.angularVelocity, parentTrs);

            _target.Set(syncPos, data.rotation, data.linearVelocity, data.angularVelocity, parentTrs, data.positionFrame);

            ClearBuffer();
            _correction.hasPendingTeleport = false;

            if (_correction.settingsInstance != null)
            {
                var ctx = ResolveCorrectionTarget(worldPos);
                ctx.previousPosition = previousPosition;
                ctx.previousRotation = previousRotation;
                ConfigureCorrection(ref ctx);
                _correction.settingsInstance.OnReset(in ctx);
            }
        }

        [ServerRpc(deltaPacked: true)]
        private void SyncSettings(RigidbodySettingsData data)
        {
            SyncSettings_Internal(data);
            SyncSettings_Observer(data);
        }

        [ObserversRpc(bufferLast: true, excludeSender: true)]
        private void SyncSettings_Observer(RigidbodySettingsData data)
        {
            SyncSettings_Internal(data);
        }

        private void SyncSettings_Internal(RigidbodySettingsData data)
        {
            if (IsController(_authority.ownerAuth))
                return;

            if (!hasBody)
                return;

            ApplySettings(in data);
        }

        [ServerRpc(requireOwnership: false, deltaPacked: true)]
        private void RequestTeleport(CompressedVector3 position, double3 absolutePosition, RigidbodyPositionFrame frame, PackedQuaternion rotation)
        {
            if (_authority.ownerAuth && owner.HasValue)
            {
                // position stays in the peer-agnostic wire frame; the owner converts it.
                ForwardTeleportRequest(owner.Value, position, absolutePosition, frame, rotation);
                return;
            }

            if (!hasBody)
                return;

            if (!TryToWorldPosition(ExtractSyncPosition(frame, position, absolutePosition), null, frame, out var worldPosition))
                return;
            bodyPosition = worldPosition;
            bodyRotation = rotation;
            BroadcastTeleport(new ControllerSample(this));
        }

        [TargetRpc(deltaPacked: true)]
        private void ForwardTeleportRequest(PlayerID target, CompressedVector3 position, double3 absolutePosition, RigidbodyPositionFrame frame, PackedQuaternion rotation)
        {
            if (!hasBody)
                return;

            if (!TryToWorldPosition(ExtractSyncPosition(frame, position, absolutePosition), null, frame, out var worldPosition))
                return;
            bodyPosition = worldPosition;
            bodyRotation = rotation;
            BroadcastTeleport(new ControllerSample(this));
        }

        private void BroadcastTeleport(in ControllerSample sample)
        {
            var capture = sample.sync.Encode(sample.identity, sample.soft, clockNow);
            var data = new RigidbodyTeleportData
            {
                position = capture.position,
                absolutePosition = capture.absolutePosition,
                positionFrame = capture.positionFrame,
                rotation = capture.rotation,
                linearVelocity = capture.linearVelocity,
                angularVelocity = capture.angularVelocity,
                parent = capture.parent,
                isSoftParent = capture.isSoftParent,
                sequence = _ordering.NextSourceSequence()
            };

            if (!isServer)
            {
                SendTeleportToServer(data);
                return;
            }

            _ordering.StampTeleport(ref data);
            Teleport(data);
        }

        [ServerRpc(deltaPacked: true)]
        private void SendTeleportToServer(RigidbodyTeleportData data, RPCInfo info = default)
        {
            if (!IsCurrentControllerSender(info))
                return;

            _ordering.StampTeleport(ref data);
            Teleport(data);
        }

        [ServerRpc(channel: Channel.ReliableOrdered)]
        private void SyncForceSyncWindow(float seconds)
        {
            SyncForceSyncWindow_Internal(seconds);
            SyncForceSyncWindow_Observer(seconds);
        }

        [ObserversRpc(channel: Channel.ReliableOrdered, excludeSender: true)]
        private void SyncForceSyncWindow_Observer(float seconds)
        {
            SyncForceSyncWindow_Internal(seconds);
        }

        private void SyncForceSyncWindow_Internal(float seconds)
        {
            if (IsController(_authority.ownerAuth))
                return;

            OpenForceSyncWindowLocal(seconds);
        }

        #endregion
    }
}
