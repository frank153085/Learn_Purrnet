using System;
using PurrNet.Logging;
using PurrNet.Transports;

namespace PurrNet
{
    public sealed partial class NetworkManager
    {
        // Bind the exact ITransport returned when the component was assigned.
        // A component can expose another layer by the time it is detached.
        [DontPack]
        private struct TransportBinding
        {
            public ITransport layer { get; private set; }
            public bool subscribed { get; private set; }

            public void Attach(NetworkManager manager)
            {
                if (!manager._transport)
                {
                    subscribed = false;
                    return;
                }

                layer = manager._transport.transport;
                if (layer == null)
                    throw new InvalidOperationException(PurrLogger.FormatMessage("Transport is not set (null)."));

                layer.onConnected += manager.OnNewConnection;
                layer.onDisconnected += manager.OnLostConnection;
                layer.onConnectionState += manager.OnConnectionState;
                layer.onDataReceived += manager.OnDataReceived;
                manager._transport.externalPump = manager.IsTickingTransport;
                subscribed = true;
            }

            public void Detach(NetworkManager manager)
            {
                if (layer == null)
                    return;

                layer.onConnected -= manager.OnNewConnection;
                layer.onDisconnected -= manager.OnLostConnection;
                layer.onConnectionState -= manager.OnConnectionState;
                layer.onDataReceived -= manager.OnDataReceived;
                layer = null;

                if (manager._transport)
                    manager._transport.externalPump = null;
            }
        }
    }
}
