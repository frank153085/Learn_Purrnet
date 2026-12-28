using System;
using PurrNet.Packing;
using PurrNet.Pooling;

namespace PurrNet.Modules
{
    // ACK and cleanup batches share a wire layout. Only the third field differs in
    // meaning (acknowledged value or cleanup limit). Each packet starts from zero.
    [DontPack]
    internal struct DeltaBatchCursor
    {
        private const int EntryReserveBytes = 20;
        public readonly BitPacker packer;
        private PackedUInt _type;
        private PackedUInt _hash;
        private PackedUInt _value;

        public DeltaBatchCursor(BitPacker packer) : this() => this.packer = packer;

        public (PackedUInt type, PackedUInt hash, PackedUInt value) Read()
        {
            DeltaPacker<PackedUInt>.Read(packer, _type, ref _type);
            DeltaPacker<PackedUInt>.Read(packer, _hash, ref _hash);
            DeltaPacker<PackedUInt>.Read(packer, _value, ref _value);
            return (_type, _hash, _value);
        }

        // Respect the existing margin after completing the entire entry.
        public bool WriteAndCheckFull(PackedUInt type, PackedUInt hash, PackedUInt value, int mtu)
        {
            DeltaPacker<PackedUInt>.Write(packer, _type, type);
            DeltaPacker<PackedUInt>.Write(packer, _hash, hash);
            DeltaPacker<PackedUInt>.Write(packer, _value, value);
            _type = type;
            _hash = hash;
            _value = value;
            return packer.positionInBytes + EntryReserveBytes >= mtu;
        }

        public void ResetWriter()
        {
            packer.ResetPositionAndMode(false);
            _type = default;
            _hash = default;
            _value = default;
        }
    }

    internal struct DeltaAcknowledgeBatch : IPackedAuto, IDisposable
    {
        public PlayerID playerId;
        public DisposableList<DeltaAcknowledge> entries;

        public void Dispose()
        {
            entries.Dispose();
        }
    }

    internal struct DeltaBatch : IPackedAuto
    {
        public BitData data;
    }

    internal struct DeltaCleanupBatch : IPackedAuto
    {
        public BitData data;
    }

    internal struct DeltaAcknowledge : IPackedAuto
    {
        public PackedUInt keyType;
        public PackedUInt keyHash;
        public PackedUInt valueId;
    }

    internal struct DeltaCleanup : IPackedAuto
    {
        public PackedUInt keyType;
        public PackedUInt keyHash;
        public PackedUInt upToId;
    }

    internal struct DeltaBaselineMissing : IPackedAuto
    {
        public PackedUInt keyType;
        public PackedUInt keyHash;
        public PackedUInt valueId;
    }

    public interface IStableHashable
    {
        uint GetStableHash();
    }
}
