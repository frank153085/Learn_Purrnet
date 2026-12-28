using System;
using System.IO;
using PurrNet.Logging;
using PurrNet.Utils;
using UnityEngine;

namespace PurrNet
{
    [Serializable]
    public abstract class SyncFile<T> : SyncBigData
    {
        [SerializeField, PurrLock] private string _filePath;

        private T _content;
        private string _initialPath;
        private bool _retry;

        public T content => _content;

        public event Action<T> onDataChanged;

        public string filePath
        {
            get => _filePath;
            set
            {
                var trimmed = value?.Trim('"');
                if (_filePath == trimmed && !_retry) return;
                if (isSpawned && !canPublish) return;
                _filePath = trimmed;
                if (isSpawned) FilePathChanged();
            }
        }

        protected SyncFile(bool ownerAuth = false, int maxKBPerSec = 15, bool ownerOnly = false) : base(ownerAuth, maxKBPerSec, ownerOnly) { }

        public abstract void FromBytes(ArraySegment<byte> bytes, ref T content);

        public override void OnSpawn()
        {
            _initialPath = _filePath;
            if (canPublish && !string.IsNullOrEmpty(_filePath))
                FilePathChanged();
        }

        public override void OnPoolReset()
        {
            base.OnPoolReset();
            _filePath = _initialPath;
            _retry = false;
            onDataChanged = null;
        }

        private void FilePathChanged()
        {
            _retry = false;
            if (string.IsNullOrEmpty(_filePath))
            {
                ClearData();
                return;
            }

            byte[] bytes;
            try
            {
                var file = new FileInfo(_filePath);
                if (file.Length > maxSizeMB * 1024L * 1024L)
                    throw new IOException($"File exceeds the {maxSizeMB} MB limit.");
                bytes = File.ReadAllBytes(_filePath);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is ArgumentException || ex is NotSupportedException)
            {
                _retry = true;
                PurrLogger.LogWarning($"Cannot sync file '{_filePath}': {ex.Message}", parent);
                ClearData();
                return;
            }
            SetData(bytes);
        }

        protected virtual void ReleaseContent(T content) { }

        protected override void OnTransferReset()
        {
            ReleaseContent(_content);
            _content = default;
        }

        protected override void OnDataReady()
        {
            var previous = _content;
            if (data.Count == 0) _content = default;
            else FromBytes(data, ref _content);
            if (!ReferenceEquals(previous, _content)) ReleaseContent(previous);
            onDataChanged?.Invoke(_content);
        }
    }
}
