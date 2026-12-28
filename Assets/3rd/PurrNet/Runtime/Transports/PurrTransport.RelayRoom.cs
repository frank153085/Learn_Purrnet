using System;
using System.Collections.Generic;
using System.Threading;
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
            private string _hostJoinKey;
            private string _relayName;

            public HostJoinInfo host { get; private set; }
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

            public void ReportListenFailure(Exception error)
            {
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
                host = _prepared.info;
                SetHostRoomName(transport._roomName);
                transport.NoteRelayUsage(host.usage);
                return true;
            }

            public bool CanReuse(string key) => _hostJoinKey == key;

            public void SetHostRoomName(string requested) =>
                _relayName = string.IsNullOrEmpty(host.roomName) ? requested : host.roomName;

            public void RememberHostKey(string key) => _hostJoinKey = key;

            // A stopped but unreplaced attempt may cache the allocation for a retry.
            // A newer attempt or a changed room must never inherit its credentials.
            public void RememberCancelledAllocation(PurrTransport transport, int attempt, string key, HostJoinInfo info)
            {
                if (attempt != _listenAttempt || key != transport.hostJoinKey)
                    return;

                host = info;
                _hostJoinKey = key;
                if (transport.clientState == ConnectionState.Disconnected)
                    generation = info.hasMigrationGeneration ? info.migrationGeneration : null;
            }

            public void RememberAllocation(HostJoinInfo info)
            {
                host = info;
                generation = info.hasMigrationGeneration ? info.migrationGeneration : null;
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
