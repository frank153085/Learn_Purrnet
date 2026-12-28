using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Utils;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet
{
    [AddComponentMenu("PurrNet/Network Reflection")]
    public partial class NetworkReflection : NetworkIdentity, ITick
    {
        [PurrDocs("plug-n-play-components/network-reflection-auto-sync")]
        [Tooltip("The behaviour to track")]
        [SerializeField, HideInInspector]
        Object _trackedBehaviour;

        [Tooltip("The fields/properties to track and sync on the behaviour")] [SerializeField, HideInInspector]
        List<ReflectionData> _trackedFields;

        [Tooltip("Methods to expose as RPCs on the behaviour")] [SerializeField, HideInInspector]
        List<ReflectionMethodData> _trackedMethods;

        [Tooltip(
            "If true the owner has authority over this animator, if no owner is set it is controlled by the server")]
        [SerializeField, HideInInspector]
        private bool _ownerAuth = true;

        [System.NonSerialized] private ReflectedValue[] _reflectedValues;

        /// <summary>
        /// The type of the tracked behaviour
        /// </summary>
        public Type trackedType => _trackedBehaviour ? _trackedBehaviour.GetType() : null;

        private Object _boundTarget;
        private bool _missingTarget;

        /// <summary>
        /// The fields/properties to track and sync on the behaviour
        /// </summary>
        public List<ReflectionData> trackedFields
        {
            get => _trackedFields;
            set
            {
                _trackedFields = value;
                ReleaseTracking();
            }
        }

        /// <summary>
        /// The methods to expose as RPCs on the behaviour
        /// </summary>
        public List<ReflectionMethodData> trackedMethods
        {
            get => _trackedMethods;
            set
            {
                _trackedMethods = value;
                ReleaseTracking();
            }
        }

        /// <summary>
        /// The tracked behaviour instance
        /// </summary>
        public Object trackedBehaviour => _trackedBehaviour;

        private void Awake() => EnsureTracking();

        protected override void OnEarlySpawn() => EnsureTracking();

        protected override void OnDespawned() => ReleaseTracking();

        protected override void OnPoolReset() => ReleaseTracking();

        private void ReleaseTracking()
        {
            ClearMethodTracking();
            _reflectedValues = null;
            _boundTarget = null;
        }

        private bool EnsureTracking()
        {
            if (_boundTarget && ReferenceEquals(_boundTarget, _trackedBehaviour))
                return true;

            ReleaseTracking();
            if (!_trackedBehaviour)
            {
                if (!_missingTarget)
                    PurrLogger.LogError("Tracked behaviour is null, aborting", this);
                _missingTarget = true;
                return false;
            }

            _missingTarget = false;
            _boundTarget = _trackedBehaviour;
            // Keep invalid entries in place. Inspector indices are also RPC indices.
            _reflectedValues = new ReflectedValue[_trackedFields?.Count ?? 0];
            for (var i = 0; i < _reflectedValues.Length; i++)
                _reflectedValues[i] = new ReflectedValue(_boundTarget, _trackedFields[i]);

            InitMethodTracking();
            return true;
        }

        protected override void OnObserversAdded(IReadOnlyList<PlayerID> players, bool isSpawner)
        {
            if (players.Count == 0 || !EnsureTracking()) return;

            // The existing wire format broadcasts the snapshot. Send once per group
            // and consume any value change that would otherwise repeat on the next tick.
            var values = _reflectedValues;
            for (var i = 0; i < values.Length && values == _reflectedValues; i++)
            {
                if (values[i].TrySample(out var value) && values == _reflectedValues)
                    SendMemberUpdate(i, value);
            }
        }

        public void OnTick(float delta)
        {
            if (!IsController(_ownerAuth) || !EnsureTracking()) return;

            var values = _reflectedValues;
            for (var i = 0; i < values.Length && values == _reflectedValues; i++)
            {
                if (values[i].Update() && values == _reflectedValues)
                    SendMemberUpdate(i, values[i].lastValue);
            }
        }

        private void SendMemberUpdate(int index, object data)
        {
            if (isServer)
                ObserversRpc(index, data);
            else ForwardThroughServer(index, data);
        }

        [ServerRpc]
        private void ForwardThroughServer(int index, object data)
        {
            // A dedicated server also needs this value for later observers.
            if (_ownerAuth && ApplyMember(index, data))
                ObserversRpc(index, data);
        }

        [ObserversRpc]
        private void ObserversRpc(int index, object value)
        {
            if (!IsController(_ownerAuth))
                ApplyMember(index, value);
        }

        private bool ApplyMember(int index, object value)
        {
            if (!EnsureTracking()) return false;
            if (index < 0 || index >= _reflectedValues.Length)
            {
                PurrLogger.LogError($"Invalid index {index} on {name}", this);
                return false;
            }

            return _reflectedValues[index].SetValue(value);
        }
    }
}
