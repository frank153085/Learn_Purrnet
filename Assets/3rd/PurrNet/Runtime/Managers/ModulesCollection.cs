using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Transports;

namespace PurrNet
{
    public readonly struct ModulesCollection
    {
        private readonly Dictionary<Type, INetworkModule> _modulesMap;

        private readonly List<INetworkModule> _modules;
        private readonly List<IConnectionListener> _connectionListeners;
        private readonly List<IConnectionStateListener> _connectionStateListeners;
        private readonly List<IDataListener> _dataListeners;
        private readonly List<IFixedUpdate> _fixedUpdatesListeners;
        private readonly List<IPreFixedUpdate> _preFixedUpdatesListeners;
        private readonly List<IPostFixedUpdate> _postFixedUpdatesListeners;
        private readonly List<IBatch> _batchListeners;
        private readonly List<IPostBatch> _postBatchListeners;
        private readonly List<IDrawGizmos> _drawGizmosListeners;
        private readonly List<IUpdate> _updateListeners;
        private readonly List<ICleanup> _cleanupListeners;
        private readonly List<IFlushBatchedRPCs> _preBroadcastSentListeners;
        private readonly List<IFlushImmediateRPCs> _immediateFlushListeners;
        private readonly List<IPromoteToServerModule> _promotionListeners;
        private readonly List<ITransferToNewServer> _transferListeners;
        private readonly List<IPostTransferToNewServer> _postTransferListeners;

        private readonly IRegisterModules _manager;
        private readonly bool _asServer;

        public ModulesCollection(IRegisterModules manager, bool asServer)
        {
            _modules = new List<INetworkModule>();
            _connectionListeners = new List<IConnectionListener>();
            _connectionStateListeners = new List<IConnectionStateListener>();
            _preFixedUpdatesListeners = new List<IPreFixedUpdate>();
            _postFixedUpdatesListeners = new List<IPostFixedUpdate>();
            _dataListeners = new List<IDataListener>();
            _updateListeners = new List<IUpdate>();
            _fixedUpdatesListeners = new List<IFixedUpdate>();
            _cleanupListeners = new List<ICleanup>();
            _drawGizmosListeners = new List<IDrawGizmos>();
            _batchListeners = new List<IBatch>();
            _postBatchListeners = new List<IPostBatch>();
            _preBroadcastSentListeners = new List<IFlushBatchedRPCs>();
            _immediateFlushListeners = new List<IFlushImmediateRPCs>();
            _promotionListeners = new List<IPromoteToServerModule>();
            _transferListeners = new List<ITransferToNewServer>();
            _postTransferListeners = new List<IPostTransferToNewServer>();
            _modulesMap = new Dictionary<Type, INetworkModule>();
            _manager = manager;
            _asServer = asServer;
        }

        public bool TryGetModule<T>(out T module) where T : INetworkModule
        {
            if (_modulesMap != null && _modulesMap.Count > 0 &&
                _modulesMap.TryGetValue(typeof(T), out var moduleResult) && moduleResult is T castedMod)
            {
                module = castedMod;
                return true;
            }

            if (_modules == null)
            {
                module = default;
                return false;
            }

            for (int i = 0; i < _modules.Count; i++)
            {
                if (_modules[i] is T mod)
                {
                    module = mod;
                    return true;
                }
            }

            module = default;
            return false;
        }

        internal bool hasModules => _modules != null && _modules.Count > 0;

        public void RegisterModules()
        {
            if (_manager == null)
            {
                PurrLogger.LogError(
                    $"NetworkManager is null, cannot register modules as {(_asServer ? "Server" : "Client")}.");
                return;
            }

            bool isClientTransferring = !_asServer && _manager.isTranferingToNewServer;
            bool transferExistingClientModules = isClientTransferring && hasModules;

            if (!transferExistingClientModules)
                UnregisterModules();

            _manager.RegisterModules(this, _asServer);

            if (_manager.isPromotingToServer || transferExistingClientModules)
                return;

            for (int i = 0; i < _modules.Count; i++)
            {
                _modules[i].Enable(_asServer);
                Subscribe(_modules[i]);
            }

            if (isClientTransferring)
                TransferToNewServer();
        }

        // Capabilities are independent: e.g. the same module can both tick and flush RPCs.
        // Promotion moves subscriptions intact; only freshly enabled modules register here.
        private void Subscribe(INetworkModule module)
        {
            AddIfImplemented(module, _connectionListeners);
            AddIfImplemented(module, _connectionStateListeners);
            AddIfImplemented(module, _dataListeners);
            AddIfImplemented(module, _fixedUpdatesListeners);
            AddIfImplemented(module, _preFixedUpdatesListeners);
            AddIfImplemented(module, _postFixedUpdatesListeners);
            AddIfImplemented(module, _batchListeners);
            AddIfImplemented(module, _postBatchListeners);
            AddIfImplemented(module, _drawGizmosListeners);
            AddIfImplemented(module, _updateListeners);
            AddIfImplemented(module, _cleanupListeners);
            AddIfImplemented(module, _preBroadcastSentListeners);
            AddIfImplemented(module, _immediateFlushListeners);
            AddIfImplemented(module, _promotionListeners);
            AddIfImplemented(module, _transferListeners);
            AddIfImplemented(module, _postTransferListeners);
        }

        private static void AddIfImplemented<T>(INetworkModule module, List<T> listeners)
        {
            if (module is T listener)
                listeners.Add(listener);
        }

        public void OnNewConnection(Connection conn, bool asServer)
        {
            for (int i = 0; i < _connectionListeners.Count; i++)
                _connectionListeners[i].OnConnected(conn, asServer);
        }

        public void OnConnectionState(ConnectionState state, bool asServer)
        {
            for (int i = 0; i < _connectionStateListeners.Count; i++)
                _connectionStateListeners[i].OnConnectionState(state, asServer);
        }

        public void OnLostConnection(Connection conn, bool asServer)
        {
            for (int i = 0; i < _connectionListeners.Count; i++)
                _connectionListeners[i].OnDisconnected(conn, asServer);
        }

        public void OnDataReceived(Connection conn, ByteData data, bool asServer)
        {
            for (int i = 0; i < _dataListeners.Count; i++)
                _dataListeners[i].OnDataReceived(conn, data, asServer);
        }

        public void TriggerOnUpdate()
        {
            for (int i = 0; i < _updateListeners.Count; i++)
                _updateListeners[i].Update();
        }

        public void TriggerOnFixedUpdate()
        {
            for (int i = 0; i < _fixedUpdatesListeners.Count; i++)
                _fixedUpdatesListeners[i].FixedUpdate();
        }

        public void TriggerOnPreFixedUpdate()
        {
            for (int i = 0; i < _preFixedUpdatesListeners.Count; i++)
                _preFixedUpdatesListeners[i].PreFixedUpdate();
        }

        public void TriggerOnPostFixedUpdate()
        {
            for (int i = 0; i < _postFixedUpdatesListeners.Count; i++)
                _postFixedUpdatesListeners[i].PostFixedUpdate();
        }

        public void TriggerOnBatch()
        {
            for (int i = 0; i < _batchListeners.Count; i++)
                _batchListeners[i].BatchNetworkMessages();
        }

        public void TriggerOnPostBatch()
        {
            for (int i = 0; i < _postBatchListeners.Count; i++)
                _postBatchListeners[i].PostBatchNetworkMessages();
        }

        public void TriggerOnDrawGizmos()
        {
            for (int i = 0; i < _drawGizmosListeners.Count; i++)
                _drawGizmosListeners[i].DrawGizmos();
        }

        public void FlushBatchRPCs()
        {
            for (int i = 0; i < _preBroadcastSentListeners.Count; i++)
                _preBroadcastSentListeners[i].FlushBatchedRPCs();
        }

        public bool FlushImmediateRPCs()
        {
            bool flushedAny = false;

            for (int i = 0; i < _immediateFlushListeners.Count; i++)
                flushedAny |= _immediateFlushListeners[i].FlushImmediateRPCs();

            return flushedAny;
        }

        public void PromoteToServer()
        {
            for (int i = 0; i < _promotionListeners.Count; i++)
                _promotionListeners[i].PromoteToServerModule();
        }

        public void PostPromoteToServer()
        {
            for (int i = 0; i < _promotionListeners.Count; i++)
                _promotionListeners[i].PostPromoteToServerModule();
        }

        public void TransferToNewServer()
        {
            for (int i = 0; i < _transferListeners.Count; i++)
                _transferListeners[i].TransferToNewServer();
        }

        public void PostTransferToNewServer()
        {
            for (int i = 0; i < _postTransferListeners.Count; i++)
                _postTransferListeners[i].PostTransferToNewServer();
        }

        public bool Cleanup()
        {
            bool allTrue = true;

            for (int i = 0; i < _cleanupListeners.Count; i++)
            {
                if (!_cleanupListeners[i].Cleanup())
                {
                    allTrue = false;
                }
            }

            return allTrue;
        }

        public void UnregisterModules()
        {
            for (int i = 0; i < _modules.Count; i++)
                _modules[i].Disable(_asServer);

            Clear();
        }

        private void Clear()
        {
            _modulesMap.Clear();
            _modules.Clear();
            _connectionListeners.Clear();
            _connectionStateListeners.Clear();
            _dataListeners.Clear();
            _updateListeners.Clear();
            _fixedUpdatesListeners.Clear();
            _cleanupListeners.Clear();
            _preFixedUpdatesListeners.Clear();
            _postFixedUpdatesListeners.Clear();
            _drawGizmosListeners.Clear();
            _batchListeners.Clear();
            _postBatchListeners.Clear();
            _preBroadcastSentListeners.Clear();
            _immediateFlushListeners.Clear();
            _promotionListeners.Clear();
            _transferListeners.Clear();
            _postTransferListeners.Clear();
        }

        public void AddModule(INetworkModule module)
        {
            _modulesMap[module.GetType()] = module;
            _modules.Add(module);
        }

        public void MigrateFrom(ModulesCollection other)
        {
            foreach (var (key, val) in other._modulesMap)
                _modulesMap.Add(key, val);
            _modules.AddRange(other._modules);
            _connectionListeners.AddRange(other._connectionListeners);
            _connectionStateListeners.AddRange(other._connectionStateListeners);
            _dataListeners.AddRange(other._dataListeners);
            _updateListeners.AddRange(other._updateListeners);
            _fixedUpdatesListeners.AddRange(other._fixedUpdatesListeners);
            _cleanupListeners.AddRange(other._cleanupListeners);
            _preFixedUpdatesListeners.AddRange(other._preFixedUpdatesListeners);
            _postFixedUpdatesListeners.AddRange(other._postFixedUpdatesListeners);
            _drawGizmosListeners.AddRange(other._drawGizmosListeners);
            _batchListeners.AddRange(other._batchListeners);
            _postBatchListeners.AddRange(other._postBatchListeners);
            _preBroadcastSentListeners.AddRange(other._preBroadcastSentListeners);
            _immediateFlushListeners.AddRange(other._immediateFlushListeners);
            _promotionListeners.AddRange(other._promotionListeners);
            _transferListeners.AddRange(other._transferListeners);
            _postTransferListeners.AddRange(other._postTransferListeners);
            other.Clear();

            PromoteToServer();
        }
    }
}
