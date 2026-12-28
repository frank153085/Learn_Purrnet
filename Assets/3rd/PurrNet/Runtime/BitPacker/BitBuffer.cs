using System;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace PurrNet.Packing
{
    // Stateless operations on validated absolute bit ranges. Only BitPacker owns
    // cursor movement, slice limits and growth. A padded writer reserves eight
    // extra bytes so a partial final word can be updated without a bounds check.
    internal static class BitBuffer
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong LittleEndian(ulong value)
        {
#if PURR_ENDIAN
            if (!BitConverter.IsLittleEndian)
                return BinaryPrimitives.ReverseEndianness(value);
#endif
            return value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static unsafe ulong ReadWord(byte[] buffer, int position, byte bits)
        {
            int bytePos = position >> 3;
            int bitOffset = position & 7;
            int available = buffer.Length - bytePos;

            fixed (byte* b = &buffer[bytePos])
            {
                ulong raw;

                if (available >= 9)
                {
                    // Fast path: enough room for ulong read + overflow byte
                    raw = LittleEndian(*(ulong*)b);
                    raw >>= bitOffset;

                    if (bits + bitOffset > 64)
                    {
                        ulong highByte = (ulong)b[8] << (64 - bitOffset);
                        raw |= highByte;
                    }
                }
                else
                {
                    // Safe path: near end of buffer, read byte-by-byte
                    // Assembles in little-endian order, no endian swap needed
                    raw = 0;
                    int toCopy = available < 8 ? available : 8;
                    for (int i = 0; i < toCopy; i++)
                        raw |= (ulong)b[i] << (i * 8);

                    raw >>= bitOffset;
                }

                ulong mask = bits == 64 ? ~0UL : (1UL << bits) - 1;
                return raw & mask;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static unsafe void WriteWord(byte[] buffer, int position, ulong data, byte bits)
        {
            int bytePos = position >> 3;
            int bitOffset = position & 7;

            if (buffer.Length - bytePos < 9)
            {
                WritePartial(buffer, position, data, bits);
                return;
            }

            fixed (byte* b = &buffer[bytePos])
            {
                ulong dataMask = bits == 64 ? ~0UL : (1UL << bits) - 1;
                ulong maskedData = data & dataMask;
                ulong shifted = maskedData << bitOffset;
                ulong writeMask = dataMask << bitOffset;
                ulong existing = LittleEndian(*(ulong*)b);

                *(ulong*)b = LittleEndian((existing & ~writeMask) | shifted);

                int overflow = bits + bitOffset - 64;
                if (overflow > 0)
                {
                    byte* b8 = b + 8;
                    byte highData = (byte)(maskedData >> (64 - bitOffset));
                    byte highMask = (byte)((1 << overflow) - 1);
                    *b8 = (byte)((*b8 & ~highMask) | (highData & highMask));
                }
            }
        }

        private static void WritePartial(byte[] buffer, int positionInBits, ulong data, byte bits)
        {
            if (bits > 64)
                throw new ArgumentOutOfRangeException(nameof(bits), "Cannot write more than 64 bits at a time.");

            int bitsLeft = bits;

            while (bitsLeft > 0)
            {
                int bytePos = positionInBits >> 3;
                int bitOffset = positionInBits & 7;
                int bitsToWrite = Math.Min(bitsLeft, 8 - bitOffset);

                byte mask = (byte)((1 << bitsToWrite) - 1);
                byte value = (byte)((data >> (bits - bitsLeft)) & mask);

                buffer[bytePos] &= (byte)~(mask << bitOffset); // Clear the bits to be written
                buffer[bytePos] |= (byte)(value << bitOffset); // Set the bits

                bitsLeft -= bitsToWrite;
                positionInBits += bitsToWrite;
            }
        }

        internal static unsafe void Copy(byte[] source, int origin, byte[] target, int position, int bits, bool padded)
        {
            bool shared = ReferenceEquals(source, target);
            // Rightward overlapping views require the tail first even when only
            // the final byte is partial. Span.CopyTo handles whole bytes itself.
            if (shared && position > origin && position - origin < bits && ((position | origin | bits) & 7) != 0)
            {
                while (bits > 0)
                {
                    byte chunk = (byte)Math.Min(64, bits);
                    bits -= chunk;
                    WritePartial(target, position + bits, ReadWord(source, origin + bits, chunk), chunk);
                }
                return;
            }

            if (((position | origin) & 7) == 0)
            {
                int bytes = bits >> 3;
                source.AsSpan(origin >> 3, bytes).CopyTo(target.AsSpan(position >> 3, bytes));
                if ((bits & 7) != 0)
                    WriteWord(target, position + (bytes << 3), source[(origin >> 3) + bytes], (byte)(bits & 7));
                return;
            }

            if ((origin & 7) == 0 && bits >= 80 && padded && !shared)
            {
                fixed (byte* src = &source[origin >> 3])
                fixed (byte* dst = &target[position >> 3])
                    CopyByteAlignedSourceToUnalignedDestination(src, dst, position & 7, bits);
                return;
            }

            while (bits >= 64)
            {
                WriteWord(target, position, ReadWord(source, origin, 64), 64);
                origin += 64;
                position += 64;
                bits -= 64;
            }

            if (bits != 0)
                WriteWord(target, position, ReadWord(source, origin, (byte)bits), (byte)bits);
        }

        internal static unsafe void ReadBytes(byte[] source, int position, Span<byte> destination)
        {
            int count = destination.Length;
            int bitOffset = position & 7;
            int bytePos = position >> 3;
            if (bitOffset == 0)
            {
                source.AsSpan(bytePos, count).CopyTo(destination);
                return;
            }

            // A validated, unaligned byte range necessarily has the last carry byte.
            // Keep the forward read-ahead order when destination aliases the source.
            int fullChunks = count >> 3;
            if (fullChunks > 0)
            {
                int invOffset = 64 - bitOffset;
                fixed (byte* srcBase = &source[bytePos])
                fixed (byte* dstBase = destination)
                {
                    ulong current = LittleEndian(*(ulong*)srcBase);
                    int i = 0;
                    for (; i < fullChunks - 1; i++)
                    {
                        ulong next = LittleEndian(*(ulong*)(srcBase + ((i + 1) << 3)));
                        ulong combined = LittleEndian((current >> bitOffset) | (next << invOffset));
                        *(ulong*)(dstBase + (i << 3)) = combined;
                        current = next;
                    }

                    // Final full chunk uses 1 overflow byte from srcBase + (fullChunks << 3)
                    ulong lastHigh = srcBase[fullChunks << 3];
                    ulong lastCombined = LittleEndian((current >> bitOffset) | (lastHigh << invOffset));
                    *(ulong*)(dstBase + ((fullChunks - 1) << 3)) = lastCombined;
                }
            }

            int excess = count & 7;
            if (excess == 0)
                return;

            ulong tail = ReadWord(source, position + (fullChunks << 6), (byte)(excess << 3));
            for (int i = 0; i < excess; i++)
                destination[(fullChunks << 3) + i] = (byte)(tail >> (i << 3));
        }

        // Span callers retain their original forward streaming behavior. Unlike
        // Copy, this operation does not snapshot rightward overlaps.
        internal static unsafe void WriteBytes(ReadOnlySpan<byte> bytes, byte[] target, int position, bool padded)
        {
            int bitOffset = position & 7;
            if (bitOffset == 0)
            {
                bytes.CopyTo(target.AsSpan(position >> 3, bytes.Length));
                return;
            }

            if (bytes.Length >= 8 && padded)
            {
                fixed (byte* source = bytes)
                fixed (byte* destination = &target[position >> 3])
                    CopyByteAlignedSourceToUnalignedDestination(source, destination, bitOffset, bytes.Length << 3);
                return;
            }

            while (bytes.Length >= 8)
            {
                WriteWord(target, position, BinaryPrimitives.ReadUInt64LittleEndian(bytes), 64);
                position += 64;
                bytes = bytes.Slice(8);
            }

            if (bytes.IsEmpty)
                return;

            ulong tail = 0;
            for (int i = 0; i < bytes.Length; i++)
                tail |= (ulong)bytes[i] << (i << 3);
            WriteWord(target, position, tail, (byte)(bytes.Length << 3));
        }

        // Both callers pin at least one full word of input and reserve the writer's eight padding bytes.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static unsafe void CopyByteAlignedSourceToUnalignedDestination(byte* source, byte* destination,
            int destinationBitOffset, int bits)
        {
            int excess = bits & 63;
            byte overflowMask = (byte)((1 << destinationBitOffset) - 1);
            int invOffset = 64 - destinationBitOffset;

            // Keep overflow in a register instead of storing a byte that the
            // next iteration immediately reloads as part of a larger word.
            ulong carry = (ulong)(*destination & overflowMask);
            byte* end = source + ((bits >> 6) << 3);
            do
            {
                ulong value = LittleEndian(*(ulong*)source);
                ulong result = LittleEndian(carry | (value << destinationBitOffset));
                *(ulong*)destination = result;
                carry = value >> invOffset;
                source += 8;
                destination += 8;
            } while (source < end);

            if (excess != 0)
            {
                ulong value = 0;
                for (int i = (excess - 1) >> 3; i >= 0; --i)
                    value = (value << 8) | source[i];

                ulong dataMask = (1UL << excess) - 1;
                ulong writeMask = dataMask << destinationBitOffset;
                ulong existing = LittleEndian(*(ulong*)destination);
                ulong result = (existing & ~(writeMask | overflowMask)) |
                               carry | ((value & dataMask) << destinationBitOffset);
                *(ulong*)destination = LittleEndian(result);

                int overflow = excess + destinationBitOffset - 64;
                if (overflow > 0)
                {
                    byte highMask = (byte)((1 << overflow) - 1);
                    byte highData = (byte)(value >> invOffset);
                    byte* overflowByte = destination + 8;
                    *overflowByte = (byte)((*overflowByte & ~highMask) | (highData & highMask));
                }
            }
            else
            {
                *destination = (byte)((*destination & ~overflowMask) | (byte)carry);
            }
        }
    }
}
