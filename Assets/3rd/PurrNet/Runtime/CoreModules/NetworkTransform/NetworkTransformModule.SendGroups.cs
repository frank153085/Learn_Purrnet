using System.Collections.Generic;

namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
        [DontPack]
        internal readonly struct SendGroups
        {
            private readonly NetworkTransformModule _module;
            private readonly Dictionary<PlayerID, NTUnreliableSendStream> _sendStreams;
            private readonly Dictionary<NTUnreliableSendStream, PlayerID> _streamPlayers;
            private readonly List<NTUnreliableSendStream> _splitScratch;

            internal SendGroups(NetworkTransformModule module)
            {
                _module = module;
                _sendStreams = new();
                _streamPlayers = new();
                _splitScratch = new();
            }

            public int Count => _sendStreams.Count;
            public Dictionary<PlayerID, NTUnreliableSendStream>.ValueCollection Values => _sendStreams.Values;

            public Dictionary<PlayerID, NTUnreliableSendStream>.Enumerator GetEnumerator() =>
                _sendStreams.GetEnumerator();

            public bool TryGetValue(PlayerID player, out NTUnreliableSendStream stream) =>
                _sendStreams.TryGetValue(player, out stream);

            public void Clear()
            {
                _sendStreams.Clear();
                _streamPlayers.Clear();
            }

            public static void ReleaseResources(NTUnreliableSendStream stream)
            {
                NTUnreliable.Release(stream.delivery.ring);
                stream.ReleaseAdaptive();
                stream.delivery.ReleaseDeferred();
            }

            public NTUnreliableSendStream GetOrCreate(PlayerID player)
            {
                if (!_sendStreams.TryGetValue(player, out var stream))
                {
                    stream = new NTUnreliableSendStream { asServer = _module._asServer };
                    stream.EnsureBaselineCapacity(_module._byIndex.Count);
                    _sendStreams.Add(player, stream);
                    _streamPlayers[stream] = player;
                }

                return stream;
            }

            public void Release(PlayerID player)
            {
                if (_sendStreams.TryGetValue(player, out var leaving))
                {
                    if (leaving.leader == _module._global && _module._global != null)
                    {
                        leaving.StopFollowing();
                    }
                    else
                    {
                        Detach(leaving);
                    }
                }

                if (_sendStreams.Remove(player, out var send))
                {
                    _streamPlayers.Remove(send);
                    ReleaseResources(send);
                }
            }

            // A peer whose whole send state equals another peer's (baselines, adaptive history,
            // pending set, deferred anchors) follows it: it keeps no per-transform state of its own
            // and resends the leader's packets each tick under its own seq/ack window. Anything that
            // would make the two differ first copies the leader's state back into the follower.

            private const int FOLLOW_RETRY_TICKS = 32;

            public void Detach(NTUnreliableSendStream stream)
            {
                if (stream.leader != null)
                {
                    MaterializeFollower(stream);
                    return;
                }

                if (stream.followers.Count == 0)
                    return;

                // The leader is about to diverge: hand its state to one follower and let the rest
                // follow that one, instead of copying the state into every follower.
                var heir = stream.followers[0];
                MaterializeFollower(heir);
                stream.HandOffFollowers(heir);
            }

            public void DetachAll()
            {
                foreach (var stream in _sendStreams.Values)
                {
                    if (stream.leader != null)
                        MaterializeFollower(stream);
                }
            }

            public void MaterializeFollower(NTUnreliableSendStream follower)
            {
                if (follower.leader == _module._global && _module._global != null)
                {
                    for (int i = 0; i < _module._byIndex.Count; i++)
                        _module._fanout.AddException(follower, i);
                    return;
                }

                var leader = follower.leader;
                follower.StopFollowing();

                follower.EnsureBaselineCapacity(leader.baselines.Length);
                int n = leader.baselines.Length;
                System.Array.Copy(leader.baselines, follower.baselines, n);
                System.Array.Copy(leader.pendingByIndex, follower.pendingByIndex, n);
                for (int i = n; i < follower.baselines.Length; i++)
                {
                    follower.baselines[i] = default;
                    follower.pendingByIndex[i] = false;
                }

                for (int i = 0; i < follower.adaptiveByIndex.Length; i++)
                    follower.SetAdaptiveAt(i, i < n ? leader.adaptiveByIndex[i] : null);

                follower.pending.Clear();
                follower.pending.AddRange(leader.pending);
                follower.pendingInitialized = leader.pendingInitialized;
                follower.followRetryTick = (ushort)(_module._currentTick + FOLLOW_RETRY_TICKS);
            }

            // Membership changes are identical for a follower and its leader unless the peers see the
            // transform differently (ownership, visibility); then the follower must split first.
            private bool KeepsFollowing(NetworkTransform nt, PlayerID player, PlayerID leaderPlayer,
                PlayerID localPlayer)
            {
                return _module.IsSendCandidate(nt, player, localPlayer) == _module.IsSendCandidate(nt, leaderPlayer, localPlayer);
            }

            private static bool CanShareState(NTUnreliableSendStream stream)
            {
                return stream.generationOverrides.Count == 0 && stream.pendingInitialized;
            }

            public void TryFollow(NTUnreliableSendStream stream)
            {
                var leader = stream.tickOrigin;
                if (leader == null || leader == stream || stream.tickFresh || stream.tickMixed || !stream.tickShareable ||
                    stream.leader != null || stream.followers.Count > 0 || leader.leader != null ||
                    !leader.tickShareable || stream.budgetBits != leader.budgetBits ||
                    (short)(_module._currentTick - stream.followRetryTick) < 0 || !CanShareState(stream) || !CanShareState(leader))
                    return;

                if (!SameSendState(stream, leader))
                {
                    stream.followRetryTick = (ushort)(_module._currentTick + FOLLOW_RETRY_TICKS);
                    return;
                }

                stream.Follow(leader);
            }

            private static bool SameSendState(NTUnreliableSendStream a, NTUnreliableSendStream b)
            {
                var left = a.delivery.deferredAnchors;
                var right = b.delivery.deferredAnchors;
                if (a.pending.Count != b.pending.Count || left.Count != right.Count)
                    return false;

                for (int i = 0; i < a.pending.Count; i++)
                {
                    if (!ReferenceEquals(a.pending[i], b.pending[i]))
                        return false;
                }

                for (int i = 0; i < left.Count; i++)
                {
                    if (!ReferenceEquals(left[i].entries, right[i].entries) ||
                        left[i].tick != right[i].tick)
                        return false;
                }

                int n = System.Math.Max(a.baselines.Length, b.baselines.Length);
                for (int i = 0; i < n; i++)
                {
                    var x = i < a.baselines.Length ? a.baselines[i] : default;
                    var y = i < b.baselines.Length ? b.baselines[i] : default;
                    if (x.has != y.has || x.hasFloor != y.hasFloor || (x.hasFloor && x.floorTick != y.floorTick))
                        return false;
                    if (x.has && (x.tick != y.tick || x.gen != y.gen || x.genEpoch != y.genEpoch ||
                                  x.revision != y.revision || !VelocityEquals(x.velocity, y.velocity) ||
                                  !x.state.Equals(y.state)))
                        return false;

                    bool px = i < a.pendingByIndex.Length && a.pendingByIndex[i];
                    bool py = i < b.pendingByIndex.Length && b.pendingByIndex[i];
                    if (px != py)
                        return false;

                    var wx = i < a.adaptiveByIndex.Length ? a.adaptiveByIndex[i] : null;
                    var wy = i < b.adaptiveByIndex.Length ? b.adaptiveByIndex[i] : null;
                    if (!ReferenceEquals(wx, wy) && (wx == null || wy == null || !wx.ContentEquals(wy)))
                        return false;
                }

                return true;
            }

            public void SplitDivergingFollowers(NetworkTransform nt, PlayerID localPlayer)
            {
                foreach (var (player, stream) in _sendStreams)
                {
                    if (stream.leader == null || stream.leader == _module._global)
                        continue;

                    if (!_streamPlayers.TryGetValue(stream.leader, out var leaderPlayer) ||
                        !KeepsFollowing(nt, player, leaderPlayer, localPlayer))
                        _splitScratch.Add(stream);
                }

                for (int i = 0; i < _splitScratch.Count; i++)
                {
                    if (_splitScratch[i].leader != null)
                        MaterializeFollower(_splitScratch[i]);
                }

                _splitScratch.Clear();
            }
        }
    }
}
