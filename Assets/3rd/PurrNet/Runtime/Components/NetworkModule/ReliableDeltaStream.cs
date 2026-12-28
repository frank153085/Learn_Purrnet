using System;
using System.Collections.Generic;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using PurrNet.Utils;

namespace PurrNet
{
    public class ReliableDeltaStream<T> : NetworkModule, ITick where T : unmanaged, IEquatable<T>
    {
        private readonly Dictionary<int, T> _values = new();
        // The stream sends a ByteData chunk. Its local ACK state is never part of the payload.
        [PackerDependencies]
        private sealed class DeliveryState
        {
            // True marks the first send of this version. A retry can omit an index once its baseline matches.
            public readonly Dictionary<PlayerID, Dictionary<int, bool>> pending = new();
            public readonly Dictionary<int, uint> received = new();
        }

        private readonly DeliveryState _delivery = new();
        private Dictionary<PlayerID, Dictionary<int, bool>> _pending => _delivery.pending;
        private Dictionary<int, uint> _received => _delivery.received;
        private readonly List<int> _retry = new();
        private readonly IStableHashable _keyBase;

        public ReliableDeltaStream(IStableHashable keyBase)
        {
            _keyBase = keyBase;
        }

        public T this[int index]
        {
            get => _values.GetValueOrDefault(index);
            set
            {
                if (!_values.TryGetValue(index, out var existing) || !existing.Equals(value))
                {
                    _values[index] = value;
                    foreach (var pending in _pending.Values)
                        pending[index] = true;
                }
            }
        }

        public void Clear()
        {
            _values.Clear();
            _received.Clear();
            _retry.Clear();
            foreach (var pending in _pending.Values)
                pending.Clear();
        }

        public override void OnObserverAdded(PlayerID player)
        {
            if (player.isBot || player.isServer || (isHost && localPlayer == player)) return;
            var pending = new Dictionary<int, bool>(_values.Count);
            foreach (int index in _values.Keys)
                pending.Add(index, true);
            _pending[player] = pending;
        }

        public override void OnObserverRemoved(PlayerID player) => _pending.Remove(player);

        public override void OnDespawned()
        {
            _pending.Clear();
            Clear();
        }

        public override void OnPoolReset() => OnDespawned();

        public void OnTick(float delta)
        {
            if (!isServer || _pending.Count == 0) return;

            var targets = observers;
            for (int i = 0; i < targets.Count; ++i)
            {
                var player = targets[i];
                if (!_pending.TryGetValue(player, out var pending) || pending.Count == 0) continue;
                using var packer = BitPackerPool.Get();
                if (WriteChunk(networkManager.deltaModule, player, packer))
                    RpcDeltaChunk(player, packer.ToByteData());
            }
        }

        internal uint KeyHash(int index) => DeltaModule.GetKeyHash(new IndexKey(_keyBase, index));

        internal bool WriteChunk(DeltaModule delta, PlayerID player, BitPacker packer)
        {
            if (!_pending.TryGetValue(player, out var pending) || pending.Count == 0) return false;
            _retry.Clear();
            using var body = BitPackerPool.Get();
            int count = 0;
            foreach (var entry in pending)
            {
                int start = body.positionInBits;
                int index = entry.Key;
                Packer<int>.Write(body, index);
                if (delta.Write(body, player, KeyHash(index), _values[index]))
                    _retry.Add(index);
                else if (!entry.Value)
                {
                    // An ACK completed this retry. Do not send an unnumbered copy that could
                    // arrive after a newer change. A fresh explicit reset to baseline is still sent.
                    body.SetBitPosition(start);
                    continue;
                }
                ++count;
            }

            if (count > 0)
            {
                Packer<int>.Write(packer, count);
                packer.WriteBitsWithoutConsumingIt(body, body.positionInBits);
            }
            pending.Clear();
            foreach (int index in _retry)
                pending.Add(index, false);
            return count > 0;
        }

        [TargetRpc(channel: Channel.Unreliable)]
        private void RpcDeltaChunk(PlayerID target, ByteData data)
        {
            if (isServer) return;
            using var packer = BitPackerPool.Get();
            packer.MakeWrapper(data);
            packer.ResetPositionAndMode(true);
            ReadChunk(networkManager.deltaModule, packer);
        }

        internal void ReadChunk(DeltaModule delta, BitPacker packer)
        {
            int count = 0;
            Packer<int>.Read(packer, ref count);
            for (int i = 0; i < count; i++)
            {
                int idx = 0;
                Packer<int>.Read(packer, ref idx);
                T val = default;
                PackedUInt sequence = default;
                var start = packer.positionInBits;
                delta.Read(packer, KeyHash(idx), default, ref val, ref sequence);
                if (!_received.TryGetValue(idx, out uint latest) || sequence.value >= latest)
                    _received[idx] = sequence.value;
                else if (HasValueId(packer, start))
                    continue;

                _values[idx] = val;
            }
        }

        // Unchanged records carry the baseline ID only. Returning to that value before the
        // previous change was acknowledged is legal, even when its baseline ID is older.
        private static bool HasValueId(BitPacker packer, int start)
        {
            var end = packer.positionInBits;
            try
            {
                packer.SetBitPosition(start);
                PackedUInt baseline = default;
                DeltaPacker<PackedUInt>.Read(packer, default, ref baseline);
                return Packer<bool>.Read(packer);
            }
            finally { packer.SetBitPosition(end); }
        }

        private readonly struct IndexKey : IStableHashable
        {
            private readonly IStableHashable _base;
            private readonly int _index;

            public IndexKey(IStableHashable baseKey, int index)
            {
                _base = baseKey;
                _index = index;
            }

            public uint GetStableHash() => Hasher.CombineHashes(_base.GetStableHash(), (uint)_index);
        }
    }
}
