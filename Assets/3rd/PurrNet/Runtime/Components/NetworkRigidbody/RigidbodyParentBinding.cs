using System.Runtime.CompilerServices;
using UnityEngine;

namespace PurrNet
{
    // A spawned soft parent takes precedence over the actual transform parent.
    // The latter is cached until a hierarchy change, even if sync is disabled.
    [DontPack]
    internal struct RigidbodyParentBinding
    {
        private Transform _cachedTransform;
        private NetworkIdentity _cachedIdentity;
        private bool _hasCachedParent;
        public NetworkIdentity soft;
        public bool ignoringChanges;

        public NetworkIdentity activeSoft => soft && soft.isSpawned ? soft : null;

        public void Invalidate()
        {
            _hasCachedParent = false;
            _cachedTransform = null;
            _cachedIdentity = null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public NetworkIdentity Resolve(Component owner, RigidbodyTransformSpace space, out bool isSoft)
        {
            if (soft && soft.isSpawned)
            {
                isSoft = true;
                return soft;
            }

            isSoft = false;
            if (space != RigidbodyTransformSpace.Local)
                return null;

            var parentTrs = owner.transform.parent;
            if (!parentTrs)
            {
                _cachedTransform = null;
                _cachedIdentity = null;
                _hasCachedParent = true;
                return null;
            }

            if (_hasCachedParent && ReferenceEquals(_cachedTransform, parentTrs))
                return _cachedIdentity;

            _cachedTransform = parentTrs;
            _cachedIdentity = parentTrs.GetComponent<NetworkIdentity>();
            _hasCachedParent = true;
            return _cachedIdentity;
        }
    }
}
