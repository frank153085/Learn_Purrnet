using System.Collections.Generic;
using PurrNet.Packing;
using PurrNet.Pooling;

namespace PurrNet.Modules
{
    // Scene removal applies to identity and child calls only. Static calls live for the module's lifetime.
    [DontPack]
    internal readonly struct RPCReplayBuffer
    {
        private readonly IdentityCalls<NetworkIdentityRPCHeader> _instances;
        private readonly IdentityCalls<NetworkModuleRPCHeader> _children;
        private readonly Dictionary<RPC_ID, RPC_DATA_BASE<StaticRPCHeader>> _staticKeys;
        private readonly List<RPC_DATA_BASE<StaticRPCHeader>> _staticOrder;

        private RPCReplayBuffer(IdentityCalls<NetworkIdentityRPCHeader> instances,
            IdentityCalls<NetworkModuleRPCHeader> children)
        {
            _instances = instances;
            _children = children;
            _staticKeys = new();
            _staticOrder = new();
        }

        public static RPCReplayBuffer Create() => new(IdentityCalls<NetworkIdentityRPCHeader>.Create(),
            IdentityCalls<NetworkModuleRPCHeader>.Create());

        public bool hasIdentityCalls => _instances.hasCalls || _children.hasCalls;
        public int staticCount => _staticOrder.Count;
        public RPC_DATA_BASE<StaticRPCHeader> GetStatic(int index) => _staticOrder[index];

        public bool TryGetInstances(SceneID scene, NetworkID id, out List<RPC_DATA_BASE<NetworkIdentityRPCHeader>> calls)
            => _instances.TryGet(scene, id, out calls);

        public bool TryGetChildren(SceneID scene, NetworkID id, out List<RPC_DATA_BASE<NetworkModuleRPCHeader>> calls)
            => _children.TryGet(scene, id, out calls);

        public void Remove(SceneID scene, NetworkID id)
        {
            _instances.Remove((scene, id));
            _children.Remove((scene, id));
        }

        public void RemoveScene(SceneID scene)
        {
            _instances.RemoveScene(scene);
            _children.RemoveScene(scene);
        }

        public void Clear()
        {
            _instances.Clear();
            _children.Clear();
            Release(_staticOrder);
            _staticKeys.Clear();
        }

        private static void Release<T>(List<RPC_DATA_BASE<T>> calls)
        {
            for (int i = 0; i < calls.Count; i++)
                calls[i].stream.Dispose();
            calls.Clear();
        }

        public void Append(in RPCPacket packet, in RPCSignature signature)
            => _instances.Append(new RPC_ID(packet, Target(signature)), packet.header, packet.data, signature);

        public void Append(in ChildRPCPacket packet, in RPCSignature signature)
            => _children.Append(new RPC_ID(packet, Target(signature)), packet.header, packet.data, signature);

        public void Append(in StaticRPCPacket packet, in RPCSignature signature)
        {
            var key = new RPC_ID(packet, Target(signature));
            if (!IsMultiTarget(signature))
            {
                WriteOne(_staticKeys, _staticOrder, key, packet.header, packet.data, signature);
                return;
            }

            using var targets = signature.GetTargets();
            WriteMany(_staticKeys, _staticOrder, key, packet.header, packet.data, signature, targets);
        }

        private static PlayerID Target(in RPCSignature signature) =>
            signature.type == RPCType.TargetRPC ? signature.targetPlayer.GetValueOrDefault() : default;

        private static bool IsMultiTarget(in RPCSignature signature) =>
            signature.type == RPCType.TargetRPC && !signature.targetPlayer.HasValue &&
            (signature.targetPlayerList != null || signature.targetPlayerEnumerable != null);

        private static void WriteMany<T>(Dictionary<RPC_ID, RPC_DATA_BASE<T>> keys, List<RPC_DATA_BASE<T>> order,
            in RPC_ID key, in T header, BitData bits, in RPCSignature signature, DisposableList<PlayerID> targets)
        {
            var single = signature;
            single.targetPlayerList = null;
            single.targetPlayerEnumerable = null;
            for (int i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                single.targetPlayer = target;
                WriteOne(keys, order, new RPC_ID(key, target), header, bits, single);
            }
        }

        private static void WriteOne<T>(Dictionary<RPC_ID, RPC_DATA_BASE<T>> keys, List<RPC_DATA_BASE<T>> order,
            RPC_ID key, in T header, BitData bits, in RPCSignature signature)
        {
            if (keys.TryGetValue(key, out var existing))
            {
                // Updating a key preserves its first sender, delivery policy and replay position.
                existing.stream.ResetPosition();
                existing.stream.WriteBitDataWithoutConsumingIt(bits);
                return;
            }

            var stream = RPCModule.AllocStream(false);
            stream.WriteBitDataWithoutConsumingIt(bits);
            var entry = new RPC_DATA_BASE<T> { rpcid = key, header = header, sig = signature, stream = stream };
            keys.Add(key, entry);
            order.Add(entry);
        }

        [DontPack]
        private readonly struct IdentityCalls<T>
        {
            private readonly Dictionary<RPC_ID, RPC_DATA_BASE<T>> _keys;
            private readonly Dictionary<(SceneID scene, NetworkID id), List<RPC_DATA_BASE<T>>> _buckets;

            private IdentityCalls(Dictionary<RPC_ID, RPC_DATA_BASE<T>> keys)
            {
                _keys = keys;
                _buckets = new();
            }

            public static IdentityCalls<T> Create() => new(new Dictionary<RPC_ID, RPC_DATA_BASE<T>>());
            public bool hasCalls => _buckets.Count > 0;

            public bool TryGet(SceneID scene, NetworkID id, out List<RPC_DATA_BASE<T>> calls)
                => _buckets.TryGetValue((scene, id), out calls);

            public void Append(in RPC_ID key, in T header, BitData bits, in RPCSignature signature)
            {
                if (!IsMultiTarget(signature))
                {
                    WriteOne(_keys, GetOrCreate(key), key, header, bits, signature);
                    return;
                }

                // Snapshot first. An empty or throwing target sequence must not create a bucket.
                using var targets = signature.GetTargets();
                if (targets.Count > 0)
                    WriteMany(_keys, GetOrCreate(key), key, header, bits, signature, targets);
            }

            private List<RPC_DATA_BASE<T>> GetOrCreate(in RPC_ID key)
            {
                var identity = (key.sceneId, key.networkId);
                if (!_buckets.TryGetValue(identity, out var order))
                    _buckets.Add(identity, order = new List<RPC_DATA_BASE<T>>());
                return order;
            }

            public void Remove((SceneID scene, NetworkID id) identity)
            {
                if (!_buckets.Remove(identity, out var calls))
                    return;

                for (int i = 0; i < calls.Count; i++)
                    _keys.Remove(calls[i].rpcid);
                Release(calls);
            }

            public void Clear()
            {
                foreach (var calls in _buckets.Values)
                    Release(calls);
                _buckets.Clear();
                _keys.Clear();
            }

            public void RemoveScene(SceneID scene)
            {
                var identities = ListPool<(SceneID scene, NetworkID id)>.Instantiate();
                foreach (var identity in _buckets.Keys)
                {
                    if (identity.scene == scene)
                        identities.Add(identity);
                }

                for (int i = 0; i < identities.Count; i++)
                    Remove(identities[i]);

                ListPool<(SceneID scene, NetworkID id)>.Destroy(identities);
            }
        }
    }
}
