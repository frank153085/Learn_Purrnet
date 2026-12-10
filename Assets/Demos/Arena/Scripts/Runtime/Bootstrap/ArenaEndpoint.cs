using System;
using System.Linq;
using PurrNet;
using PurrNet.Transports;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    static class ArenaEndpoint
    {
#if UNITY_EDITOR || ARENA_DEV
        public const bool Development = true;
#else
        public const bool Development = false;
#endif
        public static bool Configure(UDPTransport transport, RoomCapacity capacity)
        {
            var args = Environment.GetCommandLineArgs();
            bool serverMode =
                args.Contains("-arena-server") || string.Equals(System.IO.Path.GetFileNameWithoutExtension(args[0]),
                                                                "ArenaServer", StringComparison.OrdinalIgnoreCase);
#if UNITY_SERVER
            serverMode = true;
#endif
            if (serverMode)
            {
                capacity.Configure(transport.maxConnections, args);
                transport.maxConnections = capacity.Connections;
                Debug.Log($"Arena capacity connections={capacity.Connections} playSeats={capacity.PlaySeats} rooms={capacity.Rooms} loads={capacity.Loads}");
            }
            else capacity.Configure(transport.maxConnections, Array.Empty<string>());
            int port = Array.IndexOf(args, "-arena-port");
            if (port >= 0 && port + 1 < args.Length && ushort.TryParse(args[port + 1], out ushort value))
                transport.serverPort = value;
            return serverMode;
        }
        public static void Start(NetworkManager net, UDPTransport transport)
        {
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            net.StartServer();
            Debug.Log($"Arena server starting on UDP {transport.serverPort}");
        }
    }
}
