using System;
using PurrNet.Logging;
using PurrNet.Packing;
using PurrNet.Transports;
using PurrNet.Utils;

namespace PurrNet.Modules
{
    public readonly struct DeltaValue : IDisposable, IEquatable<DeltaValue>
    {
        public readonly BitPacker container;

        public readonly ByteData payload;

        public readonly uint type;

        private DeltaValue(BitPacker container, uint type)
        {
            this.container = container;
            this.payload = container.ToByteData();
            this.type = type;
        }

        internal DeltaValue Duplicate()
        {
            if (container == null)
                return default;
            var copy = BitPackerPool.Get();
            try
            {
                copy.WriteBytes(payload);
                return new DeltaValue(copy, type);
            }
            catch
            {
                copy.Dispose();
                throw;
            }
        }

        public static DeltaValue FromValue<T>(T value) where T : struct
        {
            var container = BitPackerPool.Get();
            try
            {
                Packer<T>.Write(container, value);
                return new DeltaValue(container, Hasher.GetStableHashU32<T>());
            }
            catch
            {
                container.Dispose();
                throw;
            }
        }

        public static DeltaValue FromValue(Type type, object value)
        {
            var container = BitPackerPool.Get();
            try
            {
                Packer.Write(container, type, value);
                return new DeltaValue(container, Hasher.GetStableHashU32(type));
            }
            catch
            {
                container.Dispose();
                throw;
            }
        }

        public object Deserialize(Type type)
        {
            using var reader = BitPackerPool.Get(payload);
            object value = null;
            Packer.Read(reader, type, ref value);
            return value;
        }

        public void Deserialize<T>(ref T value)
        {
            var t = Hasher.GetStableHashU32<T>();

            if (t != type)
            {
                throw new InvalidOperationException(
                    PurrLogger.FormatMessage($"Type mismatch: expected {type}, got {t}"));
            }

            using var reader = BitPackerPool.Get(payload);
            Packer<T>.Read(reader, ref value);
        }

        public T Deserialize<T>()
        {
            var value = default(T);
            Deserialize(ref value);
            return value;
        }

        public void Dispose()
        {
            container?.Dispose();
        }

        public bool Equals(DeltaValue other)
        {
            return payload.Equals(other.payload) && type == other.type;
        }

        public override bool Equals(object obj)
        {
            return obj is DeltaValue other && Equals(other);
        }

        public override int GetHashCode()
        {
            return payload.GetHashCode();
        }
    }
}
