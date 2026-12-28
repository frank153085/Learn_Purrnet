using System;

namespace PurrNet.Packing
{
    public static class DeltaReadingScope
    {
        public static bool Continue<T>(BitPacker packer, T old, ref T newVal)
        {
            if (!packer.ReadBit())
            {
                // The destination can be another copy of the baseline's pool lease.
                var copy = Packer.Copy(old);
                if (IsDisposable<T>.value && newVal is IDisposable disposable)
                    disposable.Dispose();
                newVal = copy;
                return false;
            }
            return true;
        }

        public static bool ContinueDisposable<T>(BitPacker packer, T old, ref T newVal) where T : IDisposable
        {
            if (!packer.ReadBit())
            {
                var copy = Packer.Copy(old);
                if (typeof(T).IsValueType || newVal != null)
                    newVal.Dispose();
                newVal = copy;
                return false;
            }
            return true;
        }
    }

    internal static class IsDisposable<T>
    {
        public static readonly bool value = typeof(IDisposable).IsAssignableFrom(typeof(T));
    }
}
