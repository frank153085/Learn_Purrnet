using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine;

namespace PurrNet
{
    /// <summary>
    /// Will automatically sync a value from client to server, so the server can utilize it. Automatically filters away multiple entries of the same value.
    /// </summary>
    /// <typeparam name="T">Type to sync to the server</typeparam>
    [Serializable]
    public partial class SyncInput<T> : NetworkModule, ITick, ISerializationCallbackReceiver where T : unmanaged, IEquatable<T>
    {
        public SyncInput(T defaultValue = default, float hostPing = 0f)
        {
            _value = defaultValue;
            _initialValue = defaultValue;
            _queuedHostValue = defaultValue;
            _simulatedHostPing = hostPing;
        }

        [SerializeField, PurrLock] private T _value;

        [SerializeField, HideInInspector] private T _initialValue;

        [Tooltip("Simulated ping in ms. This is only for the host to simulate a ping delay.")]
        [SerializeField, PurrLock] private float _simulatedHostPing;

        private int _lastReceivedId;
        private int _currentId;
        private int _lastAckId;
        private bool _isDirty;
        private T _queuedHostValue;

        private readonly Queue<PendingInput> _pendingHostInputs = new();

        public delegate void OnChangedDelegate(T newInput);

        /// <summary>
        /// Called back every time the server receives a value change
        /// </summary>
        public event OnChangedDelegate onChanged;

        /// <summary>
        /// Called back every time the value has been marked as dirty and sent to the server.
        /// </summary>
        public event Action onSentData;

        /// <summary>
        /// The current value of the SyncInput.
        /// </summary>
        public T value
        {
            get => _value;
            set
            {
                if (!IsController(true)) {
                    if(parent)
                        PurrLogger.LogError($"Only the controller can set the value of SyncInput. | {parent.gameObject.name}", parent);
                    else if(isSpawned)
                        PurrLogger.LogError($"Only the controller can set the value of SyncInput.");
                    return;
                }
                if ((isHost ? _queuedHostValue : _value).Equals(value)) return;

                if (isHost)
                    _queuedHostValue = value;
                else
                    _value = value;

                SetDirty();
            }
        }

        /// <summary>
        /// Ping in ms
        /// </summary>
        public float simulatedHostPing
        {
            get => _simulatedHostPing;
            set
            {
                if (!isServer)
                {
                    PurrLogger.LogWarning($"Only the server can set the simulated host ping. | IsSpawned: {isSpawned} | IsServer: {isServer}", parent);
                    return;
                }

                if (value < 0)
                    value = 0;
                _simulatedHostPing = value;
            }
        }

        public override void OnPoolReset()
        {
            onChanged = null;
            onSentData = null;
            ResetInput();
        }

        public override void OnDespawned() => ResetInput();

        public override void OnOwnerChanged(PlayerID? oldOwner, PlayerID? newOwner, bool isSpawnEvent, bool asServer)
        {
            if (oldOwner != newOwner && !isSpawnEvent) ResetInput();
        }

        private void ResetInput()
        {
            _value = _initialValue;
            _lastReceivedId = 0;
            _currentId = 0;
            _lastAckId = 0;
            _isDirty = false;
            _queuedHostValue = _initialValue;
            _pendingHostInputs.Clear();
        }

        public void OnBeforeSerialize()
        {
        }

        public void OnAfterDeserialize()
        {
            _initialValue = _value;
            _queuedHostValue = _value;
        }

        public void SetDirty() => _isDirty = true;

        public void OnTick(float delta)
        {
            if (!IsController(true))
                return;

            if (isHost)
            {
                if (_isDirty)
                {
                    _isDirty = false;
                    _pendingHostInputs.Enqueue(new PendingInput
                    {
                        value = _queuedHostValue,
                        timeSent = Time.unscaledTime
                    });
                    onSentData?.Invoke();
                }
                ProcessPendingHostInputs();
                return;
            }

            if (!TryGetInput(out var id, out bool firstSend)) return;
            SendInputServerRpc(_value, id);
            if (firstSend) onSentData?.Invoke();
        }

        // Each input is a complete sample. Only the newest unacknowledged sample needs retrying.
        internal bool TryGetInput(out int id, out bool firstSend)
        {
            firstSend = _isDirty;
            if (_isDirty) _currentId = unchecked(_currentId + 1);
            _isDirty = false;
            id = _currentId;
            return id != _lastAckId;
        }

        private void ProcessPendingHostInputs()
        {
            float delay = _simulatedHostPing * 0.001f;
            float now = Time.unscaledTime;

            while (_pendingHostInputs.Count > 0)
            {
                var input = _pendingHostInputs.Peek();
                if (now < input.timeSent + delay)
                    break;
                ApplyInput(_pendingHostInputs.Dequeue().value);
            }
        }

        private void ApplyInput(T next)
        {
            if (_value.Equals(next)) return;
            _value = next;
            onChanged?.Invoke(next);
        }

        [ServerRpc(channel: Channel.Unreliable, immediate:true)]
        private void SendInputServerRpc(T value, int id, RPCInfo info = default)
        {
            // A lost acknowledgement must still be recoverable through a repeated sample.
            Acknowledge(info.sender, id);
            ReceiveInput(value, id);
        }

        internal void ReceiveInput(T value, int id)
        {
            if (unchecked(id - _lastReceivedId) <= 0) return;
            _lastReceivedId = id;
            ApplyInput(value);
        }

        [TargetRpc(channel: Channel.Unreliable, immediate:true)]
        private void Acknowledge(PlayerID player, int id)
        {
            if (isHost) return;

            ConfirmInput(id);
        }

        internal void ConfirmInput(int id)
        {
            if (id == _currentId) _lastAckId = id;
        }

        private struct PendingInput
        {
            public T value;
            public float timeSent;
        }
    }
}
