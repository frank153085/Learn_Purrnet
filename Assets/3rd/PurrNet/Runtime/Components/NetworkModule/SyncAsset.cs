using System;
using PurrNet.Utils;
using UnityEngine;

namespace PurrNet
{
    [Serializable]
    public abstract class SyncAsset<T> : SyncBigData where T : UnityEngine.Object
    {
        [SerializeField, PurrLock] private T _assetToSync;

        private T _content;
        private T _initialAsset;

        public T asset => _content;

        public event Action<T> onDataChanged;

        public T assetToSync
        {
            get => _assetToSync;
            set
            {
                if (_assetToSync == value) return;
                if (isSpawned && !canPublish) return;
                _assetToSync = value;
                if (isSpawned) AssetChanged();
            }
        }

        protected SyncAsset(bool ownerAuth = false, int maxKBPerSec = 15, bool ownerOnly = false) : base(ownerAuth, maxKBPerSec, ownerOnly) { }

        public abstract void FromBytes(ArraySegment<byte> bytes, ref T content);

        public abstract ArraySegment<byte> GetBytes(T content);

        public override void OnSpawn()
        {
            _initialAsset = _assetToSync;
            if (canPublish && _assetToSync)
                AssetChanged();
        }

        public override void OnPoolReset()
        {
            base.OnPoolReset();
            _assetToSync = _initialAsset;
            onDataChanged = null;
        }

        private void AssetChanged()
        {
            if (_assetToSync) SetData(GetBytes(_assetToSync));
            else ClearData();
        }

        protected virtual void ReleaseContent(T content) { }

        protected override void OnTransferReset()
        {
            if (_content) ReleaseContent(_content);
            _content = default;
        }

        protected override void OnDataReady()
        {
            // Never use the caller's source asset as the decoder's destination.
            var previous = _content;
            if (data.Count == 0) _content = default;
            else FromBytes(data, ref _content);
            if (previous && previous != _content) ReleaseContent(previous);
            onDataChanged?.Invoke(_content);
        }
    }
}
