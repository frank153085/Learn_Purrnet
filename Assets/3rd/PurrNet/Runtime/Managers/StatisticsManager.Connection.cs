using PurrNet.Transports;

namespace PurrNet
{
    public partial class StatisticsManager
    {
        /// <summary>The local client's current route and protocol, or its connection state.</summary>
        public string clientConnectionDescription => GetConnectionDescription(
            _networkManager ? _networkManager.rawTransport : null, false);

        /// <summary>
        /// Active server transports. PurrTransport reports the local host-to-relay link.
        /// </summary>
        public string serverConnectionDescription => GetConnectionDescription(
            _networkManager ? _networkManager.rawTransport : null, true);

        private static string GetConnectionDescription(ITransport transport, bool asServer)
        {
            if (transport == null)
                return "Disconnected";

            var state = asServer ? transport.listenerState : transport.clientState;
            switch (state)
            {
                case ConnectionState.Connecting: return "Connecting";
                case ConnectionState.Disconnecting: return "Disconnecting";
                case ConnectionState.Disconnected: return "Disconnected";
            }

            if (!asServer)
            {
                var description = transport.clientLinkDescription;
                return string.IsNullOrEmpty(description) ? transport.GetType().Name : description;
            }

            switch (transport)
            {
                case PurrTransport purr:
                {
                    var description = purr.hostLinkDescription ?? "Disconnected";
                    int total = purr.connections.Count;
                    return total == 0 ? description
                        : $"{description}; clients: {purr.p2pConnectionCount} P2P / {total - purr.p2pConnectionCount} relay";
                }
                case CompositeTransport composite:
                {
                    string description = null;
                    foreach (var child in composite.transports)
                    {
                        var childTransport = child ? child.transport : null;
                        if (childTransport is not { listenerState: ConnectionState.Connected })
                            continue;
                        var childDescription = GetConnectionDescription(childTransport, true);
                        description = description == null ? childDescription : description + "; " + childDescription;
                    }

                    return description ?? "Disconnected";
                }
                default:
                    return transport.GetType().Name;
            }
        }
    }
}
