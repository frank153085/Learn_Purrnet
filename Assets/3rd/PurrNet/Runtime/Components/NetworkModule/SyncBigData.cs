using System;
using System.Collections.Generic;
using K4os.Compression.LZ4;
using PurrNet.Logging;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine;

namespace PurrNet
{
    internal struct BigDataState
    {
        public PackedUInt id;
        public PlayerID player;
        public int sentPartsCount;
        public float firstPartSentTime;
        public DisposableList<int> confirmedParts;
        public DisposableList<int> requestedParts;

        public bool firstPartConfirmed => !confirmedParts.isDisposed && confirmedParts.Count != 0;

        public void ConfirmFirstPart()
        {
            if (firstPartConfirmed) return;
            confirmedParts = DisposableList<int>.Create();
            confirmedParts.Add(0);
        }

        public void Release()
        {
            confirmedParts.Dispose();
            requestedParts.Dispose();
        }
    }

    internal struct BigDataReceiveState
    {
        public PackedUInt id;
        public int totalParts;
        public int totalLength;
        // Original schema name. Stores the unscaled timestamp of the last part.
        public float timeSinceLastReceivedPart;
        public DisposableList<int> confirmedParts;
    }

    [Serializable]
    public struct SyncStatus
    {
        public float percent;
        public bool isDone;

        public bool Equals(SyncStatus other)
        {
            return Mathf.Approximately(percent, other.percent) && isDone == other.isDone;
        }
    }

    [Serializable]
    public class SyncBigData : NetworkModule, ITick
    {
        [SerializeField] private SyncStatus _syncStatus;
        [SerializeField, PurrLock] private bool _ownerAuth;

        [SerializeField, PurrLock] private bool _ownerOnly;

        public override bool ownerOnly => _ownerOnly;
        [SerializeField, Min(1)] private int _maxKBPerSec;
        [SerializeField, Min(1)] private int _maxSizeMB;

        private List<BigDataState> _pending = new();

        public SyncStatus syncStatus
        {
            get => _syncStatus;
            private set => _syncStatus = value;
        }
        private BigDataReceiveState _receivingState;
        private bool _downloadCompleted;

        public event Action<SyncStatus> onSyncStatusChanged;

        /// <summary>
        /// Is the data ready to be used?
        /// Aka, download finished and uncompressed data is available.
        /// </summary>
        public bool isDataReady => _syncStatus.percent == 0 || _syncStatus.isDone;

        /// <summary>
        /// Download progress, between 0 and 1.
        /// On the peer that called <see cref="SetData"/> this is 1 straight away; it tracks the
        /// local copy, not how much of it the other peers have received yet.
        /// </summary>
        public float progress => _syncStatus.percent;

        public ArraySegment<byte> compressedData => _compressedData ?? Array.Empty<byte>();
        public ArraySegment<byte> data => _uncompressedData ?? Array.Empty<byte>();

        private byte[] _uncompressedData;
        private byte[] _compressedData;

        private const int PART_SIZE = 768;
        private const float FIRST_PART_RESEND_INTERVAL = 1f;
        private const int MAX_PENDING_REQUESTS = 512;
        private const int DEFAULT_MAX_SIZE_MB = 512;

        private int _totalParts;

        public int maxKBPerSec
        {
            get => Mathf.Max(1, _maxKBPerSec);
            set => _maxKBPerSec = Mathf.Max(1, value);
        }

        /// <summary>
        /// Largest data this module will send or accept, in megabytes.
        /// Applies to both the compressed transfer and the uncompressed result.
        /// </summary>
        public int maxSizeMB
        {
            get => _maxSizeMB > 0 ? _maxSizeMB : DEFAULT_MAX_SIZE_MB;
            set => _maxSizeMB = Mathf.Max(1, value);
        }

        private long maxSizeBytes => maxSizeMB * 1024L * 1024L;

        private float partsPerSecond => maxKBPerSec * 1000f / PART_SIZE;

        public SyncBigData(bool ownerAuth = false, int maxKBPerSec = 15, bool ownerOnly = false)
        {
            _ownerAuth = ownerAuth;
            _ownerOnly = ownerOnly;
            _maxKBPerSec = Mathf.Max(1, maxKBPerSec);
            _maxSizeMB = DEFAULT_MAX_SIZE_MB;
        }

        public override void OnOwnerChanged(PlayerID? oldOwner, PlayerID? newOwner, bool asServer)
        {
            if (oldOwner == newOwner || (!_ownerAuth && !_ownerOnly))
                return;

            // Cancel the old owner's upload, including any partially forwarded copy.
            if (!_receivingState.confirmedParts.isDisposed)
                ResetTransfer();
            else
            {
                _downloadCompleted = false;
                _receivingState = default;
                ClearPending();
                if (isServer && syncStatus.isDone)
                    ReQueueEveryone();
            }
        }

        public override void OnOwnerDisconnected(PlayerID ownerId)
        {
            if (_ownerAuth && !_receivingState.confirmedParts.isDisposed)
                ResetTransfer();
        }

        public override void OnDespawned() => ResetTransfer();

        public override void OnPoolReset()
        {
            ResetTransfer();
            onSyncStatusChanged = null;
        }

        protected bool canPublish => isSpawned && IsController(_ownerAuth);

        private void ResetTransfer()
        {
            ClearPending();
            _receivingState.confirmedParts.Dispose();
            _downloadCompleted = false;
            _receivingState = default;
            _compressedData = null;
            _uncompressedData = null;
            _totalParts = 0;
            _syncStatus = default;
            OnTransferReset();
        }

        protected virtual void OnTransferReset() { }

        private void ClearPending()
        {
            _partsCounter = 0;
            if (_pending == null) return;
            foreach (var state in _pending)
                state.Release();
            _pending.Clear();
        }

        public void ClearData()
        {
            SetData(default);
        }

        public void SetData(ReadOnlySpan<byte> data)
        {
            if (!isSpawned)
            {
                PurrLogger.LogError($"Trying to set data on `<b>{GetType().Name} {name}</b>` which is not spawned.", parent);
                return;
            }

            if (!IsController(_ownerAuth))
            {
                PurrLogger.LogError(
                    $"Invalid permissions when setting `<b>{GetType().Name} {name}</b>` on `{parent.name}`." +
                    $"\n{GetPermissionErrorDetails(_ownerAuth, this)}", parent);
                return;
            }

            if (data.Length > maxSizeBytes)
            {
                PurrLogger.LogError(
                    $"Data of {data.Length} bytes exceeds the {maxSizeMB} MB limit of `<b>{GetType().Name} {name}</b>`.", parent);
                return;
            }

            var raw = data.ToArray();
            var compressed = data.IsEmpty ? Array.Empty<byte>() : LZ4Pickler.Pickle(raw, LZ4Level.L12_MAX);
            if (compressed.Length > maxSizeBytes)
            {
                PurrLogger.LogError($"Compressed data of {compressed.Length} bytes exceeds the {maxSizeMB} MB limit.", parent);
                return;
            }

            ++_nextId;
            _receivingState.confirmedParts.Dispose();
            _downloadCompleted = false;
            _receivingState = default;
            _uncompressedData = raw;
            _compressedData = compressed;
            _totalParts = CountParts(compressed.Length);
            _syncStatus = new SyncStatus { percent = 1f, isDone = true };

            ReQueueEveryone();
            NotifyReady();
        }

        private void NotifyReady()
        {
            var published = _compressedData;
            OnDataReady();
            if (ReferenceEquals(published, _compressedData))
                onSyncStatusChanged?.Invoke(_syncStatus);
        }

        internal static int CountParts(int length) => length == 0 ? 0 : 1 + (length - 1) / PART_SIZE;

        private uint _nextId;

        public override void OnObserverAdded(PlayerID player)
        {
            if (_compressedData == null)
                return;

            if (player == localPlayer || (_ownerOnly && player != owner))
                return;

            _pending ??= new List<BigDataState>();
            OnObserverRemoved(player);
            _pending.Add(new BigDataState { player = player, id = _nextId });
        }

        public override void OnObserverRemoved(PlayerID player)
        {
            if (_pending == null) return;
            for (int i = _pending.Count - 1; i >= 0; --i)
            {
                var state = _pending[i];
                if (state.player != player) continue;
                state.Release();
                _pending.RemoveAt(i);
            }
        }

        private void ReQueueEveryone()
        {
            ClearPending();
            if (_compressedData == null)
                return;

            _pending ??= new List<BigDataState>();
            if (isServer)
            {
                var targets = observers;
                for (var i = targets.Count - 1; i >= 0; i--)
                {
                    var observer = targets[i];
                    if (observer != localPlayer && (!_ownerAuth || observer != owner))
                        _pending.Add(new BigDataState { player = observer, id = _nextId });
                }
            }
            else if (IsController(_ownerAuth))
                _pending.Add(new BigDataState { player = PlayerID.Server, id = _nextId });
        }

        internal ByteData GetDataPart(int part)
        {
            if (_compressedData == null) return default;

            if ((uint)part >= (uint)_totalParts)
                return default;

            if (part == _totalParts - 1)
            {
                return new ByteData(_compressedData, part * PART_SIZE,
                    _compressedData.Length - part * PART_SIZE);
            }

            return new ByteData(_compressedData, part * PART_SIZE, PART_SIZE);
        }

        private float _partsCounter;

        public void OnTick(float delta)
        {
            if (_syncStatus is { percent: > 0, isDone: false })
            {
                float timeSinceLastPart = Time.unscaledTime - _receivingState.timeSinceLastReceivedPart;
                float minTimeToPart = Mathf.Max(delta, 1f / partsPerSecond);

                if (timeSinceLastPart > minTimeToPart * 3)
                {
                    _receivingState.timeSinceLastReceivedPart = Time.unscaledTime;
                    RequestMissingParts();
                }
            }

            if (_pending == null || _pending.Count == 0)
                return;

            _partsCounter += partsPerSecond * delta;

            if (_partsCounter < 1)
                return;

            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var state = _pending[i];

                if (!state.firstPartConfirmed)
                {
                    bool neverSent = state.sentPartsCount == 0;
                    bool timedOut = Time.unscaledTime - state.firstPartSentTime > FIRST_PART_RESEND_INTERVAL;

                    if (neverSent || timedOut)
                    {
                        SendDownloadStart(ref state);
                        _pending[i] = state;
                    }

                    continue;
                }

                int partsBudget = (int)_partsCounter;
                SendNewParts(ref partsBudget, ref state);
                SendRequestedParts(partsBudget, state);
                _pending[i] = state;
            }

            _partsCounter = Mathf.Max(0, _partsCounter - (int)_partsCounter);
        }

        private void RequestMissingParts()
        {
            var source = isServer && _ownerAuth ? owner : null;
            int next = 0, index = 0;
            for (int batch = 0; batch < 3 && next < _totalParts; batch++)
            {
                using var parts = DisposableList<Size>.Create(100);
                CollectMissingParts(_receivingState.confirmedParts, _totalParts, ref next, ref index, parts);
                if (parts.Count == 0) break;
                if (source.HasValue)
                    RequestMissingParts(source.Value, parts);
                else
                    RequestMissingParts(parts);
            }
        }

        // A request contains at most 100 entries. Resume after the previous batch
        // without first materializing every missing part of a large download.
        internal static void CollectMissingParts(DisposableList<int> received, int total, ref int next,
            ref int index, DisposableList<Size> parts)
        {
            while (next < total && parts.Count < 100)
            {
                if (index < received.Count && received[index] == next)
                    index++;
                else
                    parts.Add(next);
                next++;
            }
        }

        [TargetRpc(Channel.Unreliable)]
        private void RequestMissingParts(PlayerID owner, DisposableList<Size> parts)
        {
            HandlePending(parts, PlayerID.Server);
        }

        [ServerRpc(Channel.Unreliable, requireOwnership: false)]
        private void RequestMissingParts(DisposableList<Size> parts, RPCInfo info = default)
        {
            HandlePending(parts, info.sender);
        }

        internal void HandlePending(DisposableList<Size> parts, PlayerID sender)
        {
            using (parts)
            {
                if (_pending == null)
                    return;

                for (int i = _pending.Count - 1; i >= 0; i--)
                {
                    var v = _pending[i];
                    if (v.player == sender)
                    {
                        for (var p = 0; p < parts.Count; p++)
                        {
                            int part = parts[p];

                            if (part < 0 || part >= _totalParts)
                                continue;

                            if (v.requestedParts.isDisposed)
                            {
                                v.requestedParts = DisposableList<int>.Create();
                                _pending[i] = v;
                            }
                            if (v.requestedParts.Count >= MAX_PENDING_REQUESTS)
                                break;
                            if (!v.requestedParts.Contains(part))
                                v.requestedParts.Add(part);
                        }
                        break;
                    }
                }
            }
        }

        private void SendRequestedParts(int partsBudget, BigDataState state)
        {
            bool proxying = isServer && _syncStatus is { isDone: false, percent: > 0 } &&
                            !_receivingState.confirmedParts.isDisposed;

            if (partsBudget > 0 && !state.requestedParts.isDisposed)
            {
                for (int j = 0; j < state.requestedParts.Count; j++)
                {
                    if (partsBudget <= 0)
                        break;

                    int requestedPartId = state.requestedParts[j];

                    // if we are proxying incomplete stuff
                    if (proxying)
                    {
                        // make sure we have the part that was requested
                        bool hasPart = _receivingState.confirmedParts.Contains(requestedPartId);
                        if (!hasPart)
                            continue;
                    }

                    var part = GetDataPart(requestedPartId);

                    if (state.player == PlayerID.Server)
                        SendPartToServer(state.id, part, requestedPartId);
                    else SendPartToTarget(state.player, state.id, part, requestedPartId);

                    state.requestedParts.RemoveAt(j--);
                    --partsBudget;
                }
                if (state.requestedParts.Count == 0)
                    state.requestedParts.Dispose();
            }
        }

        private void SendNewParts(ref int partsBudget, ref BigDataState state)
        {
            bool proxying = isServer && _syncStatus is { isDone: false, percent: > 0 } &&
                            !_receivingState.confirmedParts.isDisposed;

            while (partsBudget > 0 && state.sentPartsCount < _totalParts)
            {
                int index = state.sentPartsCount;
                if (proxying && _receivingState.confirmedParts.list.BinarySearch(index) < 0)
                    break;
                var part = GetDataPart(index);
                if (state.player == PlayerID.Server)
                    SendPartToServer(state.id, part, index);
                else
                    SendPartToTarget(state.player, state.id, part, index);
                ++state.sentPartsCount;
                --partsBudget;
            }
        }

        private void SendDownloadStart(ref BigDataState state)
        {
            if (_compressedData == null)
                return;

            state.firstPartSentTime = Time.unscaledTime;

            if (isServer)
                 SendFirstPart(state.player, state.id, GetDataPart(0), _totalParts, _compressedData.Length);
            else SendFirstPartToServer(state.id, GetDataPart(0), _totalParts, _compressedData.Length);

            if (state.sentPartsCount == 0)
                state.sentPartsCount = 1;
        }

        [ServerRpc]
        private void SendFirstPartToServer(PackedUInt tid, ByteData data, int totalParts, int totalLength)
        {
            if (!_ownerAuth || !owner.HasValue)
                return;

            bool duplicate = IsCurrentDownload(tid);
            if (!HandleFirstPart(tid, data, totalParts, totalLength))
                return;

            if (owner.HasValue) ConfirmFirstPartWithOwner(owner.Value);
            if (!duplicate) ReQueueEveryone();
        }

        [TargetRpc]
        private void SendFirstPart(PlayerID player, PackedUInt tid, ByteData data, int totalParts, int totalLength)
        {
            if (HandleFirstPart(tid, data, totalParts, totalLength))
                ConfirmFirstPart();
        }

        private bool IsCurrentDownload(PackedUInt tid) => _receivingState.id == tid &&
            (_downloadCompleted || !_receivingState.confirmedParts.isDisposed);

        private static bool FitsPart(ByteData part, int length)
        {
            if (part.length != length || part.offset < 0) return false;
            if (part.data == null) return length == 0 && part.offset == 0;
            return part.offset <= part.data.Length - length;
        }

        internal bool HandleFirstPart(PackedUInt tid, ByteData data, int totalParts, int totalLength)
        {
            if (totalLength < 0 || totalLength > maxSizeBytes)
            {
                PurrLogger.LogError(
                    $"Rejected {totalLength} bytes for `<b>{GetType().Name} {name}</b>`, the limit is {maxSizeMB} MB.", parent);
                return false;
            }

            if (totalParts != CountParts(totalLength) || !FitsPart(data, Math.Min(totalLength, PART_SIZE)))
                return false;

            if (IsCurrentDownload(tid))
                return _receivingState.totalParts == totalParts && _receivingState.totalLength == totalLength;

            ClearPending();
            _receivingState.confirmedParts.Dispose();
            _downloadCompleted = false;
            _receivingState = new BigDataReceiveState
            {
                id = tid,
                totalParts = totalParts,
                totalLength = totalLength,
                confirmedParts = DisposableList<int>.Create()
            };

            _nextId = tid;
            _totalParts = totalParts;

            _compressedData = new byte[totalLength];

            if (totalLength == 0)
                CompleteDownload();
            else
                InsertConfirmedPart(data, 0);
            return IsCurrentDownload(tid);
        }

        [ServerRpc(channel: Channel.Unreliable, mtuExceeded: MTUBehaviour.Fragment)]
        private void SendPartToServer(PackedUInt id, ByteData data, int partId)
        {
            if (_receivingState.id != id)
                return;
            InsertConfirmedPart(data, partId);
        }

        [TargetRpc(channel: Channel.Unreliable, mtuExceeded: MTUBehaviour.Fragment)]
        private void SendPartToTarget(PlayerID player, PackedUInt id, ByteData data, int partId)
        {
            if (_receivingState.id != id)
                return;
            InsertConfirmedPart(data, partId);
        }

        internal void InsertConfirmedPart(ByteData part, int partId)
        {
            var received = _receivingState.confirmedParts;
            if (received.isDisposed || (uint)partId >= (uint)_receivingState.totalParts)
                return;

            int offset = partId * PART_SIZE;
            int length = Math.Min(PART_SIZE, _receivingState.totalLength - offset);
            if (!FitsPart(part, length)) return;

            int index = received.list.BinarySearch(partId);
            if (index >= 0) return;
            Array.Copy(part.data, part.offset, _compressedData, offset, length);
            received.Insert(~index, partId);
            _receivingState.timeSinceLastReceivedPart = Time.unscaledTime;

            if (received.Count == _receivingState.totalParts)
                CompleteDownload();
            else
            {
                syncStatus = new SyncStatus { percent = received.Count / (float)_receivingState.totalParts };
                onSyncStatusChanged?.Invoke(syncStatus);
            }
        }

        private void CompleteDownload()
        {
            _receivingState.confirmedParts.Dispose();
            try
            {
                if (_compressedData.Length == 0)
                    _uncompressedData = Array.Empty<byte>();
                else
                {
                    int length = LZ4Pickler.UnpickledSize(_compressedData);
                    if (length < 0 || length > maxSizeBytes)
                        throw new System.IO.InvalidDataException($"Result size {length} exceeds the {maxSizeMB} MB limit.");
                    _uncompressedData = LZ4Pickler.Unpickle(_compressedData);
                }
            }
            catch (Exception exception) when (exception is System.IO.InvalidDataException ||
                                              exception is ArgumentException || exception is OverflowException)
            {
                ResetTransfer();
                PurrLogger.LogError($"Invalid compressed data for {GetType().Name}: {exception.Message}", parent);
                return;
            }

            _downloadCompleted = true;
            syncStatus = new SyncStatus { percent = 1f, isDone = true };
            NotifyReady();
        }

        protected virtual void OnDataReady() {}

        private void ConfirmFirstEntry(PlayerID player)
        {
            if (_pending == null) return;
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var entry = _pending[i];
                if (entry.player != player || entry.sentPartsCount == 0) continue;
                entry.ConfirmFirstPart();
                _pending[i] = entry;
                return;
            }
            // The player can already have left while the acknowledgement was in flight.
        }

        [ServerRpc(requireOwnership: false)]
        private void ConfirmFirstPart(RPCInfo info = default)
        {
            ConfirmFirstEntry(info.sender);
        }

        [TargetRpc]
        private void ConfirmFirstPartWithOwner(PlayerID target)
        {
            ConfirmFirstEntry(PlayerID.Server);
        }
    }
}
