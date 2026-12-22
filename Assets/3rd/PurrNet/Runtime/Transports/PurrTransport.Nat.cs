using System.Collections.Generic;
using System.Net;
using LiteNetLib;

namespace PurrNet.Transports
{
    public partial class PurrTransport
    {
        // Introduction retries have their own lifetime. A peer's route can fall
        // back to the relay before the relay-issued token expires.
        internal sealed class PunchSession
        {
            private const float Lifetime = 6f;
            private const float RetryInterval = 0.5f;

            public readonly string token;
            public readonly int clientConnId;
            private readonly float _deadline;
            private float _nextSendTime;
            private bool _introduced;

            public PunchSession(string token, int clientConnId, float now)
            {
                this.token = token;
                this.clientConnId = clientConnId;
                _deadline = now + Lifetime;
            }

            public bool Expired(float now) => now >= _deadline;

            public void MarkIntroduced() => _introduced = true;

            public bool ShouldSend(float now) => !_introduced && now >= _nextSendTime && !Expired(now);

            public void Sent(float now) => _nextSendTime = now + RetryInterval;
        }

        internal struct ClientNatState
        {
            public PunchSession punch;
            public NetPeer hostPeer;

            private float? _resolveDeadline;
            private bool _peerEstablished;
            public bool pending => _resolveDeadline.HasValue;
            public bool direct { get; private set; }

            public void WaitForPeer(float deadline) => _resolveDeadline = deadline;
            public bool TimedOut(float now) => now >= _resolveDeadline;

            public bool TryResolve(bool viaDirectPeer)
            {
                if (!pending)
                    return false;

                _resolveDeadline = null;
                direct = viaDirectPeer;
                if (viaDirectPeer)
                    _peerEstablished = true;
                return true;
            }

            // An established peer loss ends the session. Its chosen route stays
            // visible to disconnect callbacks until the transport resets this state.
            public bool DetachPeer()
            {
                hostPeer = null;
                bool established = _peerEstablished;
                _peerEstablished = false;
                return established;
            }
        }

        internal sealed class HostNatState
        {
            private readonly Dictionary<string, PunchSession> _punches = new();
            private readonly Dictionary<int, NetPeer> _peers = new();
            private readonly Dictionary<NetPeer, int> _connections = new();
            private readonly Dictionary<int, float> _pending = new();
            private readonly HashSet<int> _direct = new();
            private readonly List<int> _expiredConnections = new();
            private readonly List<string> _expiredTokens = new();

            public int directCount => _direct.Count;
            public bool IsDirect(int id) => _direct.Contains(id);
            public bool IsPending(int id) => _pending.ContainsKey(id);
            public void WaitForPeer(int id, float deadline) => _pending[id] = deadline;

            public void BeginPunch(string token, int id, float now) =>
                _punches.TryAdd(token, new PunchSession(token, id, now));

            public void MarkIntroduced(string token)
            {
                if (_punches.TryGetValue(token, out var punch))
                    punch.MarkIntroduced();
            }

            public bool HasCandidate(int id)
            {
                foreach (var punch in _punches.Values)
                    if (punch.clientConnId == id)
                        return true;
                return _peers.ContainsKey(id);
            }

            public bool TryGetPeer(int id, out NetPeer peer) => _peers.TryGetValue(id, out peer);
            public bool TryGetConnectionId(NetPeer peer, out int id) => _connections.TryGetValue(peer, out id);

            public void AcceptOrReject(ConnectionRequest request, string token)
            {
                if (string.IsNullOrEmpty(token) || !_punches.TryGetValue(token, out var punch))
                {
                    request.Reject();
                    return;
                }

                var peer = request.Accept();
                _peers[punch.clientConnId] = peer;
                _connections[peer] = punch.clientConnId;
                _punches.Remove(token);
            }

            public void Resolve(int id, bool direct)
            {
                _pending.Remove(id);
                if (direct)
                    _direct.Add(id);
                else
                    DropPeer(id);
            }

            public void ResolveTimeouts(PurrTransport transport, float now)
            {
                if (_pending.Count == 0)
                    return;

                // Resolution can run user callbacks that change the pending set.
                _expiredConnections.Clear();
                foreach (var entry in _pending)
                    if (now >= entry.Value)
                        _expiredConnections.Add(entry.Key);

                for (int i = 0; i < _expiredConnections.Count; i++)
                    transport.ResolveHostConn(_expiredConnections[i], direct: false);
            }

            public void PollPunches(float now, NatPunchModule nat, IPEndPoint relay)
            {
                if (_punches.Count == 0)
                    return;

                _expiredTokens.Clear();
                foreach (var entry in _punches)
                {
                    var punch = entry.Value;
                    if (punch.Expired(now))
                        _expiredTokens.Add(entry.Key);
                    else if (punch.ShouldSend(now))
                    {
                        nat?.SendNatIntroduceRequest(relay, entry.Key);
                        punch.Sent(now);
                    }
                }

                for (int i = 0; i < _expiredTokens.Count; i++)
                    _punches.Remove(_expiredTokens[i]);
            }

            // The relay can still own a connection after the native peer is dropped.
            public void DropPeer(int id)
            {
                if (_peers.Remove(id, out var peer))
                {
                    _connections.Remove(peer);
                    peer.Disconnect();
                }
            }

            public bool TryDetachPeer(NetPeer peer, out int id, out bool wasDirect)
            {
                wasDirect = false;
                if (!_connections.Remove(peer, out id))
                    return false;

                _peers.Remove(id);
                wasDirect = _direct.Remove(id);
                return true;
            }

            public void RemoveConnection(int id)
            {
                _pending.Remove(id);
                _direct.Remove(id);
                DropPeer(id);
            }

            public void Clear()
            {
                _peers.Clear();
                _connections.Clear();
                _punches.Clear();
                _pending.Clear();
                _direct.Clear();
            }
        }
    }
}
