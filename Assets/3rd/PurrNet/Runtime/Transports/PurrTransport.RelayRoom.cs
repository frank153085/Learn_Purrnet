using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PurrNet.Logging;

namespace PurrNet.Transports
{
    public partial class PurrTransport
    {
        // The serialized room name is also the visible selection. Remember the manual name
        // across repeated discovery attempts for balancers that do not support discovery.
        internal struct DiscoveryRooms
        {
            private string _local;
            private string _named;

            public bool hasFallback => !string.IsNullOrEmpty(_named);

            public string BeginDiscovery(string current)
            {
                if (current != _local)
                    _named = current;
                return _local;
            }

            public string CreateHostRoom(ref string current)
            {
                BeginDiscovery(current);
                return current = _local = Guid.NewGuid().ToString("N");
            }

            public string AcceptLookup(ref string current, string found, bool waiting)
            {
                if (waiting)
                    current = _local = found;
                return found;
            }

            public string HostFallback(ref string current, string announced, CancellationTokenSource cancellation)
            {
                if (!hasFallback || cancellation.IsCancellationRequested || current != announced)
                    return announced;
                return Restore(ref current, _named);
            }

            public string ClientFallback(ref string current, Func<bool> waiting)
            {
                var name = _named;
                return waiting() ? Restore(ref current, name) : name;
            }

            private string Restore(ref string current, string name)
            {
                _local = null;
                return current = name;
            }
        }

        // A room outlives a socket. Failed starts may reuse an allocation, and a
        // disconnected client can still present its last credential for a handoff.
        internal sealed class RelayRoom
        {
            private readonly List<CancellationTokenSource> _serverRequests = new();
            private readonly List<CancellationTokenSource> _clientRequests = new();
            private (RelayServer server, HostJoinInfo info, string name) _prepared;
            private int _listenAttempt;
            private string _lastListenFailure;
            private (string key, HostJoinInfo info) _allocation;
            private string _relayName;

            public HostJoinInfo host => _allocation.info;
            public ClientJoinInfo client { get; private set; }
            public int? generation { get; private set; }
            public bool hasPreparedMigration { get; private set; }

            public string NameOr(string fallback) => string.IsNullOrEmpty(_relayName) ? fallback : _relayName;

            public void Track(CancellationTokenSource source, bool asServer) =>
                (asServer ? _serverRequests : _clientRequests).Add(source);

            public void CancelRequests(bool asServer)
            {
                var requests = asServer ? _serverRequests : _clientRequests;
                for (int i = 0; i < requests.Count; i++)
                    requests[i].Cancel();
                requests.Clear();
            }

            public int BeginListen() => ++_listenAttempt;
            public bool IsCurrentListen(int attempt) => attempt == _listenAttempt;

            public async Task PrepareHost(PurrTransport transport, int attempt, CancellationTokenSource request)
            {
                if (TryUsePreparedHost(transport))
                    return;

                // Publish the discovery name before the first await so Listen exposes it immediately.
                bool discover = transport.localDiscovery;
                if (discover)
                    transport.NewLocalRoom();

                if (!transport.hasRegionAndHost)
                {
                    var server = await PurrTransportUtils.GetRelayServerAsync(transport._masterServer, request);
                    if (request.IsCancellationRequested)
                        return;
                    transport.SetServer(server);
                }

                if (discover)
                {
                    await transport.AnnounceLocalRoom(request);
                    if (request.IsCancellationRequested)
                        return;
                }

                bool exists = CanReuse(transport.hostJoinKey) && await PurrTransportUtils.RoomExistsAsync(
                    transport._masterServer, transport._roomName, transport.projectKey);
                if (request.IsCancellationRequested)
                    return;
                if (!exists)
                {
                    var key = transport.hostJoinKey;
                    var info = await PurrTransportUtils.Alloc(transport._masterServer, transport._region,
                        transport._roomName, request, transport.projectKey);
                    RememberAllocation(transport, attempt, key, info, request.IsCancellationRequested);
                    if (request.IsCancellationRequested)
                        return;
                }
                SetHostRoomName(transport._roomName);
            }

            public async Task Join(PurrTransport transport, CancellationTokenSource request)
            {
                // A host joins its own room. Transfers retain the room selected by the old host.
                bool rejoining = transport.keepRoomForTransfer && !string.IsNullOrEmpty(transport._roomName);
                if (transport.localDiscovery && transport.listenerState != ConnectionState.Connected && !rejoining)
                {
                    await transport.FindLocalRoom(() => !request.IsCancellationRequested);
                    if (request.IsCancellationRequested)
                        return;
                }

                var joined =
#if UNITY_INCLUDE_TESTS
                    transport.relayJoinForTests ??
#endif
                    await PurrTransportUtils.Join(transport._masterServer, transport._roomName, request, transport.projectKey);
                if (request.IsCancellationRequested)
                    return;

                RememberJoin(joined, transport._roomName);
                transport.NoteRelayUsage(joined.usage);
            }

            public void ReportListenFailure(PurrTransport transport, Exception error)
            {
                if (error is RelayRefusedException refused)
                {
                    if (refused.usage != null && refused.usage.isValid)
                        transport.relayUsage = refused.usage;
                    PurrLogger.LogError(refused.Message);
                    return;
                }

                if (error.Message == _lastListenFailure)
                    return;

                _lastListenFailure = error.Message;
                PurrLogger.LogException(error);
            }

            public void Prepare(RelayServer server, HostJoinInfo info, string name)
            {
                _prepared.server = server;
                _prepared.info = info;
                _prepared.name = name;
                hasPreparedMigration = true;
            }

            public void CancelPreparation() => hasPreparedMigration = false;

            // A prepared claim survives retries until the relay confirms the host.
            public void HostAuthenticated()
            {
                CancelPreparation();
                _lastListenFailure = null;
            }

            public bool TryUsePreparedHost(PurrTransport transport)
            {
                if (!hasPreparedMigration)
                    return false;

                if (!string.IsNullOrWhiteSpace(_prepared.name))
                    transport._roomName = _prepared.name;

                transport.SetServer(_prepared.server);
                _allocation = (transport.hostJoinKey, _prepared.info);
                SetHostRoomName(transport._roomName);
                transport.NoteRelayUsage(host.usage);
                return true;
            }

            public bool CanReuse(string key) => _allocation.key == key;

            public void SetHostRoomName(string requested) =>
                _relayName = string.IsNullOrEmpty(host.roomName) ? requested : host.roomName;

            // A stopped but unreplaced attempt may cache the allocation for a retry.
            // A newer attempt or a changed room must never inherit its credentials.
            public void RememberAllocation(PurrTransport transport, int attempt, string key, HostJoinInfo info,
                bool cancelled)
            {
                if (!IsCurrentListen(attempt) || (cancelled && key != transport.hostJoinKey))
                    return;

                _allocation = (key, info);
                if (!cancelled || transport.clientState == ConnectionState.Disconnected)
                    generation = info.hasMigrationGeneration ? info.migrationGeneration : null;
                if (!cancelled)
                    transport.NoteRelayUsage(info.usage);
            }

            public void RememberJoin(ClientJoinInfo info, string requested)
            {
                client = info;
                generation = info.hasMigrationGeneration ? info.migrationGeneration : null;
                _relayName = string.IsNullOrEmpty(info.roomName) ? requested : info.roomName;
            }

            public void RecordGeneration(int value) => generation = value;

            // A handoff authorization takes precedence over the client's room credential.
            public string ClaimSecret(string authorization)
            {
                if (!string.IsNullOrEmpty(authorization))
                    return authorization;
                return !string.IsNullOrEmpty(client.secret) ? client.secret : host.secret;
            }
        }
    }
}
