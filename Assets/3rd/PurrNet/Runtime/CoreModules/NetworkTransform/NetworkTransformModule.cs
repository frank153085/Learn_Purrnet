using System.Collections.Generic;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using Unity.Profiling;

namespace PurrNet.Modules
{
    [PackerDependencies]
    public partial class NetworkTransformModule : INetworkModule, IPromoteToServerModule
    {
        public static long entriesWrittenCount;
        public static long adaptiveHoldCount;
        public static long sharedPacketCount;

        static readonly ProfilerMarker _postFixedUpdateMarker = new ProfilerMarker("NetworkTransform.PostFixedUpdate");
        static readonly ProfilerMarker _gatherStateMarker = new ProfilerMarker("NetworkTransform.GatherState");
        static readonly ProfilerMarker _prepareUnreliableMarker = new ProfilerMarker("NetworkTransform.PrepareState");
        static readonly ProfilerMarker _queueChangedMarker = new ProfilerMarker("NetworkTransform.QueueChangedState");
        static readonly ProfilerMarker _decodeUnreliableMarker = new ProfilerMarker("NetworkTransform.DecodeState");
        static readonly ProfilerMarker _processAckMarker = new ProfilerMarker("NetworkTransform.ProcessAck");
        static readonly ProfilerMarker _flushAckMarker = new ProfilerMarker("NetworkTransform.FlushAck");
        static readonly ProfilerMarker _commitMarker = new ProfilerMarker("NetworkTransform.CommitPacket");

        private readonly TransformRegistry _registry;
        private readonly List<NetworkTransform> _changedTransforms = new();
        private readonly Dictionary<PlayerID, NTUnreliableSendStream> _sendStreams = new();
        private readonly Receiver _receiver;
        private readonly ScenePlayersModule _scenePlayers;
        private readonly PlayersBroadcaster _broadcaster;
        private readonly NetworkManager _manager;
        private readonly SceneID _scene;
        private readonly HierarchyFactory _factory;
        private bool _asServer;
        private ushort _currentTick;
        private BaselineAdoption _adoption = BaselineAdoption.Create();

        public NetworkTransformModule(NetworkManager manager, PlayersBroadcaster broadcaster,
            ScenePlayersModule scenePlayers, SceneID scene, HierarchyFactory factory)
        {
            _manager = manager;
            _scenePlayers = scenePlayers;
            _broadcaster = broadcaster;
            _scene = scene;
            _factory = factory;
            _registry = new TransformRegistry(this);
            _fanout = new GlobalFanout(this);
            _receiver = new Receiver(this);
        }

        public void PromoteToServerModule()
        {
            _registry.PromoteToServer();

            _asServer = true;
            ReleaseAllStreams();

            _registry.ResetStreams();
        }

        public void PostPromoteToServerModule()
        {
        }

        // The new server numbers its packets from the start, so a window left from the old server would drop them.
        internal void TransferToNewServer()
        {
            ReleaseAllStreams();

            _registry.ResetStreams();
        }

        public void Enable(bool asServer)
        {
            _asServer = asServer;
            _broadcaster.Subscribe<NetworkTransformUnreliableDelta>(OnUnreliableDelta);
            _broadcaster.Subscribe<NetworkTransformUnreliableAck>(OnUnreliableAck);
            _broadcaster.Subscribe<NetworkTransformUnreliableNack>(OnUnreliableNack);
            _broadcaster.Subscribe<NetworkTransformInitialState>(OnInitialState);
            _scenePlayers.onPlayerUnloadedScene += OnPlayerUnloadedScene;
        }

        public void Disable(bool asServer)
        {
            _broadcaster.Unsubscribe<NetworkTransformUnreliableDelta>(OnUnreliableDelta);
            _broadcaster.Unsubscribe<NetworkTransformUnreliableAck>(OnUnreliableAck);
            _broadcaster.Unsubscribe<NetworkTransformUnreliableNack>(OnUnreliableNack);
            _broadcaster.Unsubscribe<NetworkTransformInitialState>(OnInitialState);
            _scenePlayers.onPlayerUnloadedScene -= OnPlayerUnloadedScene;
            ReleaseAllStreams();
        }

        private void ReleaseAllStreams()
        {
            foreach (var stream in _sendStreams.Values)
                stream.Release(_repairs);
            _receiver.ReleaseAll();
            _repairs.Clear();
            if (_global != null)
            {
                _global.Release(_repairs);
                _global = null;
            }
            _sendStreams.Clear();
            _hostViewSeqs.Clear();
        }

        private void OnPlayerUnloadedScene(PlayerID player, SceneID scene, bool asServer)
        {
            if (scene != _scene)
                return;

            // Client streams are keyed PlayerID.Server; when the local player leaves the scene
            // both ends must restart, or a re-join pairs a fresh sender seq with a stale recv window.
            if (!asServer)
            {
                ReleaseAllStreams();
                return;
            }

            ReleaseSendStream(player);
            _receiver.Release(player);
        }

        private bool _hostView;
        private PlayerID _hostViewPlayer;
        private readonly List<ushort> _hostViewSeqs = new();

        private void RefreshHostView()
        {
            bool keeps = _broadcaster.keepsHostView &&
                         _manager.TryGetModule<PlayersManager>(false, out var players) &&
                         players.localPlayerId.HasValue;

            if (keeps == _hostView)
                return;

            _hostView = keeps;

            if (keeps)
            {
                _hostViewPlayer = _manager.localPlayer;
                return;
            }

            ReleaseSendStream(_hostViewPlayer);
            _hostViewSeqs.Clear();
        }

        private void SendDelta(PlayerID player, NetworkTransformUnreliableDelta delta, ushort seq)
        {
            if (_hostView && player == _hostViewPlayer)
            {
                _broadcaster.SendToHostView(delta, Channel.Unreliable);
                _hostViewSeqs.Add(seq);
                return;
            }

            _broadcaster.Send(player, delta, Channel.Unreliable);
        }

        private void AckHostView()
        {
            if (_hostViewSeqs.Count == 0)
                return;

            if (_hostView && _sendStreams.TryGetValue(_hostViewPlayer, out var stream))
            {
                for (var i = 0; i < _hostViewSeqs.Count; i++)
                    ProcessAck(stream, _hostViewSeqs[i], 0);
            }

            _hostViewSeqs.Clear();
        }

        private bool IsLive(NetworkTransform nt) => nt is not null && nt.registration.GetIndex(_asServer) >= 0;

        // Clears the baseline and bars every entry sent up to now from becoming one again:
        // a late ack of an earlier packet must not resurrect the state that was just dropped.
        private void ClearBaseline(NTUnreliableSendStream stream, NetworkID nid)
        {
            if (!_registry.TryGet(nid, out var nt))
                return;

            int index = nt.registration.GetIndex(_asServer);
            if (index >= 0 && index < stream.slots.baselines.Length)
            {
                stream.slots.baselines[index] = new NTBaselineSlot
                {
                    hasFloor = true,
                    floorTick = _currentTick
                };
            }
        }

        private void ClearAdaptive(NTUnreliableSendStream stream, NetworkID nid)
        {
            if (_registry.TryGet(nid, out var nt))
                stream.SetAdaptive(nt, null);
        }

        internal NTUnreliableSendStream GetSendStream(PlayerID player)
        {
            if (!_sendStreams.TryGetValue(player, out var stream))
            {
                stream = new NTUnreliableSendStream { asServer = _asServer };
                stream.slots.EnsureCapacity(_registry.slotCount);
                _sendStreams.Add(player, stream);
            }

            return stream;
        }

        internal void ReleaseSendStream(PlayerID player)
        {
            if (_sendStreams.Remove(player, out var stream))
                stream.Release(_repairs);
        }

        internal static void AddPending(NTUnreliableSendStream stream, NetworkTransform nt)
        {
            if (!nt || !nt.id.HasValue)
                return;

            var nid = nt.id.Value;

            // New transforms carry the highest ids, so most inserts land at the end of the list.
            int count = stream.pending.Count;
            var last = count > 0 ? stream.pending[count - 1] : null;
            if (count == 0 || (last is not null && last.registration.registered && last.registration.id < nid))
            {
                stream.pending.Add(nt);
                stream.SetPending(nt, true);
                return;
            }

            int lo = 0;
            int hi = stream.pending.Count - 1;

            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                var midNt = stream.pending[mid];
                if (!midNt || !midNt.id.HasValue)
                {
                    stream.pending.RemoveAt(mid);
                    hi = stream.pending.Count - 1;
                    continue;
                }

                var midNid = midNt.id.Value;
                if (midNid.Equals(nid))
                {
                    stream.pending[mid] = nt;
                    stream.SetPending(nt, true);
                    return;
                }

                if (midNid < nid)
                    lo = mid + 1;
                else
                    hi = mid - 1;
            }

            stream.pending.Insert(lo, nt);
            stream.SetPending(nt, true);
        }

        internal static bool RemovePending(NTUnreliableSendStream stream, NetworkID nid)
        {
            int lo = 0;
            int hi = stream.pending.Count - 1;

            while (lo <= hi)
            {
                int mid = (lo + hi) >> 1;
                var midNt = stream.pending[mid];
                if (!midNt || !midNt.id.HasValue)
                {
                    stream.pending.RemoveAt(mid);
                    hi = stream.pending.Count - 1;
                    continue;
                }

                var midNid = midNt.id.Value;
                if (midNid.Equals(nid))
                {
                    stream.pending.RemoveAt(mid);
                    stream.SetPending(midNt, false);
                    return true;
                }

                if (midNid < nid)
                    lo = mid + 1;
                else
                    hi = mid - 1;
            }

            return false;
        }

        internal NTUnreliableRecvStream GetRecvStream(PlayerID player) => _receiver.GetStream(player);

        private void OnUnreliableDelta(PlayerID player, NetworkTransformUnreliableDelta data, bool asServer)
        {
            if (data.scene != _scene)
                return;

            var sender = asServer ? player : PlayerID.Server;
            var stream = GetRecvStream(sender);

            if (data.ack.HasValue && _sendStreams.TryGetValue(sender, out var sendStream))
            {
                var ack = data.ack.Value;
                ProcessAck(sendStream, ack.seq, ack.ackBits);
            }

            _receiver.Decode(sender, stream, data, asServer);
        }

        private void OnUnreliableAck(PlayerID player, NetworkTransformUnreliableAck data, bool asServer)
        {
            if (data.scene != _scene)
                return;

            var key = asServer ? player : PlayerID.Server;
            if (_sendStreams.TryGetValue(key, out var stream))
                ProcessAck(stream, data.seq, data.ackBits);
        }

        internal void ProcessAck(NTUnreliableSendStream stream, ushort seq, uint ackBits) =>
            BaselineAdoption.ProcessAck(this, stream, seq, ackBits);

        internal void SendInitialState(IReadOnlyList<PlayerID> players, NetworkID id, in NetworkTransformState state,
            byte gen)
        {
            _broadcaster.Send(players, new NetworkTransformInitialState
            {
                scene = _scene,
                id = id,
                state = state,
                gen = gen
            });
        }

        private void OnInitialState(PlayerID player, NetworkTransformInitialState data, bool asServer)
        {
            if (asServer || data.scene != _scene)
                return;

            if (_factory.TryGetIdentity(_scene, data.id, out var identity) && identity is NetworkTransform nt)
                nt.TryApplyTargetedState(data.state, true, data.gen);
        }

        private void OnUnreliableNack(PlayerID player, NetworkTransformUnreliableNack data, bool asServer)
        {
            // One module per scene receives every NACK message; only the addressed one owns the list.
            if (data.scene != _scene || data.ids.isDisposed || data.ticks.isDisposed)
                return;

            try
            {

                var key = asServer ? player : PlayerID.Server;
                if (!_sendStreams.TryGetValue(key, out var stream))
                    return;

                var localPlayer = GetLocalPlayer();

                for (int i = 0; i < data.ids.Count; i++)
                {
                    var id = data.ids[i];
                    if (i < data.ticks.Count && IsAnsweredNack(stream, id, data.ticks[i]))
                        continue;

                    if (stream.shared != null)
                    {
                        if (!_registry.TryGet(id, out var resetNt))
                            continue;
                        _fanout.AddException(stream, resetNt.registration.GetIndex(_asServer));
                    }
                    ClearBaseline(stream, id);
                    ClearAdaptive(stream, id);

                    if (stream.pendingInitialized && _registry.TryGet(id, out var nt) &&
                        IsSendCandidate(nt, key, localPlayer))
                        AddPending(stream, nt);
                }
            }
            finally
            {
                if (!data.ids.isDisposed)
                    data.ids.Dispose();
                if (!data.ticks.isDisposed)
                    data.ticks.Dispose();
            }
        }

        private bool IsAnsweredNack(NTUnreliableSendStream stream, NetworkID nid, ushort tick)
        {
            if (!_registry.TryGet(nid, out var nt))
                return false;

            int index = nt.registration.GetIndex(_asServer);
            var state = stream.shared != null && !stream.slots.IsOverridden(index) ? stream.shared : stream;
            if (index < 0 || index >= state.slots.baselines.Length)
                return false;

            ref var baseline = ref state.slots.baselines[index];
            if (baseline.has)
                return (short)(baseline.tick - tick) > 0;

            return baseline.hasFloor && (short)(baseline.floorTick - tick) >= 0;
        }

        private PlayerID GetLocalPlayer()
        {
            if (_hostView)
                return PlayerID.Server;

            if (_manager.TryGetModule<PlayersManager>(false, out var _players))
                return _players.localPlayerId.GetValueOrDefault();
            return PlayerID.Server;
        }

        private bool IsSendCandidate(NetworkTransform nt, PlayerID player, PlayerID localPlayer)
        {
            if (!nt || !nt.IsSpawned(_asServer) || !nt.id.HasValue)
                return false;

            if (player == PlayerID.Server)
                return nt.IsControlling(localPlayer, false);

            return !nt.IsControlling(player, false) && nt.IsObserver(player);
        }

        private NTUnreliableSendStream PrepareSendStream(PlayerID player, PlayerID localPlayer)
        {
            var stream = GetSendStream(player);
            if (stream.pendingInitialized)
                return stream;

            stream.pendingInitialized = true;

            for (int i = 0; i < _registry.Count; i++)
            {
                var nt = _registry[i];
                if (IsSendCandidate(nt, player, localPlayer))
                    AddPending(stream, nt);
            }

            return stream;
        }

        private void QueueChangedStates(List<NetworkTransform> changed, PlayerID localPlayer)
        {
            using var _ = _queueChangedMarker.Auto();

            if (_global != null && changed.Count > 0)
            {
                var additions = ListPool<NetworkTransform>.Instantiate();
                for (int i = 0; i < changed.Count; i++)
                {
                    if (!_global.IsPending(changed[i]) && !_fanout.StaysDemoted(changed[i], localPlayer))
                        additions.Add(changed[i]);
                }

                if (additions.Count > 0)
                    MergePending(_global, additions);
                ListPool<NetworkTransform>.Destroy(additions);

                _fanout.QueueChangedExceptions(changed);
            }

            foreach (var (player, stream) in _sendStreams)
            {
                if (!stream.pendingInitialized || stream.shared != null)
                    continue;

                // Binary insertion is cheaper for tiny changesets. Larger changesets are
                // already NetworkID-sorted by the gather loop, so merge them in linear time.
                if (changed.Count <= 4)
                {
                    for (int i = 0; i < changed.Count; i++)
                    {
                        var nt = changed[i];
                        if (IsSendCandidate(nt, player, localPlayer))
                            AddPending(stream, nt);
                    }
                    continue;
                }

                // A continuously moving transform normally remains pending while its previous
                // revision is in flight. In that common benchmark/gameplay case every changed ID
                // is already present, so avoid allocating and copying the same full list again.
                if (stream.pending.Count >= _registry.Count ||
                    !HasMissingSendCandidate(stream, changed, player, localPlayer))
                    continue;

                var additions = ListPool<NetworkTransform>.Instantiate();
                try
                {
                    for (int i = 0; i < changed.Count; i++)
                    {
                        var nt = changed[i];
                        if (IsSendCandidate(nt, player, localPlayer))
                            additions.Add(nt);
                    }

                    MergePending(stream, additions);
                }
                finally
                {
                    ListPool<NetworkTransform>.Destroy(additions);
                }
            }
        }

        private bool HasMissingSendCandidate(NTUnreliableSendStream stream, List<NetworkTransform> changed,
            PlayerID player, PlayerID localPlayer)
        {
            for (int changedIndex = 0; changedIndex < changed.Count; changedIndex++)
            {
                var nt = changed[changedIndex];
                if (!stream.IsPending(nt) && IsSendCandidate(nt, player, localPlayer))
                    return true;
            }

            return false;
        }

        internal static void MergePending(NTUnreliableSendStream stream, List<NetworkTransform> additions)
        {
            if (additions.Count == 0)
                return;

            for (int i = 0; i < additions.Count; i++)
                stream.SetPending(additions[i], true);

            if (stream.pending.Count == 0)
            {
                stream.pending.AddRange(additions);
                return;
            }

            var merged = ListPool<NetworkTransform>.Instantiate();
            try
            {
                int pendingIndex = 0;
                int additionIndex = 0;

                while (pendingIndex < stream.pending.Count && additionIndex < additions.Count)
                {
                    var pending = stream.pending[pendingIndex];
                    var addition = additions[additionIndex];
                    var pendingId = pending.id!.Value;
                    var additionId = addition.id!.Value;

                    if (pendingId.Equals(additionId))
                    {
                        merged.Add(addition);
                        pendingIndex++;
                        additionIndex++;
                    }
                    else if (pendingId < additionId)
                    {
                        merged.Add(pending);
                        pendingIndex++;
                    }
                    else
                    {
                        merged.Add(addition);
                        additionIndex++;
                    }
                }

                while (pendingIndex < stream.pending.Count)
                    merged.Add(stream.pending[pendingIndex++]);
                while (additionIndex < additions.Count)
                    merged.Add(additions[additionIndex++]);

                stream.pending.Clear();
                stream.pending.AddRange(merged);
            }
            finally
            {
                ListPool<NetworkTransform>.Destroy(merged);
            }
        }

        // Worst-case bits for one entry's framing (len delta + nid delta).
        private const int ENTRY_HEADER_BITS = 128;
        // Wrapper overhead: broadcast type hash + scene + seq + ByteData length prefix.
        private const int UNRELIABLE_PACKET_OVERHEAD = 32;

        internal static long CalculateBudgetBits(int transportMtu)
        {
            long payloadBytes = (long)transportMtu - UNRELIABLE_PACKET_OVERHEAD;
            if (payloadBytes < 128)
                payloadBytes = 128;
            return payloadBytes * 8L;
        }

        private struct NTEntryPlan
        {
            public bool absolute;
            public bool sameDist;
            public int dist;
            public byte gen;
            public BitPacker stateBits;
            public int bits;
        }

        // Least significant bit first: absolute + generation, or delta + repeat flag
        // followed by the baseline distance only when it changes.
        private static void WriteEntryHeader(BitPacker packer, bool absolute, byte gen, bool sameDist, int dist)
        {
            if (absolute)
                packer.WriteBits(1UL | ((ulong)gen << 1), 9);
            else if (sameDist)
                packer.WriteBits(2, 2);
            else
                packer.WriteBits((ulong)(dist - 1) << 2, 2 + NTUnreliable.DISTANCE_BITS);
        }

        private static void WriteEntry(BitPacker packer, in NTEntryPlan plan)
        {
            WriteEntryHeader(packer, plan.absolute, plan.gen, plan.sameDist, plan.dist);
            packer.WriteBitsWithoutConsumingIt(plan.stateBits, plan.stateBits.positionInBits);
        }

        private static NTWriteResult TryWriteEntry(NetworkTransform nt, NTUnreliableSendStream stream,
            ushort currentTick, int lastDist, out NTEntryPlan plan, out int newLastDist,
            out NetworkTransformVelocity velocity, out byte gen, out uint genEpoch, bool force = false)
        {
            plan = default;
            newLastDist = lastDist;
            velocity = default;
            var nid = nt.registration.id;
            var generation = stream.generationOverrides.Count > 0 &&
                             stream.generationOverrides.TryGetValue(nid, out var overridden)
                ? overridden
                : new NTUnreliableGeneration { gen = nt.sendGen, epoch = nt.sendGenEpoch };
            gen = generation.gen;
            genEpoch = generation.epoch;

            ref var baseline = ref stream.slots.baselines[nt.registration.GetIndex(stream.asServer)];
            bool hasAcked = baseline.has && baseline.genEpoch == genEpoch;

            ref readonly var current = ref nt.capturedState;
            NTLastAdaptiveWrite lastWrite = null;
            bool hasLastWrite = nt.hasSyncStrategy && (lastWrite = stream.GetAdaptive(nt)) != null;

            // Suppression must not depend on baseline age — a resting object's baseline never
            // refreshes, and re-sending absolutes for it every 32 packets floods static scenes.
            if (!force && hasAcked && baseline.revision == nt.capturedRevision &&
                (!nt.hasSyncStrategy || !hasLastWrite ||
                 (lastWrite.restConfirmed && lastWrite.redundancy == 0)))
                return NTWriteResult.SkipAcked;

            if (nt.hasSyncStrategy &&
                !TryAdvanceAdaptive(nt, stream, currentTick, in baseline, hasAcked, force, ref lastWrite))
                return NTWriteResult.Hold;

            int tickDist = hasAcked ? (short)(currentTick - baseline.tick) : 0;
            int dist = tickDist;
            bool canDelta = hasAcked && tickDist >= 1 && tickDist < NTUnreliable.MAX_BASELINE_AGE &&
                            nt.CanDeltaAgainst(baseline.state);

            var cache = nt.unreliableEncodeCache ??= new NTEncodeCache();
            cache.BeginTick(currentTick);

            if (canDelta)
            {
                gen = baseline.gen;
                genEpoch = baseline.genEpoch;
                plan.sameDist = dist == lastDist;
                plan.dist = dist;

                if (!plan.sameDist)
                    newLastDist = dist;

                if (!cache.TryGetDelta(baseline.tick, baseline.velocity, out var stateBits, out velocity))
                {
                    var predicted = NTUnreliable.GetDeltaPrediction(baseline.state, baseline.velocity, tickDist);
                    stateBits = cache.ClaimDeltaSlot(baseline.tick, baseline.velocity);
                    nt.WriteDeltaState(stateBits, baseline.state, predicted);
                    velocity = NetworkTransformVelocity.Derive(baseline.state, current, tickDist);
                    cache.CompleteDeltaSlot(velocity);
                }

                plan.stateBits = stateBits;
                plan.bits = 2 + (plan.sameDist ? 0 : NTUnreliable.DISTANCE_BITS) + stateBits.positionInBits;
            }
            else
            {
                plan.absolute = true;
                plan.gen = gen;
                var stateBits = cache.GetAbsolute(nt);
                plan.stateBits = stateBits;
                plan.bits = 9 + stateBits.positionInBits;

                if (nt.hasSyncStrategy && lastWrite != null)
                    ResetAdaptiveAfterAbsolute(nt, stream, currentTick, lastWrite);
            }

            return NTWriteResult.Written;
        }

        private void FlushUnreliablePacket(PlayerID player, NTUnreliableSendStream stream, BitPacker packer,
            List<NTUnreliableEntry> pending, int countPos, int writtenCount)
        {
            var lastPos = packer.positionInBits;
            packer.SetBitPosition(countPos);
            Packer<int>.Write(packer, writtenCount);
            packer.SetBitPosition(lastPos);

            CommitPacket(player, stream, packer, pending);
            packer.Dispose();
        }

        private void CommitPacket(PlayerID player, NTUnreliableSendStream stream, BitPacker packer,
            List<NTUnreliableEntry> pending, List<NetworkID> excluded = null, bool patch = false,
            bool keepBytes = false)
        {
            using var _ = _commitMarker.Auto();
            ref var delivery = ref stream.delivery;
            // Shared packets never advance a follower's own baseline. Only the deferred
            // anchor needs their entries for loss recovery, even when the ack is late.
            bool keepEntries = stream != _global && (_global == null || stream.shared != _global || patch);
            bool anchor = NTUnreliable.IsAnchorTick(_currentTick);
            delivery.RecordSlot(_currentTick, anchor, patch, keepEntries ? pending : null);

            if (anchor && stream.asServer)
            {
                byte[] bytes = null;
                int length = 0;
                if (keepBytes)
                {
                    var span = packer.ToByteData().span;
                    length = span.Length;
                    bytes = _repairs.Copy(span);
                }

                delivery.DeferAnchor(_currentTick, pending, patch, excluded, bytes, length);
            }

            ushort seq = delivery.Advance();

            // The shared stream only encodes; peers send its packets under their own sequence.
            if (stream == _global)
                return;

            var delta = new NetworkTransformUnreliableDelta(_scene, seq, _currentTick, packer) { patch = patch };
            _receiver.AttachAck(player, ref delta);
            SendDelta(player, delta, seq);
        }

        private readonly SharedPacketCache _sharedPackets = new();

        // Keep body offsets so partially observing peers can copy their entries without
        // re-encoding them. An MTU retry starts a fresh header chain on the next packet.
        private int EncodeSharePacket(int start)
        {
            using var _ = _prepareUnreliableMarker.Auto();
            var stream = _global;
            NTSharePacket record = null;
            int lastDist = 0;
            NetworkID lastNid = default;
            PackedInt lastLen = default;

            int i = start;
            for (; i < stream.pending.Count; i++)
            {
                var nt = stream.pending[i];
                var result = TryWriteEntry(nt, stream, _currentTick, lastDist, out var plan, out var newLastDist,
                    out var velocity, out var wireGen, out var wireGenEpoch);
                if (result == NTWriteResult.Hold)
                {
                    adaptiveHoldCount++;
                    continue;
                }

                if (result != NTWriteResult.Written)
                    continue;

                if (record != null && record.packet.positionInBits + plan.bits + ENTRY_HEADER_BITS > stream.budgetBits)
                    break;

                record ??= _sharedPackets.Rent();
                var packer = record.packet;
                entriesWrittenCount++;
                PackedInt length = plan.bits;
                var nid = nt.registration.id;
                DeltaPacker<PackedInt>.Write(packer, lastLen, length);
                DeltaPacker<NetworkID>.Write(packer, lastNid, nid);
                WriteEntry(packer, plan);
                lastLen = length;
                lastNid = nid;
                lastDist = newLastDist;

                int bodyBits = plan.stateBits.positionInBits;
                int index = record.entries.Count;
                if (index == record.refs.Length)
                    System.Array.Resize(ref record.refs, index * 2);
                record.refs[index] = new NTEntryRef
                {
                    nid = nid,
                    transform = nt,
                    life = nt.registration.life,
                    index = nt.registration.GetIndex(_asServer),
                    bodyStart = packer.positionInBits - bodyBits,
                    bodyBits = bodyBits,
                    dist = plan.dist,
                    absolute = plan.absolute,
                    gen = plan.gen
                };
                record.entries.hasAbsolute |= plan.absolute;
                record.entries.Add(new NTUnreliableEntry
                {
                    nid = nid,
                    state = nt.capturedState,
                    velocity = velocity,
                    tick = _currentTick,
                    gen = wireGen,
                    genEpoch = wireGenEpoch,
                    revision = nt.capturedRevision,
                    life = nt.registration.life,
                    transform = nt
                });
            }

            if (record != null)
            {
                var packer = record.packet;
                var lastPos = packer.positionInBits;
                packer.SetBitPosition(0);
                Packer<int>.Write(packer, record.entries.Count);
                packer.SetBitPosition(lastPos);
                CommitPacket(default, stream, packer, record.entries);
            }

            return i;
        }

        private static bool VelocityEquals(in NetworkTransformVelocity a, in NetworkTransformVelocity b)
        {
            return a.posX == b.posX && a.posY == b.posY && a.posZ == b.posZ &&
                   a.rotX == b.rotX && a.rotY == b.rotY && a.rotZ == b.rotZ && a.rotW == b.rotW &&
                   a.scaleX == b.scaleX && a.scaleY == b.scaleY && a.scaleZ == b.scaleZ;
        }

        private readonly GlobalFanout _fanout;
        private NTUnreliableSendStream _global;
        private readonly NTRepairCache _repairs = new();

        internal void ControllerChanged(NetworkTransform nt) =>
            _fanout.ForgetDemotion(nt.registration.GetIndex(_asServer));

        private void SendUnreliableStates(PlayerID player, NTUnreliableSendStream stream)
        {
            _prepareUnreliableMarker.Begin();

            if (stream.budgetBits == 0)
                stream.budgetBits = CalculateBudgetBits(_manager.GetMTU(player, Channel.Unreliable, _asServer));

            long budgetBits = stream.budgetBits;

            BitPacker packer = null;
            List<NTUnreliableEntry> pending = null;
            int countPos = 0;
            int writtenCount = 0;
            int lastDist = 0;
            NetworkID lastNid = default;
            PackedInt lastLen = default;

            for (var i = 0; i < stream.pending.Count;)
            {
                var nt = stream.pending[i];

                // Observer, ownership, registration, and reset callbacks maintain membership.
                // Keep only a defensive destroyed/unregistered guard in the hot send loop.
                if (!IsLive(nt))
                {
                    stream.pending.RemoveAt(i);
                    continue;
                }

                var nid = nt.registration.id;
                var writeResult = TryWriteEntry(nt, stream, _currentTick, lastDist, out var plan, out var newLastDist,
                    out var velocity, out var wireGen, out var wireGenEpoch);

                if (nt.adaptiveDebugDumpEnabled)
                    nt.DebugDumpLine($"send,tick={_currentTick},to={player},result={writeResult}," +
                                     $"pos={NetworkTransform.DebugPos(nt.capturedState)}");

                if (writeResult == NTWriteResult.SkipAcked)
                {
                    stream.pending.RemoveAt(i);
                    stream.SetPending(nt, false);
                    continue;
                }

                if (writeResult == NTWriteResult.Hold)
                {
                    adaptiveHoldCount++;
                    i++;
                    continue;
                }

                entriesWrittenCount++;

                int entryBits = plan.bits;

                if (writtenCount > 0 && packer!.positionInBits + entryBits + ENTRY_HEADER_BITS > budgetBits)
                {
                    FlushUnreliablePacket(player, stream, packer, pending, countPos, writtenCount);
                    packer = null;
                    pending = null;
                    writtenCount = 0;
                    lastDist = 0;
                    lastNid = default;
                    lastLen = default;

                    // the new packet restarts the dist chain, so re-encode
                    if (TryWriteEntry(nt, stream, _currentTick, lastDist, out plan, out newLastDist, out velocity,
                            out wireGen, out wireGenEpoch) != NTWriteResult.Written)
                        continue;
                    entryBits = plan.bits;
                }

                if (packer == null)
                {
                    packer = BitPackerPool.Get();
                    pending = NTSharedEntries.Rent();
                    countPos = packer.positionInBits;
                    Packer<int>.Write(packer, 0);
                }

                PackedInt length = entryBits;

                DeltaPacker<PackedInt>.Write(packer, lastLen, length);
                lastLen = length;
                DeltaPacker<NetworkID>.Write(packer, lastNid, nid);
                WriteEntry(packer, plan);

                lastNid = nid;
                lastDist = newLastDist;
                writtenCount += 1;
                if (plan.absolute)
                    ((NTSharedEntries)pending).hasAbsolute = true;
                pending.Add(new NTUnreliableEntry
                {
                    nid = lastNid,
                    state = nt.capturedState,
                    velocity = velocity,
                    tick = _currentTick,
                    gen = wireGen,
                    genEpoch = wireGenEpoch,
                    revision = nt.capturedRevision,
                    life = nt.registration.life,
                    transform = nt
                });

                i++;
            }

            if (writtenCount > 0)
                FlushUnreliablePacket(player, stream, packer, pending, countPos, writtenCount);

            _prepareUnreliableMarker.End();
        }

        private void SendStatesTo(PlayerID player, PlayerID localPlayer)
        {
            var stream = PrepareSendStream(player, localPlayer);
            if (stream.pending.Count > 0)
                SendUnreliableStates(player, stream);
        }

        public void Register(NetworkTransform networkTransform)
        {
            if (!networkTransform.id.HasValue)
                return;

            _registry.Register(networkTransform);

            if (_global != null && _global.pendingInitialized)
            {
                _global.slots.EnsureCapacity(_registry.slotCount);
                AddPending(_global, networkTransform);
            }

            if (_sendStreams.Count == 0)
                return;

            var localPlayer = GetLocalPlayer();
            foreach (var (player, stream) in _sendStreams)
            {
                if (!stream.pendingInitialized || stream.shared != null)
                    continue;

                if (IsSendCandidate(networkTransform, player, localPlayer))
                    AddPending(stream, networkTransform);
            }
        }

        public void Unregister(NetworkTransform networkTransform)
        {
            int index = _registry.BeginUnregister(networkTransform);
            bool wasRegistered = index >= 0;
            var nid = wasRegistered ? networkTransform.registration.id : networkTransform.id.GetValueOrDefault();

            if (_global != null && (wasRegistered || networkTransform.id.HasValue))
            {
                if (wasRegistered)
                    _global.slots.ForgetBaseline(index);
                RemovePending(_global, nid);
            }

            if (wasRegistered || networkTransform.id.HasValue)
            {
                // Entries still in flight carry the registration's life, so their acks are
                // ignored after this; no need to scan every stream's send history here.
                foreach (var stream in _sendStreams.Values)
                {
                    // Shared baselines were cleared above. Peers own only their exceptions.
                    if (stream.shared != null)
                    {
                        if (wasRegistered && stream.slots.IsOverridden(index))
                            GlobalFanout.RemoveException(stream, index, nid);
                        continue;
                    }

                    if (wasRegistered)
                        stream.slots.ForgetBaseline(index);
                    stream.generationOverrides.Remove(nid);
                    RemovePending(stream, nid);
                }
            }

            if (wasRegistered)
                _registry.FinishUnregister(networkTransform, index);
        }

        internal void InvalidateSendBaseline(PlayerID player, NetworkID nid, bool enqueue = true)
        {
            if (!_sendStreams.TryGetValue(player, out var stream))
                return;

            // Fanout evaluates the final observer set once for all changes in this tick.
            if (stream.shared != null)
            {
                stream.tickInvalidations.Add(nid);
                return;
            }

            ApplyInvalidation(player, stream, nid, enqueue);
        }

        // Per-observer fast path: the transform is in hand, so no registry searches, and the
        // pending list is only touched when membership actually changes.
        internal void InvalidateSendBaseline(PlayerID player, NetworkTransform nt, bool enqueue)
        {
            if (!_sendStreams.TryGetValue(player, out var stream))
                return;

            int index = nt.registration.GetIndex(_asServer);
            if (index < 0 || !nt.registration.id.Equals(nt.id.GetValueOrDefault()))
            {
                InvalidateSendBaseline(player, nt.id.GetValueOrDefault(), enqueue);
                return;
            }

            var nid = nt.registration.id;
            if (stream.shared != null)
            {
                stream.tickInvalidations.Add(nid);
                return;
            }

            if (index < stream.slots.baselines.Length)
            {
                stream.slots.baselines[index] = new NTBaselineSlot
                {
                    hasFloor = true,
                    floorTick = _currentTick
                };

                if (stream.slots.adaptiveByIndex[index] != null)
                    stream.slots.SetAdaptiveAt(index, null);
            }

            if (stream.generationOverrides.Count > 0)
                stream.generationOverrides.Remove(nid);

            bool pending = index < stream.slots.pendingByIndex.Length && stream.slots.pendingByIndex[index];
            bool candidate = enqueue && stream.pendingInitialized && IsSendCandidate(nt, player, GetLocalPlayer());

            if (candidate)
            {
                if (!pending)
                    AddPending(stream, nt);
            }
            else if (pending)
            {
                RemovePending(stream, nid);
            }
        }

        private void ApplyInvalidation(PlayerID player, NTUnreliableSendStream stream, NetworkID nid, bool enqueue)
        {
            ClearBaseline(stream, nid);
            ClearAdaptive(stream, nid);
            stream.generationOverrides.Remove(nid);

            if (enqueue && stream.pendingInitialized && _registry.TryGet(nid, out var nt) &&
                IsSendCandidate(nt, player, GetLocalPlayer()))
                AddPending(stream, nt);
            else
                RemovePending(stream, nid);
        }

        internal void PrepareTargetedReset(PlayerID target, NetworkID nid, byte gen, uint genEpoch)
        {
            if (_global != null && _registry.TryGet(nid, out var resetNt))
            {
                int index = resetNt.registration.GetIndex(_asServer);
                foreach (var stream in _sendStreams.Values)
                {
                    if (stream.shared == _global)
                        _fanout.AddException(stream, index);
                }
            }

            // Preserve the current reset behavior: materialize all shared baselines before
            // applying the per-peer generation overrides.
            foreach (var stream in _sendStreams.Values)
            {
                if (stream.shared == null)
                    continue;
                for (int index = 0; index < _registry.slotCount; index++)
                    _fanout.AddException(stream, index);
            }

            foreach (var (player, stream) in _sendStreams)
            {
                if (player == target)
                {
                    InvalidateSendBaseline(target, nid, true);
                    continue;
                }

                if (!stream.generationOverrides.ContainsKey(nid))
                    stream.generationOverrides[nid] = new NTUnreliableGeneration { gen = gen, epoch = genEpoch };
            }
        }

        internal void ClearGenerationOverrides(NetworkID nid)
        {
            bool hasTransform = _registry.TryGet(nid, out var nt);
            var localPlayer = hasTransform ? GetLocalPlayer() : default;

            foreach (var (player, stream) in _sendStreams)
            {
                stream.generationOverrides.Remove(nid);

                if (!hasTransform || !stream.pendingInitialized || stream.shared != null)
                    continue;

                if (IsSendCandidate(nt, player, localPlayer))
                    AddPending(stream, nt);
                else
                    RemovePending(stream, nid);
            }
        }

        public void PostFixedUpdate()
        {
            using var _ = _postFixedUpdateMarker.Auto();

            if (_asServer)
                RefreshHostView();

            var localPlayer = GetLocalPlayer();
            uint localTick = _manager.tickModule.localTick;
            _currentTick = (ushort)localTick;
            if (_asServer)
            {
                if (NTUnreliable.IsAnchorTick(_currentTick))
                    _repairs.Expire(_currentTick);
                _adoption.UpdateDelay(_sendStreams.Values);
            }

            _receiver.RenderAdaptiveStates(localTick);

            // Catching up: only the frame's last tick sends; the earlier ones' states are
            // superseded within the same frame anyway.
            if (_manager.tickModule.hasQueuedTicks && !NTUnreliable.IsAnchorTick(_currentTick))
                return;

            int ntCount = _registry.Count;
            _changedTransforms.Clear();

            _gatherStateMarker.Begin();
            for (var i = 0; i < ntCount; i++)
            {
                var nt = _registry[i];
                if (nt.IsControlling(localPlayer, _asServer))
                {
                    uint previousRevision = nt.capturedRevision;
                    nt.GatherAndCapture(_currentTick);

                    if (nt.capturedRevision != previousRevision && nt.id.HasValue)
                        _changedTransforms.Add(nt);
                }
            }
            _gatherStateMarker.End();

            QueueChangedStates(_changedTransforms, localPlayer);

            if (!_asServer)
            {
                SendStatesTo(PlayerID.Server, localPlayer);
            }
            else if (_scenePlayers.TryGetPlayersInScene(_scene, out var players))
            {
                try
                {
                    _fanout.SendGlobalFanout(players, localPlayer);
                }
                finally
                {
                    _sharedPackets.Release();
                }
            }
            AckHostView();
            _receiver.FlushAcks();
        }
    }
}
