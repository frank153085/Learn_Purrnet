using System;
using PurrNet.Modules;
using PurrNet.Transports;

namespace PurrNet.Packing
{
    public static class PackByteData
    {
        [UsedByIL]
        public static void Write(this BitPacker packer, ByteData data)
        {
            Packer<Size>.Write(packer, data.length);
            packer.WriteBytes(data.span);
        }

        [UsedByIL]
        public static void Read(this BitPacker packer, ref ByteData data)
        {
            Size length = default;
            Packer<Size>.Read(packer, ref length);

            if (length.value == 0)
            {
                data = new ByteData(Array.Empty<byte>(), 0, 0);
                return;
            }

            int byteLength = DeserializationLimits.ValidateByteLength(packer, length.value);
            byte[] buffer = new byte[byteLength];
            packer.ReadBytes(buffer);
            data = new ByteData(buffer, 0, (int)length.value);
        }

        [UsedByIL]
        public static void Write(this BitPacker packer, BitPacker data)
        {
            if (data == null)
            {
                Write(packer, new ByteData());
                return;
            }

            Write(packer, data.ToByteData());
        }

        [UsedByIL]
        public static void Read(this BitPacker packer, ref BitPacker data)
        {
            Size length = default;
            Packer<Size>.Read(packer, ref length);
            int byteLength = DeserializationLimits.ValidateByteLength(packer, length.value);

            data = ReadPayload(byteLength, packer, data);
        }

        [UsedByIL]
        public static void Write(this BitPacker packer, BitPackerWithLength data)
        {
            Write(packer, data.packer);
        }

        [UsedByIL]
        public static void Read(this BitPacker packer, ref BitPackerWithLength data)
        {
            Size length = default;
            Packer<Size>.Read(packer, ref length);
            int byteLength = DeserializationLimits.ValidateByteLength(packer, length.value);

            data = new BitPackerWithLength(byteLength, ReadPayload(byteLength, packer, data.packer));
        }

        private static BitPacker ReadPayload(int byteLength, BitPacker source, BitPacker previous)
        {
            // A wrapper borrows its storage. Never reset the input or overwrite an
            // external byte array when replacing the destination.
            bool reuse = previous != null && !previous.isWrapper && previous != source;
            var result = reuse ? previous : BitPackerPool.Get();
            try
            {
                if (reuse) result.ResetPositionAndMode(false);
                source.ReadBytes(result.GetSpan(byteLength));
                result.AdvanceBytes(byteLength);
                result.ResetPositionAndMode(true);
            }
            catch
            {
                if (!reuse) result.Dispose();
                throw;
            }

            if (!reuse && previous != source) previous?.Dispose();
            return result;
        }

        [UsedByIL]
        public static void Write(this BitPacker packer, BitData data)
        {
            Packer<Size>.Write(packer, data.bitLength);
            packer.WriteBitDataWithoutConsumingIt(data);
        }

        [UsedByIL]
        public static void Read(this BitPacker packer, ref BitData data)
        {
            Size length = default;
            Packer<Size>.Read(packer, ref length);
            int lengthInt = DeserializationLimits.ValidateBitLength(packer, length.value);
            int origin = packer.AdvanceBits(lengthInt);
            data = new BitData(packer, origin, lengthInt);
        }

        [UsedByIL]
        public static bool WriteDelta(this BitPacker packer, BitData oldValue, BitData newValue)
        {
            Write(packer, newValue);
            return true;
        }

        [UsedByIL]
        public static void ReadDelta(this BitPacker packer, BitData oldValue, ref BitData newValue)
        {
            Read(packer, ref newValue);
        }

        [UsedByIL]
        public static bool WriteDelta(this BitPacker packer, BitPacker oldValue, BitPacker newValue)
        {
            Write(packer, newValue);
            return true;
        }

        [UsedByIL]
        public static void ReadDelta(this BitPacker packer, BitPacker oldValue, ref BitPacker newValue)
        {
            Read(packer, ref newValue);
        }
    }
}
