using System.Collections.Generic;
using PurrNet.Transports;
using UnityEngine;

namespace PurrNet
{
    public sealed partial class NetworkManager
    {
        // One transport serves both roles. Their receive guard, send clock and
        // late-frame flush requests therefore belong to the same pump.
        private sealed class MessagePump
        {
            private bool _receiving;
            private bool _flushAll;
            private readonly List<(Connection conn, bool asServer)> _connections = new();
            private double _lastSendTime;

            public void ReceiveNow(NetworkManager manager)
            {
                if (manager._transportBinding.layer == null || _receiving)
                    return;

                _receiving = true;
                SetReceiveDeferral(manager, true);
                try
                {
                    manager._transportBinding.layer.UnityUpdate(Time.deltaTime);
                }
                finally
                {
                    SetReceiveDeferral(manager, false);
                    _receiving = false;
                }
            }

            private static void SetReceiveDeferral(NetworkManager manager, bool defer)
            {
                manager._serverBindings.broadcast?.SetDeferNonImmediate(defer);
                manager._clientBindings.broadcast?.SetDeferNonImmediate(defer);
            }

            public void ReceiveTick(NetworkManager manager, float delta)
            {
                // A handler calling ReceiveNow must not overtake deferred messages.
                _receiving = true;
                try
                {
                    manager._serverBindings.broadcast?.DrainDeferred();
                    manager._clientBindings.broadcast?.DrainDeferred();
                    manager._transportBinding.layer?.ReceiveMessages(delta);
                }
                finally
                {
                    _receiving = false;
                }
            }

            public void RequestFlush() => _flushAll = true;

            public void RequestFlush(Connection conn, bool asServer)
            {
                if (_flushAll)
                    return;

                var request = (conn, asServer);
                if (!_connections.Contains(request))
                    _connections.Add(request);
            }

            public void FlushImmediateRPCs(NetworkManager manager)
            {
                // Consume only the global request present at entry. Either role can
                // request another flush while its own RPC batch is being sent.
                bool sendAll = _flushAll;
                _flushAll = false;

                if (manager.serverState == ConnectionState.Connected)
                    sendAll |= manager._serverModules.FlushImmediateRPCs();

                if (manager.clientState == ConnectionState.Connected && !manager.isLoggingInToNewServer)
                    sendAll |= manager._clientModules.FlushImmediateRPCs();

                if (!sendAll && _connections.Count == 0)
                    return;

                if (!sendAll)
                    sendAll = !TryFlushConnections(manager);

                _connections.Clear();
                if (sendAll)
                    Send(manager);
            }

            private bool TryFlushConnections(NetworkManager manager)
            {
                if (manager._transportBinding.layer == null)
                    return false;

                // A flush may append another connection to this frame's work.
                for (int i = 0; i < _connections.Count; i++)
                {
                    var (conn, asServer) = _connections[i];
                    if (!manager._transportBinding.layer.FlushConnection(conn, asServer))
                        return false;
                }

                return true;
            }

            public void ResetSendClock() => _lastSendTime = 0d;

            public void Send(NetworkManager manager, float fallbackDelta = 0f)
            {
                if (manager._transportBinding.layer == null)
                    return;

                var now = Time.unscaledTimeAsDouble;
                var delta = _lastSendTime > 0 ? (float)(now - _lastSendTime) : fallbackDelta;
                _lastSendTime = now;
                using (_onSendMessagesMarker.Auto())
                    manager._transportBinding.layer.SendMessages(delta);
            }
        }
    }
}
