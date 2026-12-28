using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using JetBrains.Annotations;
using K4os.Compression.LZ4;
using PurrNet.Modules;
using PurrNet.Transports;
#if PURR_ENDIAN
using System.Runtime.Serialization;
#endif

namespace PurrNet.Packing
{
    [UsedImplicitly]
    public sealed partial class BitPacker : IDisposable, IDuplicate<BitPacker>, IEquatable<BitPacker>
    {
        private byte[] _buffer;
        private bool _isReading;
        public byte[] buffer => _buffer;

        public bool isWrapper { get; private set; }

        private int _positionInBits;
        private int _readStartInBits;
        private int _readEndInBits;
        private const int MAX_BIT_POSITION = int.MaxValue & ~7;

        public int positionInBits
        {
            get => _positionInBits;
        }

        public int positionInBytes => BytesForBits(_positionInBits);

        /// <summary>
        /// Bits left in the logical data, including padding in its final byte.
        /// Buffer capacity and the cursor's absolute byte offset are excluded.
        /// </summary>
        public int remainingBits => Math.Max(0, _readEndInBits - _positionInBits);

        /// <summary>Complete bytes readable from the current, possibly unaligned, cursor.</summary>
        public int remainingBytes => remainingBits >> 3;

        public int length
        {
            get
            {
                if (isWrapper || _isReading)
                    return BytesForBits(Math.Max(_readEndInBits, _positionInBits) - _readStartInBits);
                return positionInBytes - (_readStartInBits >> 3);
            }
        }

        public bool isReading => _isReading;

        public bool isWriting => !_isReading;

        [UsedImplicitly, MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AdvanceBit()
        {
            EnsureBitsExist(1);
            ++_positionInBits;
        }

        /// <summary>
        /// Pickles the current buffer into the provided BitPacker.
        /// </summary>
        public void PickleInto(BitPacker packer, LZ4Level level = LZ4Level.L00_FAST)
        {
            LZ4Pickler.Pickle(ToByteData().span, new BitPackerWrapper(packer), level);
        }

        /// <summary>
        /// Unpickles the provided ByteData into the current BitPacker.
        /// </summary>
        public void UnpickleFrom(ByteData data)
        {
            LZ4Pickler.Unpickle(data.span, new BitPackerWrapper(this));
        }

        /// <summary>
        /// Unpickles the provided BitPacker into the current BitPacker.
        /// </summary>
        public void UnpickleFrom(BitPacker data)
        {
            LZ4Pickler.Unpickle(data.ToByteData().span, new BitPackerWrapper(this));
        }

        /// <summary>
        /// Pickles the current buffer into a new BitPacker.
        /// Don't forget to dispose of the returned BitPacker.
        /// </summary>
        public BitPacker Pickle(LZ4Level level = LZ4Level.L00_FAST)
        {
            var packer = BitPackerPool.Get();
            try
            {
                packer.EnsureBitsExist(_positionInBits);
                PickleInto(packer, level);
                return packer;
            }
            catch
            {
                packer.Dispose();
                throw;
            }
        }

        public void AdvanceBytes(int count)
        {
            AdvanceBits(BitsForBytes(count));
        }

        [UsedByIL, MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int AdvanceBits(int bitCount)
        {
            EnsureBitsExist(bitCount);
            var old = _positionInBits;
            _positionInBits += bitCount;
            return old;
        }

        [UsedByIL, MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int AdvanceOneBitAndClear()
        {
            var old = _positionInBits;
            WriteBit(false);
            return old;
        }

        [UsedByIL, MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int AdvanceOneBitAndSet()
        {
            var old = _positionInBits;
            WriteBit(true);
            return old;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            EnsureBitsExist(positionInBytes << 3, BitsForBytes(sizeHint));
            return new Memory<byte>(_buffer, positionInBytes, sizeHint);
        }

        public ArraySegment<byte> AsSegment()
        {
            return new ArraySegment<byte>(_buffer, _readStartInBits >> 3, length);
        }

        public Span<byte> GetSpan(int sizeHint = 0)
        {
            EnsureBitsExist(positionInBytes << 3, BitsForBytes(sizeHint));
            return new Span<byte>(_buffer, positionInBytes, sizeHint);
        }

        public BitPacker(int initialSize = 1024)
        {
            _buffer = new byte[initialSize];
        }

        public void MakeWrapper(ByteData data)
        {
            var source = data.data ?? Array.Empty<byte>();
            if (data.offset < 0 || data.offset > source.Length)
                throw new ArgumentOutOfRangeException(nameof(data), "Invalid byte offset.");
            if (data.length < 0 || data.length > source.Length - data.offset ||
                (long)data.offset + data.length > (MAX_BIT_POSITION >> 3))
                throw new ArgumentOutOfRangeException(nameof(data), "Invalid byte length.");

            _buffer = source;
            _readStartInBits = data.offset << 3;
            _readEndInBits = (data.offset + data.length) << 3;
            _positionInBits = _readStartInBits;
            _isReading = true;
            isWrapper = true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose()
        {
            BitPackerPool.Free(this);
        }

        public ByteData ToByteData()
        {
            return new ByteData(_buffer, _readStartInBits >> 3, length);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ResetPosition()
        {
            _positionInBits = _readStartInBits;
            if (!_isReading)
                _readEndInBits = _readStartInBits;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ResetMode(bool readMode)
        {
            RecordWrittenPosition();
            _isReading = readMode;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetBitPosition(int bitPosition)
        {
            EnsureBitsExist(bitPosition, 0);
            RecordWrittenPosition();
            _positionInBits = bitPosition;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SkipBytes(int skip)
        {
            SetPositionAfterSkip((long)skip * 8);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SkipBytes(uint skip)
        {
            SetPositionAfterSkip((long)skip * 8);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ResetPositionAndMode(bool readMode)
        {
            ResetMode(readMode);
            ResetPosition();
        }

        internal void ResetForPool()
        {
            _positionInBits = 0;
            _readStartInBits = 0;
            _readEndInBits = 0;
            _isReading = false;
            if (isWrapper)
                _buffer = Array.Empty<byte>();
        }

        public void EnsurePadding()
        {
            int requiredBytes = positionInBytes + 8;
            if (requiredBytes > _buffer.Length)
                Array.Resize(ref _buffer, requiredBytes);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnsureBitExists()
        {
            if ((_positionInBits & 7) == 0)
                EnsureBitsExist(1);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnsureBitsExist(int bits)
        {
            EnsureBitsExist(_positionInBits, bits);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void EnsureBitsExist(int positionInBits, int bits)
        {
            if (!_isReading && (uint)bits <= (uint)MAX_BIT_POSITION &&
                positionInBits >= _readStartInBits && positionInBits <= MAX_BIT_POSITION - bits)
            {
                int requiredBytes = BytesForBits(positionInBits + bits) + 8;
                if (requiredBytes <= _buffer.Length)
                    return;
            }

            EnsureBitsExistSlow(positionInBits, bits);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void EnsureBitsExistSlow(int positionInBits, int bits)
        {
            if (_isReading)
            {
                EnsureReadableBits(positionInBits, bits);
                return;
            }

            if (bits < 0)
                throw new ArgumentOutOfRangeException(nameof(bits));
            if (positionInBits < _readStartInBits || (long)positionInBits + bits > MAX_BIT_POSITION)
                throw new ArgumentOutOfRangeException(nameof(positionInBits));

            int requiredBytes = BytesForBits(positionInBits + bits) + 8;
            if (requiredBytes > _buffer.Length)
            {
                int newSize = (int)Math.Max(Math.Min((long)_buffer.Length * 2, int.MaxValue), requiredBytes);
                Array.Resize(ref _buffer, newSize);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void EnsureReadableBits(int positionInBits, int bits)
        {
            CheckSourceRange(positionInBits, bits, _readEndInBits);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void CheckSourceRange(int origin, int bits, int end)
        {
            if (origin < _readStartInBits || origin > end || (uint)bits > (uint)(end - origin))
                ThrowNotEnoughReadableBits(bits);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void EnsureCopySource(int origin, int bits)
        {
            // A writer can still be filling the last byte or patching an earlier header.
            // Checking its capacity would expose unwritten bytes from a previous rental.
            int end = _isReading ? _readEndInBits : Math.Max(_readEndInBits, positionInBytes << 3);
            CheckSourceRange(origin, bits, end);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowNotEnoughReadableBits(int bits)
        {
            if (bits < 0)
                throw new ArgumentOutOfRangeException(nameof(bits));
            throw new IndexOutOfRangeException("Not enough bits in the logical data.");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void RecordWrittenPosition()
        {
            RecordWrittenEnd(_positionInBits);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void RecordWrittenEnd(int bitPosition)
        {
            if (!_isReading)
                _readEndInBits = Math.Max(_readEndInBits, BytesForBits(bitPosition) << 3);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int BytesForBits(int bits) => (bits >> 3) + ((bits & 7) == 0 ? 0 : 1);

        private static int BitsForBytes(int bytes)
        {
            if ((uint)bytes > (MAX_BIT_POSITION >> 3))
                throw new ArgumentOutOfRangeException(nameof(bytes));
            return bytes << 3;
        }

        private void SetPositionAfterSkip(long bits)
        {
            long position = _positionInBits + bits;
            if (position < _readStartInBits || position > MAX_BIT_POSITION)
                throw new IndexOutOfRangeException("Bit position is outside the logical data.");
            SetBitPosition((int)position);
        }

        [UsedByIL]
        public bool HandleNullScenarios<T>(T oldValue, T newValue, ref bool areEqual)
        {
            if (oldValue == null)
            {
                if (newValue == null)
                {
                    areEqual = true;
                    return false;
                }

                areEqual = false;
                Packer<T>.Write(this, newValue);
                return false;
            }

            if (newValue == null)
            {
                areEqual = false;
                Packer<T>.Write(this, default);
                return false;
            }

            return true;
        }

        [UsedByIL]
        public bool WriteIsNull<T>(T value) where T : class
        {
            if (value == null)
            {
                WriteBit(true);
                return false;
            }

            WriteBit(false);
            return true;
        }

        [UsedByIL]
        public bool ReadIsNull<T>(ref T value)
        {
            if (ReadBit())
            {
                value = default;
                return false;
            }

            if (value != null)
                return true;

            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                value = FactoryCache<T>.Create();

            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteBitDataWithoutConsumingIt(BitData data)
        {
            CopyBitsWithoutConsuming(data.packer, (int)data.bitOrigin.value, (int)data.bitLength.value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteBitsWithoutConsumingIt(BitPacker packer, int bits)
        {
            CopyBitsWithoutConsuming(packer, packer._readStartInBits, bits);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void WriteBitsWithoutConsumingItUnchecked(BitPacker packer, int bits)
        {
            if (bits == 0)
                return;

            EnsureBitsExist(bits);
            packer.EnsureBitsExist(packer._readStartInBits, bits);
            CopyBitsFromValidatedSource(packer, packer._readStartInBits, bits);
        }

        /// <summary>Appends <paramref name="bits"/> bits of <paramref name="packer"/> starting at its bit <paramref name="bitOrigin"/>.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void WriteBitsFrom(BitPacker packer, int bitOrigin, int bits)
        {
            CopyBitsWithoutConsuming(packer, bitOrigin, bits);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void CopyBitsWithoutConsuming(BitPacker other, int bitOrigin, int bits)
        {
            if (bits == 0)
                return;

            other.EnsureCopySource(bitOrigin, bits);
            EnsureBitsExist(bits);
            CopyBitsFromValidatedSource(other, bitOrigin, bits);
        }

        private void CopyBitsFromValidatedSource(BitPacker other, int bitOrigin, int bits)
        {
            BitBuffer.Copy(other._buffer, bitOrigin, _buffer, _positionInBits, bits, !_isReading);
            _positionInBits += bits;
        }

        public void WriteBits(BitPacker packer, int bits)
        {
            packer.EnsureCopySource(packer._positionInBits, bits);
            EnsureBitsExist(bits);

            if (bits == 0)
                return;

            int sourcePos = packer._positionInBits;
            CopyBitsFromValidatedSource(packer, sourcePos, bits);
            packer._positionInBits = sourcePos + bits;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteBits(ulong data, byte bits)
        {
            ValidateBitCount(bits);
            EnsureBitsExist(bits);
            if (bits != 0)
                WriteBitsCore(data, bits);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool WriteBit(bool data)
        {
            EnsureBitExists();
            int pos = _positionInBits;
            ref byte currentByte = ref _buffer[pos >> 3];
            int mask = 1 << (pos & 7);

            if (data)
                currentByte |= (byte)mask;
            else
                currentByte &= (byte)~mask;

            _positionInBits = pos + 1;
            return data;
        }

        /// <summary>
        /// True when a reader can take <paramref name="bits"/> more bits without running past the
        /// logical data, the same bound <see cref="EnsureBitsExist(int)"/> enforces for reads.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool HasReadableBits(int bits) =>
            _isReading && _positionInBits >= _readStartInBits && _positionInBits <= _readEndInBits &&
            (uint)bits <= (uint)(_readEndInBits - _positionInBits);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ulong PeekBitsWithoutChecks(byte bits) => BitBuffer.ReadWord(_buffer, _positionInBits, bits);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void SkipBitsWithoutChecks(int bits) => _positionInBits += bits;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool ReadBit()
        {
            int pos = _positionInBits;
            EnsureReadableBits(pos, 1);
            _positionInBits = pos + 1;
            return (_buffer[pos >> 3] & (1 << (pos & 7))) != 0;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteBitsWithoutChecks(ulong data, byte bits)
        {
            WriteBitsCore(data, bits);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void WriteBitsCore(ulong data, byte bits)
        {
            BitBuffer.WriteWord(_buffer, _positionInBits, data, bits);
            _positionInBits += bits;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong ReadBits(byte bits)
        {
            EnsureReadableBits(_positionInBits, bits);
            ValidateBitCount(bits);
            return bits == 0 ? 0 : ReadBitsCore(bits);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong ReadBitsWithoutChecks(byte bits)
        {
            return ReadBits(bits);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ValidateBitCount(byte bits)
        {
            if (bits > 64)
                ThrowInvalidBitCount();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowInvalidBitCount()
        {
            throw new ArgumentOutOfRangeException("bits", "Cannot read or write more than 64 bits at a time.");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ulong ReadBitsCore(byte bits)
        {
            ulong result = PeekBitsWithoutChecks(bits);
            _positionInBits += bits;
            return result;
        }

        /// <summary>
        /// Zero-copy view of <paramref name="byteLength"/> bytes when the reader cursor is byte-aligned.
        /// Caller must consume synchronously before the underlying buffer is recycled.
        /// </summary>
        internal ByteData ReadByteDataViewOrCopy(int byteLength)
        {
            if (byteLength == 0)
                return new ByteData(Array.Empty<byte>(), 0, 0);

            int bits = BitsForBytes(byteLength);
            EnsureReadableBits(_positionInBits, bits);

            if ((_positionInBits & 7) == 0)
            {
                int byteOffset = _positionInBits >> 3;
                _positionInBits += bits;
                return new ByteData(_buffer, byteOffset, byteLength);
            }

            byte[] buffer = new byte[byteLength];
            ReadBytes(buffer);
            return new ByteData(buffer, 0, byteLength);
        }

        public void ReadBytes(Span<byte> destination)
        {
            int bits = BitsForBytes(destination.Length);
            EnsureReadableBits(_positionInBits, bits);
            if (bits == 0)
                return;

            BitBuffer.ReadBytes(_buffer, _positionInBits, destination);
            _positionInBits += bits;
        }

        public void WriteBytes(ByteData byteData)
        {
            WriteBytes(byteData.span);
        }

        public void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            int bits = BitsForBytes(bytes.Length);
            EnsureBitsExist(bits);
            if (bits == 0)
                return;

            BitBuffer.WriteBytes(bytes, _buffer, _positionInBits, !_isReading);
            _positionInBits += bits;
        }

        public void SkipBits(int skip)
        {
            SetPositionAfterSkip(skip);
        }

        public void WriteString(Encoding encoding, string value)
        {
            if (value == null)
            {
                WriteBit(false);
                return;
            }

            int byteCount = encoding.GetByteCount(value);
            int totalBits = checked(32 + BitsForBytes(byteCount));
            EnsureBitsExist(totalBits);

            // Null flag (1 bit) + length (31 bits) in a single write
            WriteBitsCore(1UL | ((ulong)(uint)byteCount << 1), 32);

            if (byteCount == 0)
                return;

            if ((_positionInBits & 7) == 0)
            {
                encoding.GetBytes(value, _buffer.AsSpan(_positionInBits >> 3, byteCount));
                _positionInBits += BitsForBytes(byteCount);
                return;
            }

            byte[] rented = null;
            Span<byte> temp = byteCount <= 256
                ? stackalloc byte[byteCount]
                : (rented = ArrayPool<byte>.Shared.Rent(byteCount)).AsSpan(0, byteCount);

            try
            {
                encoding.GetBytes(value, temp);
                WriteBytes(temp);
            }
            finally
            {
                if (rented != null)
                    ArrayPool<byte>.Shared.Return(rented);
            }
        }

        public string ReadString(Encoding encoding)
        {
            int start = _positionInBits;
            try
            {
                return ReadStringCore(encoding);
            }
            catch
            {
                // The header and payload are a single read, even for decoding errors.
                _positionInBits = start;
                throw;
            }
        }

        private string ReadStringCore(Encoding encoding)
        {
            // Null flag
            if (!ReadBit())
                return null;

            // Length
            int len = (int)ReadBits(31);
            DeserializationLimits.ValidateByteLength(this, len);

            if (len == 0)
                return string.Empty;

            if ((_positionInBits & 7) == 0)
            {
                int bits = BitsForBytes(len);
                EnsureReadableBits(_positionInBits, bits);
                string result = encoding.GetString(_buffer, _positionInBits >> 3, len);
                _positionInBits += bits;
                return result;
            }

            byte[] rented = null;
            Span<byte> temp = len <= 256
                ? stackalloc byte[len]
                : (rented = ArrayPool<byte>.Shared.Rent(len)).AsSpan(0, len);

            try
            {
                ReadBytes(temp);
                return encoding.GetString(temp);
            }
            finally
            {
                if (rented != null)
                    ArrayPool<byte>.Shared.Return(rented);
            }
        }

        public char ReadChar()
        {
            return (char)ReadBits(8);
        }

        [UsedByIL]
        public void ResetFlagAtAndMovePosition(int positionInBits)
        {
            EnsureBitsExist(positionInBits, 1);
            var byteIdx = positionInBits >> 3;
            int bitOffset = positionInBits & 7;

            ref var currentByte = ref _buffer[byteIdx];
            currentByte &= (byte)~(1 << bitOffset);

            RecordWrittenPosition();
            _positionInBits = positionInBits + 1;
        }

        [UsedByIL]
        public void WriteAt(int positionInBits, bool data)
        {
            EnsureBitsExist(positionInBits, 1);
            var byteIdx = positionInBits >> 3;
            int bitOffset = positionInBits & 7;

            ref var currentByte = ref _buffer[byteIdx];

            if (data)
                currentByte |= (byte)(1 << bitOffset);
            else currentByte &= (byte)~(1 << bitOffset);
            RecordWrittenEnd(positionInBits + 1);
        }

        public void WriteBitsAt(int positionInBits, ulong data, byte bits)
        {
            ValidateBitCount(bits);
            EnsureBitsExist(positionInBits, bits);
            BitBuffer.WriteWord(_buffer, positionInBits, data, bits);
            RecordWrittenEnd(positionInBits + bits);
        }

        public BitPacker Duplicate()
        {
            var newPacker = BitPackerPool.Get();
            int len = length;
            int bits = BitsForBytes(len);
            newPacker.EnsureBitsExist(bits);
            Array.Copy(_buffer, _readStartInBits >> 3, newPacker.buffer, 0, len);
            newPacker._readEndInBits = bits;
            // newPacker._positionInBits = _positionInBits; // this is intentionally not copied
            return newPacker;
        }

        public bool Equals(BitPacker other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null) return false;
            if (_positionInBits != other._positionInBits) return false;

            int fullBytes = _positionInBits >> 3;
            int tailBits = _positionInBits & 7;

            // Compare full bytes
            if (!_buffer.AsSpan(0, fullBytes).SequenceEqual(other._buffer.AsSpan(0, fullBytes)))
                return false;

            // Compare tail bits
            if (tailBits != 0)
            {
                byte mask = (byte)((1 << tailBits) - 1);
                if ((_buffer[fullBytes] & mask) != (other._buffer[fullBytes] & mask))
                    return false;
            }

            return true;
        }

        public uint GetDeterministicHash32()
        {
            var hash64 = GetDeterministicHash64();
            return (uint)(hash64 ^ (hash64 >> 32));
        }

        public unsafe ulong GetDeterministicHash64()
        {
            const ulong offset = 14695981039346656037UL;
            const ulong prime = 1099511628211UL;

            int bits = _positionInBits;
            int fullBytes = bits >> 3;

            ulong hash = offset;

            fixed (byte* ptr = _buffer)
            {
                int i = 0;
                // Process 8 bytes at a time
                for (; i + 8 <= fullBytes; i += 8)
                {
                    ulong chunk = *(ulong*)(ptr + i);
                    hash ^= chunk;
                    hash *= prime;
                }
                // Remaining bytes
                for (; i < fullBytes; i++)
                {
                    hash ^= ptr[i];
                    hash *= prime;
                }
            }

            int tailBits = bits & 7;
            if (tailBits != 0)
            {
                byte mask = (byte)((1 << tailBits) - 1);
                hash ^= (byte)(_buffer[fullBytes] & mask);
                hash *= prime;
                hash ^= (byte)tailBits;
                hash *= prime;
            }

            hash ^= (uint)bits;
            hash *= prime;

            return hash;
        }
    }
}
