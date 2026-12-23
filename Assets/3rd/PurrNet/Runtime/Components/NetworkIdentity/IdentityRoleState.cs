using PurrNet.Modules;

namespace PurrNet
{
    // Stored inline. The host may mark its client side spawned before that side binds a hierarchy.
    [DontPack]
    internal struct IdentityRoleState
    {
        public NetworkID? id;
        public PlayerID? owner;
        public bool isSpawned;
        public HierarchyV2 hierarchy { get; private set; }

        public void Bind(HierarchyV2 source)
        {
            isSpawned = true;
            hierarchy = source;
            owner = null;
        }

        public void ResetForPool()
        {
            // The original hierarchy can still be needed by OnDestroy.
            isSpawned = false;
            id = null;
            owner = null;
        }
    }
}
