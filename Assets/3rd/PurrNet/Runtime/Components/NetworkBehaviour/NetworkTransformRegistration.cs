using System.Runtime.CompilerServices;
using PurrNet.Modules;

namespace PurrNet
{
    // A host shares one transform between two modules. Each side owns a slot,
    // but in-flight packets refer to the transform's shared id and lifetime.
    [DontPack]
    internal struct NetworkTransformRegistration
    {
        private int _clientIndex;
        private int _serverIndex;

        public static NetworkTransformRegistration Empty => new NetworkTransformRegistration
        {
            _clientIndex = -1,
            _serverIndex = -1
        };

        // Read directly in packet loops to avoid an extra struct return on Mono.
        public NetworkID id;
        public uint life { get; private set; }
        public bool registered { get; private set; }
        public NetworkTransformModule server { get; private set; }
        public NetworkTransformModule client { get; private set; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int GetIndex(bool asServer) => asServer ? _serverIndex : _clientIndex;

        public void Register(NetworkTransformModule module, bool asServer, int index, NetworkID networkId)
        {
            if (asServer)
            {
                _serverIndex = index;
                server = module;
            }
            else
            {
                _clientIndex = index;
                client = module;
            }

            id = networkId;
            registered = true;
            // Reusing the same slot and network id still invalidates earlier packets.
            life++;
        }

        public void Unregister(NetworkTransformModule module, bool asServer)
        {
            if (asServer)
            {
                _serverIndex = -1;
                if (server == module)
                    server = null;
            }
            else
            {
                _clientIndex = -1;
                if (client == module)
                    client = null;
            }

            registered = _clientIndex >= 0 || _serverIndex >= 0;
            if (!registered)
                id = default;
        }

        public void PromoteToServer(NetworkTransformModule module)
        {
            // Promotion transfers an existing slot without starting a new lifetime.
            _serverIndex = _clientIndex;
            _clientIndex = -1;
            if (client == module)
            {
                client = null;
                server = module;
            }
        }
    }
}
