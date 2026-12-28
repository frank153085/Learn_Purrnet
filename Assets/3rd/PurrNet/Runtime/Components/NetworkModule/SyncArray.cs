using UnityEngine;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Packing;
using System;
using System.Collections;
using System.Collections.Generic;
using PurrNet.Transports;

namespace PurrNet
{
    public enum SyncArrayOperation
    {
        Set,
        Cleared,
        Resized
    }

    public readonly struct SyncArrayChange<T>
    {
        public readonly SyncArrayOperation operation;
        public readonly T value;
        public readonly T oldValue;
        public readonly int index;

        private SyncArrayChange(SyncArrayOperation operation, T value, T oldValue, int index)
        {
            this.operation = operation;
            this.value = value;
            this.oldValue = oldValue;
            this.index = index;
        }

        public static SyncArrayChange<T> Set(T newValue, T oldValue, int index)
        {
            return new SyncArrayChange<T>(SyncArrayOperation.Set, newValue, oldValue, index);
        }

        public static SyncArrayChange<T> SetDirty(T value, int index)
        {
            return new SyncArrayChange<T>(SyncArrayOperation.Set, value, value, index);
        }

        public static SyncArrayChange<T> Cleared()
        {
            return new SyncArrayChange<T>(SyncArrayOperation.Cleared, default(T), default(T), -1);
        }

        public static SyncArrayChange<T> Resized()
        {
            return new SyncArrayChange<T>(SyncArrayOperation.Resized, default(T), default(T), -1);
        }

        public override string ToString()
        {
            string valueStr = $"Value: {value} | OldValue: {oldValue} | Operation: {operation} | Index: {index}";
            return valueStr;
        }
    }

    [Serializable]
    public partial class SyncArray<T> : NetworkModule, IList<T>, ISerializationCallbackReceiver, ITickListener
    {
        [SerializeField] private bool _ownerAuth;

        [SerializeField] private bool _ownerOnly;
        [SerializeField] private List<T> _serializedItems;
        [SerializeField] private int _length;
        [SerializeField, Min(0)] private float _sendIntervalInSeconds;

        private T[] _array;
        private T[] _initialArray;
        private readonly int _constructorLength;

        public delegate void SyncArrayChanged<TYPE>(SyncArrayChange<TYPE> change);

        public event SyncArrayChanged<T> onChanged;

        public bool ownerAuth => _ownerAuth;

        public override bool ownerOnly => _ownerOnly;

        public float sendIntervalInSeconds
        {
            get => _sendIntervalInSeconds;
            set => _sendIntervalInSeconds = value;
        }

        public int Length
        {
            get => _length;
            set
            {
                if (!ValidateAuthority())
                    return;

                if (_length == value)
                    return;

                Array.Resize(ref _array, value);
                _length = value;

                CommitChange(SyncArrayChange<T>.Resized(), immediate: true);
            }
        }

        public int Count => _length;
        public bool IsReadOnly => false;
        // A resize must carry its historical length, including shrink/grow pairs.
        private readonly Queue<(SyncArrayOperation operation, int argument, T value)> _pendingChanges = new();
        internal override ObserverSnapshots awaitingSnapshot { get; } = new();
        private float _lastSendTime;
        private bool _flushing;

        public SyncArray(int length = 0, bool ownerAuth = false, bool ownerOnly = false)
        {
            _ownerAuth = ownerAuth;
            _ownerOnly = ownerOnly;
            _length = length;
            _array = new T[length];
            _constructorLength = length;
            _serializedItems = new List<T>(length);
            for (int i = 0; i < length; i++)
                _serializedItems.Add(default);
        }

        public void OnBeforeSerialize()
        {
            _serializedItems ??= new List<T>();
            _array ??= new T[_length];

            _serializedItems.Clear();
            for (int i = 0; i < _length && i < _array.Length; i++)
            {
                _serializedItems.Add(_array[i]);
            }
        }

        public void OnAfterDeserialize()
        {
            _serializedItems ??= new List<T>();
            _array = new T[_length];

            for (int i = 0; i < _serializedItems.Count && i < _length; i++)
                _array[i] = _serializedItems[i];

            _initialArray = (T[])_array.Clone();
        }

        public T this[int index]
        {
            get
            {
                if (index < 0 || index >= _length)
                    throw new IndexOutOfRangeException();

                return _array[index];
            }
            set
            {
                if (!ValidateAuthority())
                    return;

                if (index < 0 || index >= _length)
                    throw new IndexOutOfRangeException();

                if (PurrEquality<T>.Equals(_array[index], value))
                    return;

                var oldValue = _array[index];
                _array[index] = value;

                CommitChange(SyncArrayChange<T>.Set(value, oldValue, index), immediate: true);
            }
        }

        private TickManager _subscribedTicker;
        private int _tickHandle;

        private void SubscribeToTickManager()
        {
            if (_subscribedTicker != null || !parent)
                return;

            var ticker = networkManager ? networkManager.tickModule : null;
            if (ticker == null)
                return;

            _subscribedTicker = ticker;
            _tickHandle = ticker.AddModuleTick(this);
        }

        private void UnsubscribeFromTickManager()
        {
            if (_subscribedTicker == null)
                return;

            _subscribedTicker.RemoveModuleTick(_tickHandle, this);
            _subscribedTicker = null;
        }

        public override void OnSpawn()
        {
            _lastSendTime = Time.time;
            if (_pendingChanges.Count > 0)
                SubscribeToTickManager();
        }

        public override void OnDespawned()
        {
            CancelPendingChanges();
            awaitingSnapshot.Clear();
        }

        public override void OnOwnerChanged(PlayerID? oldOwner, PlayerID? newOwner, bool asServer)
        {
            if (_ownerAuth && !IsController(_ownerAuth))
                CancelPendingChanges();
        }

        public override void OnOwnerReconnected(PlayerID ownerId)
        {
            if (_ownerAuth && !IsController(_ownerAuth))
                CancelPendingChanges();
        }

        public override void OnInitializeModules()
        {
            base.OnInitializeModules();
            // Runtime-created modules may be populated before their first registration.
            _initialArray ??= (T[])_array.Clone();
            if (!IsController(_ownerAuth)) return;

            if (isServer)
                SendInitialArrayToAll(_array);
            else
                SendInitialArrayToServer(_array);
        }

        public override void OnObserverRemoved(PlayerID player) => awaitingSnapshot.Remove(player);

        public override void OnObserverAdded(PlayerID player)
        {
            try
            {
                if (_ownerOnly && owner != player) return;
                if (_pendingChanges.Count != 0 && IsController(_ownerAuth))
                {
                    // A new owner can receive this callback without OnPreObserverAdded.
                    awaitingSnapshot.Add(player);
                    FlushPendingChanges();
                }
                SendInitialArrayToTarget(player, _array);
            }
            finally
            {
                awaitingSnapshot.Remove(player);
            }
        }

        private void CommitChange(SyncArrayChange<T> change, bool immediate = false)
        {
            // Before spawn the initial snapshot carries the complete state.
            if (isSpawned)
            {
                int argument = change.operation == SyncArrayOperation.Resized ? _length : change.index;
                _pendingChanges.Enqueue((change.operation, argument, change.value));
                if (immediate && _sendIntervalInSeconds <= 0f)
                    FlushPendingChanges();
                else
                    SubscribeToTickManager();
            }

            InvokeChange(change);
        }

        [TargetRpc(Channel.ReliableOrdered)]
        private void SendInitialArrayToTarget(PlayerID player, T[] items)
        {
            if (!isHost)
                HandleInitialArray(items);
        }

        [ObserversRpc(Channel.ReliableOrdered)]
        private void SendInitialArrayToAll(T[] items)
        {
            if (!isHost)
                HandleInitialArray(items);
        }

        [ServerRpc(Channel.ReliableOrdered, requireOwnership: true)]
        private void SendInitialArrayToServer(T[] items)
        {
            if (!_ownerAuth) return;
            SendInitialArrayToOthers(items);
        }

        [ObserversRpc(Channel.ReliableOrdered, excludeOwner: true, runLocally: true)]
        private void SendInitialArrayToOthers(T[] items)
        {
            HandleInitialArray(items);
        }

        private void HandleInitialArray(T[] items)
        {
            int newLength = items != null ? items.Length : 0;
            if (_length != newLength)
            {
                Array.Resize(ref _array, newLength);
                _length = newLength;
                InvokeChange(SyncArrayChange<T>.Resized());
                InvokeChange(SyncArrayChange<T>.Cleared());
            }

            for (int i = 0; i < newLength; i++)
            {
                var oldValue = _array[i];
                var newValue = items[i];
                _array[i] = newValue;
                InvokeChange(SyncArrayChange<T>.Set(newValue, oldValue, i));
            }
        }

        [TargetRpc(Channel.ReliableOrdered)]
        private void SendInitialSizeToTarget(PlayerID player, int length)
        {
            HandleInitialSize(length);
        }

        [TargetRpc(Channel.ReliableOrdered)]
        private void SendSetToTarget(PlayerID player, int index, T value)
        {
            if (index >= 0 && index < _length)
            {
                var oldValue = _array[index];
                _array[index] = value;
                var change = SyncArrayChange<T>.Set(value, oldValue, index);
                InvokeChange(change);
            }
        }

        [ObserversRpc(Channel.ReliableOrdered)]
        private void SendInitialSizeToAll(int length)
        {
            HandleInitialSize(length);
        }

        private void HandleInitialSize(int length)
        {
            if (!isHost)
            {
                if (_length != length)
                {
                    Array.Resize(ref _array, length);
                    _length = length;

                    var resizeChange = SyncArrayChange<T>.Resized();
                    var clearChange = SyncArrayChange<T>.Cleared();
                    InvokeChange(resizeChange);
                    InvokeChange(clearChange);
                }
            }
        }

        [ServerRpc(Channel.ReliableOrdered, requireOwnership: true)]
        private void SendInitialSizeToServer(int length)
        {
            if (!_ownerAuth) return;
            SendInitialSizeToOthers(length);
        }

        [ObserversRpc(Channel.ReliableOrdered, excludeOwner: true, runLocally: true)]
        private void SendInitialSizeToOthers(int length)
        {
            if (_length != length)
            {
                Array.Resize(ref _array, length);
                _length = length;

                var resizeChange = SyncArrayChange<T>.Resized();
                var clearChange = SyncArrayChange<T>.Cleared();
                InvokeChange(resizeChange);
                InvokeChange(clearChange);
            }
        }

        public void Clear()
        {
            if (!ValidateAuthority())
                return;

            Array.Clear(_array, 0, _length);

            CommitChange(SyncArrayChange<T>.Cleared());
        }

        public int IndexOf(T item)
        {
            for (int i = 0; i < _length; i++)
            {
                if (EqualityComparer<T>.Default.Equals(_array[i], item))
                    return i;
            }
            return -1;
        }

        public void Insert(int index, T item)
        {
            throw new NotSupportedException("SyncArray does not support insertion. Use Resize and Set operations instead.");
        }

        public void RemoveAt(int index)
        {
            throw new NotSupportedException("SyncArray does not support removal. Use Resize and Set operations instead.");
        }

        public void Add(T item)
        {
            throw new NotSupportedException("SyncArray does not support Add. Use Resize and Set operations instead.");
        }

        public bool Remove(T item)
        {
            throw new NotSupportedException("SyncArray does not support Remove. Use Resize and Set operations instead.");
        }

        public bool Contains(T item)
        {
            return IndexOf(item) != -1;
        }

        public void CopyTo(T[] array, int arrayIndex)
        {
            if (array == null)
                throw new ArgumentNullException(nameof(array));

            if (arrayIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(arrayIndex));

            if (array.Length - arrayIndex < _length)
                throw new ArgumentException("Destination array is not long enough");

            Array.Copy(_array, 0, array, arrayIndex, _length);
        }

        public T[] ToArray()
        {
            T[] result = new T[_length];
            Array.Copy(_array, result, _length);
            return result;
        }

        public struct Enumerator : IEnumerator<T>
        {
            private readonly T[] _array;
            private readonly int _length;
            private int _index;

            internal Enumerator(T[] array, int length)
            {
                _array = array;
                _length = length;
                _index = -1;
            }

            public T Current => _array[_index];
            object IEnumerator.Current => _array[_index];
            public bool MoveNext() => ++_index < _length;
            public void Reset() => _index = -1;
            public void Dispose() { }
        }

        public Enumerator GetEnumerator() => new Enumerator(_array, _length);
        IEnumerator<T> IEnumerable<T>.GetEnumerator() => new Enumerator(_array, _length);
        IEnumerator IEnumerable.GetEnumerator() => new Enumerator(_array, _length);

        public void SetDirty(int index)
        {
            if (!isSpawned) return;

            if (!ValidateAuthority())
                return;

            if (index < 0 || index >= _length)
            {
                PurrLogger.LogError($"Invalid index {index} for SetDirty in SyncArray. Array length: {_length}",
                    parent);
                return;
            }

            CommitChange(SyncArrayChange<T>.SetDirty(_array[index], index));
        }

        private bool ValidateAuthority()
        {
            if (!isSpawned)
                return true;

            bool controlling = parent.IsController(_ownerAuth);
            if (!controlling)
            {
                PurrLogger.LogError(
                    $"Invalid permissions when modifying `<b>SyncArray<{typeof(T).Name}> {name}</b>` on `{parent.name}`." +
                    $"\n{GetPermissionErrorDetails(_ownerAuth, this)}", parent);
                return false;
            }
            return true;
        }

        private void InvokeChange(SyncArrayChange<T> change)
        {
            RecordedChanged();
            try
            {
                onChanged?.Invoke(change);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        public override void OnPoolReset()
        {
            CancelPendingChanges();
            awaitingSnapshot.Clear();
            onChanged = null;
            _length = _initialArray?.Length ?? _constructorLength;
            if (_array.Length != _length)
                _array = new T[_length];
            if (_initialArray != null)
                Array.Copy(_initialArray, _array, _length);
            else
                Array.Clear(_array, 0, _length);
            _lastSendTime = default;
        }

        private void CancelPendingChanges()
        {
            _pendingChanges.Clear();
            UnsubscribeFromTickManager();
        }

        private void FlushPendingChanges()
        {
            if (_flushing) return;
            _flushing = true;
            try
            {
                while (_pendingChanges.Count != 0)
                {
                    var (operation, argument, value) = _pendingChanges.Dequeue();
                    switch (operation)
                    {
                        case SyncArrayOperation.Set:
                            if (isServer) SendSetToAll(argument, value);
                            else SendSetToServer(argument, value);
                            break;
                        case SyncArrayOperation.Resized:
                            if (isServer) SendResizeToAll(argument);
                            else SendResizeToServer(argument);
                            break;
                        case SyncArrayOperation.Cleared:
                            if (isServer) SendClearToAll();
                            else SendClearToServer();
                            break;
                    }
                }
                _lastSendTime = Time.time;
            }
            finally
            {
                _flushing = false;
                if (_pendingChanges.Count == 0)
                    UnsubscribeFromTickManager();
                else
                    SubscribeToTickManager();
            }
        }

        public void OnTick()
        {
            if (_pendingChanges.Count == 0 || !isSpawned || !IsController(_ownerAuth) || (!isServer && !isClient))
            {
                CancelPendingChanges();
                return;
            }

            if (!parent.isFullySpawned)
                return;

            if (Time.time - _lastSendTime >= _sendIntervalInSeconds)
                FlushPendingChanges();
        }

        #region RPCs

        [ServerRpc(Channel.ReliableOrdered, requireOwnership: true)]
        private void SendSetToServer(int index, T value)
        {
            if (!_ownerAuth) return;
            SendSetToOthers(index, value);
        }

        [ObserversRpc(Channel.ReliableOrdered, excludeOwner: true, runLocally: true)]
        private void SendSetToOthers(int index, T value)
        {
            if (index >= 0 && index < _length)
            {
                var oldValue = _array[index];
                _array[index] = value;
                var change = SyncArrayChange<T>.Set(value, oldValue, index);
                InvokeChange(change);
            }
        }

        [ObserversRpc(Channel.ReliableOrdered)]
        private void SendSetToAll(int index, T value)
        {
            if (!isHost)
            {
                if (index >= 0 && index < _length)
                {
                    var oldValue = _array[index];
                    _array[index] = value;
                    var change = SyncArrayChange<T>.Set(value, oldValue, index);
                    InvokeChange(change);
                }
            }
        }

        [ServerRpc(Channel.ReliableOrdered, requireOwnership: true)]
        private void SendClearToServer()
        {
            if (!_ownerAuth) return;
            SendClearToOthers();
        }

        [ObserversRpc(Channel.ReliableOrdered, excludeOwner: true, runLocally: true)]
        private void SendClearToOthers()
        {
            Array.Clear(_array, 0, _length);
            var change = SyncArrayChange<T>.Cleared();
            InvokeChange(change);
        }

        [ObserversRpc(Channel.ReliableOrdered)]
        private void SendClearToAll()
        {
            if (!isHost)
            {
                Array.Clear(_array, 0, _length);
                var change = SyncArrayChange<T>.Cleared();
                InvokeChange(change);
            }
        }

        [ServerRpc(Channel.ReliableOrdered, requireOwnership: true)]
        private void SendResizeToServer(int newLength)
        {
            if (!_ownerAuth) return;
            SendResizeToOthers(newLength);
        }

        [ObserversRpc(Channel.ReliableOrdered, excludeOwner: true, runLocally: true)]
        private void SendResizeToOthers(int newLength)
        {
            if (_length != newLength)
            {
                Array.Resize(ref _array, newLength);
                _length = newLength;
                var change = SyncArrayChange<T>.Resized();
                InvokeChange(change);
            }
        }

        [ObserversRpc(Channel.ReliableOrdered)]
        private void SendResizeToAll(int newLength)
        {
            if (!isHost)
            {
                if (_length != newLength)
                {
                    Array.Resize(ref _array, newLength);
                    _length = newLength;
                    var change = SyncArrayChange<T>.Resized();
                    InvokeChange(change);
                }
            }
        }

        [ServerRpc(Channel.ReliableOrdered, requireOwnership: true)]
        private void SendSetDirtyToServer(int index, T value)
        {
            if (!_ownerAuth) return;
            SendSetDirtyToOthers(index, value);
        }

        [ObserversRpc(Channel.ReliableOrdered, excludeOwner: true, runLocally: true)]
        private void SendSetDirtyToOthers(int index, T value)
        {
            if (index >= 0 && index < _length)
            {
                _array[index] = value;
                var change = SyncArrayChange<T>.SetDirty(value, index);
                InvokeChange(change);
            }
        }

        [ObserversRpc(Channel.ReliableOrdered)]
        private void SendSetDirtyToAll(int index, T value)
        {
            if (!isHost)
            {
                if (index >= 0 && index < _length)
                {
                    _array[index] = value;
                    var change = SyncArrayChange<T>.SetDirty(value, index);
                    InvokeChange(change);
                }
            }
        }

        [ServerRpc(Channel.ReliableOrdered)]
        private void ForceSendReliable()
        {
            if (!_ownerAuth) return;
            ForceSendReliable_Internal();
        }

        private void ForceSendReliable_Internal()
        {
            SendInitialArrayToAll(_array);
        }

        #endregion
    }
}
