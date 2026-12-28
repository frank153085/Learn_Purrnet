using System.ComponentModel;
using System.Reflection;
using PurrNet.Logging;

namespace PurrNet
{
    public partial class NetworkReflection
    {
        [EditorBrowsable(EditorBrowsableState.Never)]
        [System.ThreadStatic] public static bool __bypassMethodDispatch;

        [System.NonSerialized] private ReflectedMethod[] _reflectedMethods;
        private FieldInfo _backReferenceField;

        void InitMethodTracking()
        {
            if (_trackedMethods == null || _trackedMethods.Count == 0)
                return;

            _reflectedMethods = new ReflectedMethod[_trackedMethods.Count];

            for (var i = 0; i < _trackedMethods.Count; i++)
                _reflectedMethods[i] = new ReflectedMethod(_trackedBehaviour, _trackedMethods[i]);

            _backReferenceField = _boundTarget.GetType().GetField("__purrnet_reflection",
                BindingFlags.Public | BindingFlags.Instance);
            if (_backReferenceField?.FieldType == typeof(NetworkReflection))
                _backReferenceField.SetValue(_boundTarget, this);
            else
                PurrLogger.LogError($"Missing reflection RPC injection for {_boundTarget.GetType().Name}", this);
        }

        private void ClearMethodTracking()
        {
            // A newer tracker may have claimed the same target before this one was destroyed.
            if (_backReferenceField != null && !ReferenceEquals(_boundTarget, null) &&
                ReferenceEquals(_backReferenceField.GetValue(_boundTarget), this))
                _backReferenceField.SetValue(_boundTarget, null);

            _backReferenceField = null;
            _reflectedMethods = null;
        }

        protected override void OnDestroy()
        {
            try { base.OnDestroy(); }
            finally { ReleaseTracking(); }
        }

        /// <summary>
        /// Called by IL-injected dispatch code on target methods.
        /// Returns true if the call was dispatched as an RPC (caller should return).
        /// Returns false if the method should execute locally.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public bool TryDispatchMethod(string methodName, object[] args)
        {
            if (!isSpawned || !_boundTarget || !ReferenceEquals(_boundTarget, _trackedBehaviour) || _reflectedMethods == null)
                return false;

            for (int i = 0; i < _reflectedMethods.Length; i++)
            {
                if (_reflectedMethods[i].name != methodName)
                    continue;

                var method = _reflectedMethods[i];

                if (method.Resolve(args) == null)
                {
                    PurrLogger.LogError($"Cannot uniquely resolve {methodName} at slot {i} on {name}", this);
                    return false;
                }

                switch (method.rpcType)
                {
                    case ReflectionRPCType.ServerRpc:
                        if (isServer)
                            return false;
                        MethodForwardToServer(i, args);
                        return true;

                    case ReflectionRPCType.ObserversRpc:
                        SendMethodToObservers(i, args);
                        return true;
                }
            }

            return false;
        }

        private void SendMethodToObservers(int methodIndex, object[] args)
        {
            if (isServer)
                MethodBroadcastToObservers(methodIndex, args);
            else
                MethodForwardToServerThenBroadcast(methodIndex, args);
        }

        [ServerRpc(requireOwnership: false)]
        private void MethodForwardToServer(int methodIndex, object[] args)
        {
            ExecuteMethodLocally(methodIndex, args, ReflectionRPCType.ServerRpc);
        }

        [ServerRpc(requireOwnership: false)]
        private void MethodForwardToServerThenBroadcast(int methodIndex, object[] args)
        {
            if (ResolveInbound(methodIndex, args, ReflectionRPCType.ObserversRpc) != null)
                MethodBroadcastToObservers(methodIndex, args);
        }

        [ObserversRpc(runLocally: true)]
        private void MethodBroadcastToObservers(int methodIndex, object[] args)
        {
            ExecuteMethodLocally(methodIndex, args, ReflectionRPCType.ObserversRpc);
        }

        private MethodInfo ResolveInbound(int index, object[] args, ReflectionRPCType route)
        {
            if (!EnsureTracking()) return null;
            if (_reflectedMethods == null || index < 0 || index >= _reflectedMethods.Length ||
                _reflectedMethods[index].rpcType != route)
            {
                PurrLogger.LogError($"Invalid {route} method index {index} on {name}", this);
                return null;
            }

            var slot = _reflectedMethods[index];
            var method = slot.Resolve(args);
            if (method == null)
                PurrLogger.LogError($"Cannot uniquely resolve {slot.name} at slot {index} on {name}", this);
            return method;
        }

        private void ExecuteMethodLocally(int index, object[] args, ReflectionRPCType route)
        {
            var method = ResolveInbound(index, args, route);
            if (method == null) return;

            bool previous = __bypassMethodDispatch;
            __bypassMethodDispatch = true;
            try { method.Invoke(_boundTarget, args); }
            finally { __bypassMethodDispatch = previous; }
        }
    }
}
