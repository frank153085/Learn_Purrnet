using System;
using System.Collections.Generic;
using PurrNet.Transports;

namespace PurrNet.Modules
{
    // Shared packets can be re-sent only while the peer has the matching baseline.
    // Lists come from a pool, so list identity alone is insufficient after a tick change.
    internal sealed class NTRepairCache
    {
        private readonly Dictionary<List<NTUnreliableEntry>, (ushort tick, byte[] bytes, int length)> _shared = new();
        private readonly List<List<NTUnreliableEntry>> _expired = new();
        private readonly Stack<byte[]> _buffers = new();

        public void Clear()
        {
            foreach (var repair in _shared.Values)
                Return(repair.bytes);
            _shared.Clear();
            _expired.Clear();
        }

        public static bool IsExpired(ushort currentTick, ushort anchorTick) =>
            (short)(currentTick - anchorTick) >= NTUnreliable.MAX_BASELINE_AGE;

        public byte[] Copy(ReadOnlySpan<byte> span)
        {
            var bytes = _buffers.Count > 0 ? _buffers.Pop() : null;
            if (bytes == null || bytes.Length < span.Length)
                bytes = new byte[Math.Max(span.Length, 1500)];
            span.CopyTo(bytes);
            return bytes;
        }

        public void Return(byte[] bytes)
        {
            if (bytes != null)
                _buffers.Push(bytes);
        }

        public void Expire(ushort currentTick)
        {
            _expired.Clear();
            foreach (var (entries, repair) in _shared)
            {
                if (IsExpired(currentTick, repair.tick))
                    _expired.Add(entries);
            }

            for (int i = 0; i < _expired.Count; i++)
            {
                Return(_shared[_expired[i]].bytes);
                _shared.Remove(_expired[i]);
            }
            _expired.Clear();
        }

        public void Store(List<NTUnreliableEntry> entries, ushort tick, ReadOnlySpan<byte> span)
        {
            if (_shared.TryGetValue(entries, out var previous))
                Return(previous.bytes);
            _shared[entries] = (tick, Copy(span), span.Length);
        }

        public bool TryGet(in NTDeferredAnchor anchor, out ByteData packet)
        {
            packet = default;
            if (anchor.repaired)
                return false;

            if (anchor.bytes != null)
            {
                packet = new ByteData(anchor.bytes, 0, anchor.length);
                return true;
            }

            if (!_shared.TryGetValue(anchor.entries, out var repair) || repair.tick != anchor.tick)
                return false;

            packet = new ByteData(repair.bytes, 0, repair.length);
            return true;
        }
    }
}
