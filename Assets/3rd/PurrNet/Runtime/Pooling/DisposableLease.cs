using System.Collections.Generic;

namespace PurrNet.Pooling
{
    internal sealed class DisposableLease
    {
        public bool isAllocated;
        public int version;
    }

    internal static class DisposableLeasePool
    {
        private static readonly object _lock = new object();
        private static Stack<DisposableLease> _pool;

        private static Stack<DisposableLease> pool => _pool ??= new Stack<DisposableLease>();

        public static DisposableLease Rent(out int version)
        {
            lock (_lock)
            {
                var leases = pool;
                var lease = leases.Count > 0 ? leases.Pop() : new DisposableLease();
                ++lease.version;
                System.Threading.Volatile.Write(ref lease.isAllocated, true);
                version = lease.version;
                return lease;
            }
        }

        public static bool IsValid(DisposableLease lease, int version)
        {
            return lease != null && System.Threading.Volatile.Read(ref lease.isAllocated) && lease.version == version;
        }

        public static void Return(DisposableLease lease, int version) => TryReturn(lease, version);

        // Claim the right to release the backing storage before invoking any pool reset.
        // Aliases must fail even if a reset callback re-enters or a stale copy races disposal.
        public static bool TryReturn(DisposableLease lease, int version)
        {
            if (lease == null) return false;
            lock (_lock)
            {
                if (!IsValid(lease, version))
                    return false;

                System.Threading.Volatile.Write(ref lease.isAllocated, false);
                // Never make a stale (lease, version) pair valid again after wraparound.
                if (version < int.MaxValue)
                    pool.Push(lease);
                return true;
            }
        }
    }
}
