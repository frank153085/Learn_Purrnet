using System;
using System.Collections.Generic;
using System.Reflection;
using PurrNet.Logging;

namespace PurrNet.Modules
{
    internal static class GenericRpcDispatch
    {
        private static readonly Dictionary<GenericRpcKey, MethodInfo> _staticHandlers = new();
        private static readonly Dictionary<GenericRpcKey, MethodInfo> _instanceHandlers = new();

        // The generated receiver transfers both pooled argument arrays to this call.
        // Only the cloned type list in a cache key may outlive the invocation.
        internal static object Invoke(RuntimeTypeHandle type, object target, string methodName, in GenericRPCHeader header)
        {
            try
            {
                bool isStatic = target == null;
                var cache = isStatic ? _staticHandlers : _instanceHandlers;
                var key = new GenericRpcKey(type.Value, methodName, header.types);
                if (!cache.TryGetValue(key, out var method))
                {
                    var flags = isStatic ? BindingFlags.Static : BindingFlags.Instance;
                    var definition = Type.GetTypeFromHandle(type).GetMethod(methodName,
                        BindingFlags.NonPublic | BindingFlags.Public | flags);
                    method = definition?.MakeGenericMethod(header.types);
                    cache.Add(key.CloneForStorage(), method);
                }

                if (method == null)
                {
                    var kind = isStatic ? "generic static RPC" : "generic RPC";
                    PurrLogger.LogError($"Calling {kind} failed. Method '{methodName}' not found.");
                    return null;
                }

                return method.Invoke(target, header.values);
            }
            catch (TargetInvocationException error) when (error.InnerException != null)
            {
                PurrLogger.LogException(error.InnerException);
                throw BypassLoggingException.instance;
            }
            finally
            {
                if (header.types != null)
                    PreciseArrayPool<Type>.Return(header.types);
                if (header.values != null)
                    PreciseArrayPool<object>.Return(header.values);
            }
        }
    }

    internal readonly struct GenericRpcKey : IEquatable<GenericRpcKey>
    {
        readonly IntPtr _type;
        readonly string _methodName;
        readonly Type[] _types;
        readonly int _typesHash;

        public GenericRpcKey(IntPtr type, string methodName, Type[] types)
        {
            _type = type;
            _methodName = methodName;
            _types = types;

            var hash = new HashCode();
            for (int i = 0; i < types.Length; i++)
                hash.Add(types[i]);
            _typesHash = hash.ToHashCode();
        }

        // Used when storing this key in a long-lived dictionary, since the source
        // `types` array comes from a pool and gets recycled after the call.
        public GenericRpcKey CloneForStorage()
        {
            return new GenericRpcKey(_type, _methodName, (Type[])_types.Clone());
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(_type, _methodName, _typesHash);
        }

        public bool Equals(GenericRpcKey other)
        {
            if (!_type.Equals(other._type) || _methodName != other._methodName ||
                _typesHash != other._typesHash)
                return false;

            if (_types.Length != other._types.Length)
                return false;

            for (int i = 0; i < _types.Length; i++)
            {
                if (_types[i] != other._types[i])
                    return false;
            }

            return true;
        }

        public override bool Equals(object obj)
        {
            return obj is GenericRpcKey other && Equals(other);
        }
    }
}
