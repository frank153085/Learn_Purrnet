using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Modules;

namespace PurrNet
{
    public partial class NetworkIdentity
    {
        [NonSerialized] private IdentityModuleRegistry _moduleRegistry = IdentityModuleRegistry.Create();

        public IReadOnlyList<NetworkModule> modules => _moduleRegistry.registered;

        [UsedByIL]
        public void RegisterModuleInternal(string moduleName, string type, NetworkModule module, bool isNetworkIdentity) =>
            _moduleRegistry.Register(this, moduleName, type, module, isNetworkIdentity);

        public bool TryGetModule(int moduleId, out NetworkModule module) =>
            _moduleRegistry.TryGet(moduleId, out module);

        internal string DescribeMissingModule(int moduleId, bool asServer) =>
            _moduleRegistry.DescribeMissing(this, moduleId, asServer);
    }

    // RPCs address every slot, including null declarations. Callbacks and the public
    // modules view share one stable list of the non-null modules in registration order.
    [DontPack]
    internal struct IdentityModuleRegistry
    {
        private List<NetworkModule> _slots;
        private Dictionary<int, string> _nullModules;
        private byte _nextId;
        public List<NetworkModule> registered { get; private set; }

        public static IdentityModuleRegistry Create() => new IdentityModuleRegistry
        {
            registered = new List<NetworkModule>(),
            _slots = new List<NetworkModule>()
        };

        public void Register(NetworkIdentity identity, string moduleName, string type, NetworkModule module,
            bool isNetworkIdentity)
        {
            if (_nextId >= byte.MaxValue)
            {
                throw new Exception($"Too many modules in {identity.GetType().Name}! Max is {byte.MaxValue}.\n" +
                                    "This could also happen with circular dependencies.");
            }

            if (module == null)
            {
                (_nullModules ??= new Dictionary<int, string>())[_nextId] = $"{type} {moduleName}";
                ++_nextId;
                _slots.Add(null);

                if (isNetworkIdentity)
                {
                    PurrLogger.LogWarning($"Module in {identity.GetType().Name} is null: <i>{type}</i> {moduleName};\n" +
                                          "You can initialize it on Awake or override OnInitializeModules.",
                        identity);
                }

                return;
            }

            module.SetComponentParent(identity, _nextId++, moduleName);
            _slots.Add(module);
            registered.Add(module);
        }

        public bool TryGet(int moduleId, out NetworkModule module)
        {
            if ((uint)moduleId >= (uint)_slots.Count)
            {
                module = null;
                return false;
            }

            module = _slots[moduleId];
            return module != null;
        }

        public string DescribeMissing(NetworkIdentity identity, int moduleId, bool asServer)
        {
            var side = asServer ? "server" : "client";

            if (_nullModules != null && _nullModules.TryGetValue(moduleId, out var nullModule))
            {
                return $"Module <i>{nullModule}</i> (id {moduleId}) on '{identity.name}' ({identity.GetType().Name}) is null on the {side}, " +
                       "but the other side has it and sent it an RPC. Network modules must exist on both sides before spawn: " +
                       "initialize it in its field declaration, in Awake, or by overriding OnInitializeModules.";
            }

            return $"Module id {moduleId} doesn't exist on '{identity.name}' ({identity.GetType().Name}) on the {side}, which only has {_slots.Count} modules. " +
                   "The server and client registered different modules for this object; make sure both sides use the same prefab and scripts.";
        }

        public void BeginRegistration()
        {
            ClearSlots();
            registered.Clear();
            _nextId = 0;
        }

        public void ResetForPool()
        {
            _nextId = 0;
            ClearSlots();
            registered.Clear();
        }

        public void ClearAfterDespawn()
        {
            // Final despawn drops the lookups but does not restart ID assignment.
            registered.Clear();
            ClearSlots();
        }

        private void ClearSlots()
        {
            _slots.Clear();
            _nullModules?.Clear();
        }
    }
}
