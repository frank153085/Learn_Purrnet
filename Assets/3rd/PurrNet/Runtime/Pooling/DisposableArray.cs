using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Packing;

namespace PurrNet.Pooling
{
    public struct DisposableArray<T> : IDisposable, IReadOnlyList<T>, IList<T>, IDuplicate<DisposableArray<T>>, IEquatable<DisposableArray<T>>
    {
        private bool _shouldDispose;
        private DisposableLease _lease;
        private int _leaseVersion;
        private T[] _array;

        public T[] array
        {
            get => isDisposed ? null : _array;
            private set => _array = value;
        }

        public void Add(T item)
        {
            throw new InvalidOperationException("Cannot add to a DisposableArray");
        }

        public void Clear()
        {
            throw new InvalidOperationException("Cannot clear a DisposableArray");
        }

        public bool Contains(T item)
        {
            if (isDisposed) throw new ObjectDisposedException(nameof(DisposableArray<T>));
            NotifyUsage();
            return Array.IndexOf(array, item, 0, Count) >= 0;
        }

        public void CopyTo(T[] array, int arrayIndex)
        {
            if (isDisposed) throw new ObjectDisposedException(nameof(DisposableArray<T>));
            NotifyUsage();
            Array.Copy(this.array, 0, array, arrayIndex, Count);
        }

        public bool Remove(T item)
        {
            throw new InvalidOperationException("Cannot remove from a DisposableArray");
        }

        public int Count { get; private set; }

        public bool IsReadOnly => false;

        public bool isDisposed => !_shouldDispose || !DisposableLeasePool.IsValid(_lease, _leaseVersion);

        internal bool SharesLeaseWith(DisposableArray<T> other) =>
            ReferenceEquals(_lease, other._lease) && _leaseVersion == other._leaseVersion &&
            !isDisposed && !other.isDisposed;

        public int IndexOf(T item)
        {
            if (isDisposed) throw new ObjectDisposedException(nameof(DisposableArray<T>));
            NotifyUsage();
            return Array.IndexOf(array, item, 0, Count);
        }

        public void Insert(int index, T item)
        {
            throw new InvalidOperationException("Cannot insert into a DisposableArray");
        }

        public void RemoveAt(int index)
        {
            throw new InvalidOperationException("Cannot remove from a DisposableArray");
        }

        public T this[int index]
        {
            get
            {
                if (isDisposed) throw new ObjectDisposedException(nameof(DisposableArray<T>));
                if (index >= Count || index < 0)
                    throw new IndexOutOfRangeException($"Index {index} is out of range for list of size {Count}.");
                return _array[index];
            }
            set
            {
                if (isDisposed) throw new ObjectDisposedException(nameof(DisposableArray<T>));
                if (index >= Count || index < 0)
                    throw new IndexOutOfRangeException($"Index {index} is out of range for list of size {Count}.");
                _array[index] = value;
            }
        }

        public static DisposableArray<T> Create(int size)
        {
            var result = CreateUninitialized(size);
            Array.Clear(result._array, 0, size);
            return result;
        }

        /// <summary>
        /// Rents an array without clearing value-type contents. The caller must overwrite every
        /// element that can become observable before reading or exposing the array.
        /// </summary>
        internal static DisposableArray<T> CreateUninitialized(int size)
        {
            var rented = ArrayPool<T>.Shared.Rent(size);
#if UNITY_EDITOR && PURR_LEAKS_CHECK
            AllocationTracker.Track(rented);
#endif
            var result = new DisposableArray<T>
            {
                array = rented,
                Count = size,
                _shouldDispose = true
            };
            result._lease = DisposableLeasePool.Rent(out result._leaseVersion);
            return result;
        }

        public static DisposableArray<T> Create(DisposableArray<T> copyFrom)
        {
            if (copyFrom.isDisposed) throw new ObjectDisposedException(nameof(DisposableArray<T>));
            var result = CreateUninitialized(copyFrom.Count);
            Array.Copy(copyFrom._array, result._array, copyFrom.Count);
            return result;
        }

        public static DisposableArray<T> Create(IList<T> copyFrom)
        {
            var result = CreateUninitialized(copyFrom.Count);
            try
            {
                copyFrom.CopyTo(result._array, 0);
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        public static DisposableArray<T> Create(T[] copyFrom) => CopyElements(copyFrom, copyFrom.Length);

        private static DisposableArray<T> CopyElements(T[] source, int count, DisposableArray<T> owner = default)
        {
            var result = CreateUninitialized(count);
            try
            {
                if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                {
                    for (int i = 0; i < count; i++)
                    {
                        // A custom copier can return or resize the source during this call.
                        // Never expose a ref into pooled storage across user code.
                        var item = source[i];
                        var copy = PurrCopy<T>.Copy(in item);
                        if (owner._lease != null && owner.isDisposed)
                            throw new ObjectDisposedException(nameof(DisposableArray<T>));
                        result._array[i] = copy;
                    }
                }
                else Array.Copy(source, result._array, count);
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            if (!DisposableLeasePool.TryReturn(_lease, _leaseVersion)) return;
            var rented = _array;
            this = default;
#if UNITY_EDITOR && PURR_LEAKS_CHECK
            AllocationTracker.UnTrack(rented);
#endif
            ArrayPool<T>.Shared.Return(rented, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        }

        public Enumerator GetEnumerator()
        {
            if (isDisposed) throw new ObjectDisposedException(nameof(DisposableArray<T>));
            NotifyUsage();
            return new Enumerator(this);
        }

        IEnumerator<T> IEnumerable<T>.GetEnumerator()
        {
            if (isDisposed) throw new ObjectDisposedException(nameof(DisposableArray<T>));
            NotifyUsage();
            return GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator()
        {
            if (isDisposed) throw new ObjectDisposedException(nameof(DisposableArray<T>));
            NotifyUsage();
            return GetEnumerator();
        }

        public struct Enumerator : IEnumerator<T>
        {
            private readonly DisposableArray<T> _source;
            private int _index;

            internal Enumerator(DisposableArray<T> source)
            {
                _source = source;
                _index = -1;
            }

            public bool MoveNext()
            {
                if (_source.isDisposed) throw new ObjectDisposedException(nameof(DisposableArray<T>));
                int next = _index + 1;
                if (next >= _source.Count)
                    return false;
                _index = next;
                return true;
            }

            public void Reset()
            {
                _index = -1;
            }

            public T Current => _source[_index];

            object IEnumerator.Current => Current;

            public void Dispose()
            {
            }
        }

        /// <summary>
        /// Grows the logical count to at least <paramref name="valueCount"/> and clears new elements.
        /// Requests at or below the current count leave the array and lease unchanged.
        /// </summary>
        /// <remarks>
        /// Growth replaces this value and expires old copies and enumerators. Call on a writable
        /// variable or ref parameter, then dispose that updated value in a finally block.
        /// </remarks>
        public void Resize(int valueCount)
        {
            if (isDisposed) throw new ObjectDisposedException(nameof(DisposableArray<T>));
            if (Count >= valueCount)
                return;

            // The buffer is part of the lease. All struct copies and enumerators
            // must expire before the previous array can be rented again.
            var replacement = CreateUninitialized(valueCount);
            Array.Copy(_array, replacement._array, Count);
            Array.Clear(replacement._array, Count, valueCount - Count);
            Dispose();
            this = replacement;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void NotifyUsage()
        {
#if UNITY_EDITOR && PURR_LEAKS_CHECK
            AllocationTracker.UpdateUsage(array);
#endif
        }

        /// <summary>
        /// Creates an independently owned copy. A regular struct assignment aliases the
        /// same pooled collection and must not be disposed independently.
        /// </summary>
        public DisposableArray<T> Duplicate()
        {
            if (isDisposed)
                return default;

            return CopyElements(_array, Count, this);
        }

        public bool Equals(DisposableArray<T> other)
        {
            if (isDisposed || other.isDisposed)
                return isDisposed == other.isDisposed;
            if (Count != other.Count)
                return false;

            if (!RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                return Count == 0 || PurrEquality<T>.MemEquals(ref array[0], ref other.array[0], Count);

            for (int i = 0; i < Count; i++)
            {
                if (!Packer.AreEqualRef(ref array[i], ref other.array[i]))
                    return false;
            }

            return true;
        }
    }
}
