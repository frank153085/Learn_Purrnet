using System;
using System.Collections;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Transports;
using UnityEngine.Scripting;

namespace PurrNet
{
    public sealed partial class NetworkManager
    {
        private bool ConsensusSelected => _transport is PurrTransport p && p.consensus;

        // The runner binds once and keeps its delegates across room restarts.
        // Player-hosted games never need a simulation session.
        private ConsensusSession _consensus;
        private ConsensusSession consensusSession => _consensus ??= new ConsensusSession(this);

        // Bind once at runner discovery. The signature uses only PurrNet and
        // BCL types so neither package needs a new assembly reference.
        [Preserve]
        private bool BindConsensus(out Func<(int serial, bool create, string room, int port)> request,
            out Action<int, uint, uint> applied, out Action<int, DisconnectReason> close)
            => BindConsensusV3(out request, out applied, out close);

        // Version 3 supports all eight bits of the roster and reconnect masks.
        // Keep the original entry point for older Simulation adapters.
        [Preserve]
        private bool BindConsensusV3(out Func<(int serial, bool create, string room, int port)> request,
            out Action<int, uint, uint> applied, out Action<int, DisconnectReason> close)
            => BindConsensusClient(false, out request, out applied, out close);

        [Preserve]
        private bool BindConsensusRouted(out Func<(int serial, bool create, string room, int port)> request,
            out Action<int, uint, uint> applied, out Action<int, DisconnectReason> close,
            out Func<(Uri balancer, string project, string region)> route)
        {
            route = null;
            if (!BindConsensusClient(true, out request, out applied, out close)) return false;
            route = consensusSession.Route;
            return true;
        }

        private bool BindConsensusClient(bool supportsRouting, out Func<(int serial, bool create, string room, int port)> request,
            out Action<int, uint, uint> applied, out Action<int, DisconnectReason> close)
        {
            request = null;
            applied = null;
            close = null;
            if (!ConsensusSelected) return false;
            var session = consensusSession;
            request = () => session.Request(supportsRouting);
            applied = session.Apply;
            close = session.End;
            return true;
        }

        internal sealed class ConsensusSession
        {
            private readonly NetworkManager _manager;
            private PurrTransport _relay;
            private int _serial;
            private bool _claimed;
            private bool _createsRoom;
            // Local Discovery is still asking the balancer: the simulation has no room to take yet.
            private System.Threading.CancellationTokenSource _findingRoom;
            private string _room;
            private int _port;
            private (Uri balancer, string project, string region) _route;

            private List<PlayerID> _players;

            public ConsensusSession(NetworkManager manager) => _manager = manager;

            public bool active => _relay != null;
            public PlayerID? localPlayer { get; private set; }
            public IReadOnlyList<PlayerID> players => _players;

            public (Uri balancer, string project, string region) Route() => _route;

            public (int serial, bool create, string room, int port) Request(bool supportsRouting)
            {
                // A loopback-only adapter cannot use the balancer port as a direct socket.
                if (_relay == null || _findingRoom != null || (!supportsRouting && _route.balancer != null))
                    return default;

                _claimed = true;
                return (_serial, _createsRoom, _room, _port);
            }

            public void Stop() => End(_serial, DisconnectReason.ClientRequest);

#if PURRNET_CHEETAH || PURRNET_SIMULATION
            private static bool HasSimulation => true;
#else
            private static bool HasSimulation => false;
#endif

            public void Start(bool create)
            {
                if (!HasSimulation)
                {
                    PurrLogger.LogError("Install PurrNet Cheetah to use Consensus or switch PurrTransport to Player Hosted.");
                    return;
                }
                if (!_manager._ready) _manager.Awake();
                if (!_manager._ready || _relay != null || _manager.clientState != ConnectionState.Disconnected ||
                    _manager.serverState != ConnectionState.Disconnected) return;
                var relay = (PurrTransport)_manager._transport;
                if (!relay.isActiveAndEnabled || !_manager.isActiveAndEnabled)
                {
                    PurrLogger.LogError("Enable NetworkManager and PurrTransport before starting a consensus room.");
                    return;
                }
                if (_manager.authenticator != null)
                {
                    PurrLogger.LogError("The consensus relay cannot run a server authenticator. Use Player Hosted for this game.");
                    return;
                }
                if (!relay.ConsensusRoute(create, out int port, out var route)) return;
                // A direct local address has no balancer to ask: there the Room Name is used as it is.
                bool discover = relay.localDiscovery && route.balancer != null;
                string room = discover ? create ? relay.NewLocalRoom() : null : relay.roomName;
                if (create && string.IsNullOrEmpty(room)) room = relay.NewLocalRoom();
                if ((create || !discover) && !ValidRoomName(room))
                {
                    PurrLogger.LogError(relay.localDiscovery
                        ? "Local Discovery needs the balancer, and Master Server is a direct local address. " +
                          "Set the same Room Name on the creator and on this client (1–64 letters, digits, underscores or hyphens)."
                        : "Set Room Name to 1–64 letters (A-Z, a-z), digits, underscores or hyphens.");
                    return;
                }

                Begin(relay, create, discover, room, port, route);
            }

            // Publish all state before notifying the transport. A connection callback can stop
            // this session and start another one before SimulationState returns.
            public void Begin(PurrTransport relay, bool create, bool discover, string room, int port,
                (Uri balancer, string project, string region) route)
            {
                _createsRoom = create;
                _findingRoom = discover ? new System.Threading.CancellationTokenSource() : null;
                _room = room;
                _port = port;
                _route = route;
                if (unchecked(++_serial) == 0) ++_serial;
                _players = new List<PlayerID>(8);
                _relay = relay;
                _claimed = false;
                relay.stopSimulation = _manager.StopClient;
                int serial = _serial;
                relay.SimulationState(ConnectionState.Connecting);
                if (!IsCurrent(serial)) return;
                if (discover) FindRoom(serial, create);
                else _manager.StartCoroutine(WaitForSimulation(serial));
            }

            // Local Discovery: the creator says which room it is about to make, a joiner waits for the
            // room this machine hosts now. The simulation is given the room only when that is done.
            private async void FindRoom(int serial, bool create)
            {
                var relay = _relay;
                // Stopping cancels it, so an answer that comes late is never taken for the start that followed.
                var cancellation = _findingRoom;
                bool Waiting() => !cancellation.IsCancellationRequested && IsCurrent(serial);
                string found;
                try
                {
                    found = create ? await relay.AnnounceLocalRoom(cancellation) : await relay.FindLocalRoom(Waiting);
                }
                catch (Exception e)
                {
                    if (!Waiting()) return;
                    End(serial, DisconnectReason.ConnectionFailed);
                    PurrLogger.LogError(e.Message);
                    return;
                }
                if (!Waiting()) return;
                // Only a Room Name used with a balancer from before Local Discovery can be one the relay refuses.
                if (!ValidRoomName(found))
                {
                    End(serial, DisconnectReason.ConnectionFailed);
                    PurrLogger.LogError("Set Room Name to 1–64 letters (A-Z, a-z), digits, underscores or hyphens.");
                    return;
                }
                _room = found;
                _findingRoom = null;
                _manager.StartCoroutine(WaitForSimulation(serial));
            }

            // The runner may start later in this frame, or be finishing its previous game.
            // Once it takes this request the simulation owns all network timeouts.
            private IEnumerator WaitForSimulation(int serial)
            {
                yield return new UnityEngine.WaitForSecondsRealtime(5f);
                if (_claimed || !IsCurrent(serial)) yield break;
                bool routed = _route.balancer != null;
                End(serial, DisconnectReason.ConnectionFailed);
#if PURRNET_SIMULATION && !PURRNET_CHEETAH
                const string package = "PurrNet Simulation";
#else
                const string package = "PurrNet Cheetah";
#endif
                PurrLogger.LogError(routed
                    ? "No simulation started. Enable PurrRunner and update " + package + " to a version with hosted consensus support."
                    : "No simulation started. Use a scene with an active PurrRunner and a version of " + package + " that supports Consensus.");
            }

            private static bool ValidRoomName(string room)
            {
                if (string.IsNullOrEmpty(room) || room.Length > 64) return false;
                foreach (char ch in room)
                    if (!(ch >= 'a' && ch <= 'z' || ch >= 'A' && ch <= 'Z' ||
                          ch >= '0' && ch <= '9' || ch == '-' || ch == '_')) return false;
                return true;
            }

            private bool IsCurrent(int serial) => _serial == serial && _relay != null &&
                _relay.clientState is ConnectionState.Connecting or ConnectionState.Connected;

            // The adapter passes the active mask in the first byte and players
            // returning on this tick in the second. Older adapters send only the first.
            public void Apply(int serial, uint player, uint roster)
            {
                if (!IsCurrent(serial) || player == 0 || player > 8 || (roster & (1u << (int)(player - 1))) == 0) return;
                if (!localPlayer.HasValue)
                {
                    localPlayer = new PlayerID(player, false);
                    _relay.SimulationState(ConnectionState.Connected);
                    if (!IsCurrent(serial)) return;
                    _manager.OnLocalPlayerReceivedID(localPlayer.Value);
                }
                for (uint slot = 0; slot < 8 && IsCurrent(serial); slot++)
                {
                    var id = new PlayerID(slot + 1, false);
                    var bit = 1u << (int)slot;
                    if ((roster & bit) != 0)
                    {
                        bool returning = (roster & (bit << 8)) != 0;
                        // A leave and rejoin may be closed in the same tick.
                        if (returning && _players.Remove(id))
                        {
                            _manager.OnPlayerLeft(id, false);
                            if (!IsCurrent(serial)) return;
                        }
                        if (_players.Contains(id)) continue;
                        _players.Add(id);
                        _manager.onPlayerJoined?.Invoke(id, returning, false);
                    }
                    else if (_players.Remove(id)) _manager.OnPlayerLeft(id, false);
                }
            }

            public void End(int serial, DisconnectReason reason)
            {
                if (!IsCurrent(serial)) return;
                var relay = _relay;
                try
                {
                    relay.SimulationState(ConnectionState.Disconnecting);
                    localPlayer = null;
                    while (_players.Count > 0)
                    {
                        int last = _players.Count - 1;
                        var id = _players[last];
                        _players.RemoveAt(last);
                        _manager.OnPlayerLeft(id, false);
                    }
                }
                finally
                {
                    _players = null;
                    localPlayer = null;
                    relay.stopSimulation = null;
                    _relay = null;
                    _findingRoom?.Cancel();
                    _findingRoom = null;
                    _route = default;
                    try { relay.SimulationState(ConnectionState.Disconnected); }
                    finally
                    {
                        _manager._clientDisconnect.SetLocalRequest(reason == DisconnectReason.ClientRequest);
                        _manager.RaiseClientDisconnected(default, reason);
                    }
                }
            }
        }
    }
}
