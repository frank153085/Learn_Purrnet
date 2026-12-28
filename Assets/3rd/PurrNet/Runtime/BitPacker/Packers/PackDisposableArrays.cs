using PurrNet.Pooling;

namespace PurrNet.Packing
{
    public static class PackDisposableArrays
    {
        public static bool WriteDisposableArrayDelta<T>(BitPacker packer, DisposableArray<T> oldValue, DisposableArray<T> newValue)
        {
            using var oldDisposableList = oldValue.isDisposed ? default : DisposableList<T>.Create(oldValue);
            using var newDisposableList = newValue.isDisposed ? default : DisposableList<T>.Create(newValue);
            return DeltaPacker<DisposableList<T>>.Write(packer, oldDisposableList, newDisposableList);
        }

        public static void ReadDisposablArrayDelta<T>(BitPacker packer, DisposableArray<T> oldValue, ref DisposableArray<T> value)
        {
            using var oldDisposableList = oldValue.isDisposed ? default : DisposableList<T>.Create(oldValue);
            DisposableList<T> newDisposableList = default;

            try
            {
                DeltaPacker<DisposableList<T>>.Read(packer, oldDisposableList, ref newDisposableList);

                if (value.SharesLeaseWith(oldValue))
                    value = default;
                if (newDisposableList.isDisposed)
                {
                    value.Dispose();
                    return;
                }

                if (value.isDisposed || value.Count != newDisposableList.Count)
                {
                    // Resize only grows. A shorter delta must retire the previous output
                    // without exposing its tail or returning the baseline's lease.
                    var replacement = DisposableArray<T>.Create(newDisposableList.rawList);
                    value.Dispose();
                    value = replacement;
                }
                else newDisposableList.CopyTo(value.array, 0);
            }
            finally { newDisposableList.Dispose(); }
        }
    }
}
