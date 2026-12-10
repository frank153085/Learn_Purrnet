using System.Collections.Generic;
using System;
using System.Linq;
using PurrNet;
using PurrNet.Modules;
using UnityEngine;
using PurrNet.Transports;

namespace LearnPurrnet.Arena
{
    [RequireComponent(typeof(NetworkManager))]
    public sealed partial class ArenaServer : MonoBehaviour
    {
        sealed class Room
        {
            public int number, generation = 1, debugRevision;
            public PlayerID creator;
            public RoomGame game;
            public RoomRoster seats;
            public ArenaSceneLoad live, next;
            public bool waiting;
            public RoomStage announced;
            public string announcedStatus;
            public string runningStatus;
            public int Count => seats.Count;
            public RoomStage Stage => Count == 0 ? RoomStage.Recycling :
                waiting || live.Game == null ? RoomStage.Loading :
                live.Round == null ? RoomStage.Waiting : RoomStage.Running;
            public string Status => Stage == RoomStage.Running ? runningStatus : Stage switch { RoomStage.Waiting => "Waiting", RoomStage.Loading => live.Queued ? "等待加载名额" : "Loading", _ => "Recycling" };
        }
        public GameRegistry Games { private get; set; }
        public RoundContext FindRound(int number) => rooms.TryGetValue(number, out var r) ? r.live.Round : null;
        NetworkManager net;
        int nextRoom = 1000, measuredTicks;
        readonly Dictionary<int, Room> rooms = new Dictionary<int, Room>();
        readonly Dictionary<PlayerID, Room> membership = new Dictionary<PlayerID, Room>();
        readonly HashSet<int> retired = new();
        RoomSceneLoader scenes;
        ArenaLobbyDirectory directory;
        RoomCommandRouter commands;
        public int RoomCount => rooms.Count;
        [SerializeField] RoomCapacity capacity = new();
        public RoomCapacity Capacity => capacity;
        public int LoadingScenes => scenes.Loading;
        public int QueuedScenes => scenes.Waiting;
#if UNITY_EDITOR || ARENA_DEV
        const bool DevelopmentRoom = true;
#else
        static readonly bool DevelopmentRoom = false;
#endif
        void Awake()
        {
            net = GetComponent<NetworkManager>();
            commands = new RoomCommandRouter(net, player => membership.TryGetValue(player, out var room) ? room.live.Round : null);
            scenes = new RoomSceneLoader(net, capacity);
            directory = new ArenaLobbyDirectory(() => rooms.Values.Where(r => r.Count > 0)
                .Select(r => new RoomListing { room = r.number, players = r.Count, stage = r.Stage, status = r.Status, game = r.game.id, capacity = r.seats.Capacity })
                .ToArray());
            net.Subscribe<RoomDebugRequest>(DebugRequest, true);
            net.Subscribe<RoomRequest>(Request, true);
            net.onPlayerLoadedScene += Loaded;
            net.onPlayerLeft += Disconnected;
            net.onTick += Tick;
            net.onServerConnectionState += ServerState;
        }
        void OnDestroy()
        {
            net.Unsubscribe<RoomDebugRequest>(DebugRequest, true);
            net.Unsubscribe<RoomRequest>(Request, true);
            net.onPlayerLoadedScene -= Loaded;
            net.onPlayerLeft -= Disconnected;
            net.onTick -= Tick;
            net.onServerConnectionState -= ServerState;
            ServerState(ConnectionState.Disconnected);
        }
        void ServerState(ConnectionState state)
        {
            if (state != ConnectionState.Disconnected) return;
            foreach (var room in rooms.Values)
                room.live.Round?.Dispose();
            rooms.Clear();
            membership.Clear();
            retired.Clear();
            scenes.OnServerStopped();
            directory.Clear();
        }
        void Request(PlayerID p, RoomRequest msg, bool server)
        {
            membership.TryGetValue(p, out var room);
            switch (msg.action)
            {
            case RoomAction.List:
                if (room == null)
                    directory.Browse(p);
                return;
            case RoomAction.Leave:
                if (room != null && msg.room == room.number && msg.generation == room.generation)
                    Leave(p, room, false);
                return;
            case RoomAction.Ready:
                if (room != null && msg.room == room.number && msg.generation == room.generation &&
                    room.Stage != RoomStage.Running && !room.waiting)
                    room.seats.Ready(room.seats.Find(p));
                Reply(p, readyReply: true);
                return;
            case RoomAction.Restart:
                TryRestart(p, msg.room, msg.generation);
                return;
            }
            if (room != null)
            {
                Reply(p, RoomNotice.AlreadyInRoom);
                return;
            }
            if (msg.action == RoomAction.Create && Games.TryGet(msg.game, out var definition))
            {
                if (rooms.Count >= capacity.Rooms) { Reply(p, RoomNotice.RoomsFull); return; }
                if (membership.Count >= capacity.PlaySeats) { Reply(p, RoomNotice.PlaySeatsFull); return; }
                var world = scenes.Load(definition, nextRoom + 1, 1);
                if (world == null)
                {
                    Reply(p, RoomNotice.MapUnavailable);
                    return;
                }
                room = new Room { number = ++nextRoom, creator = p, game = definition, live = world,
                                  seats = new RoomRoster(definition.capacity) };
                rooms.Add(room.number, room);
            }
            else if (msg.action != RoomAction.Join || !rooms.TryGetValue(msg.room, out room) ||
                     room.Stage == RoomStage.Running || room.Count == 0 || room.Count >= room.seats.Capacity)
            {
                Reply(p, RoomNotice.RoomUnavailable);
                return;
            }
            else if (membership.Count >= capacity.PlaySeats)
            {
                Reply(p, RoomNotice.PlaySeatsFull);
                return;
            }
            room.seats.Add(p);
            membership.Add(p, room);
            directory.Remove(p);
            if (room.live.Game != null && !room.waiting)
                room.live.Invite(net, p);
            if (room.next != null && room.next.Game != null)
                room.next.Invite(net, p);
            RoomChanged(room);
            if (room.live.Queued) Reply(p, RoomNotice.LoadQueued);
        }
        public bool TryRestart(PlayerID p, int number, int generation)
        {
            if (!DevelopmentRoom || !membership.TryGetValue(p, out var room) || room.creator != p ||
                number != room.number || generation != room.generation || room.Count < room.game.minimum ||
                room.next != null || room.Stage != RoomStage.Running && !room.waiting) return false;
            room.next = scenes.Load(room.game, room.number, room.generation + 1);
            if (room.next != null)
            {
                if (room.next.Queued) Reply(p, RoomNotice.LoadQueued);
                return true;
            }
            Reply(p, RoomNotice.RestartFailed);
            return false;
        }

        void Loaded(PlayerID p, SceneID scene, bool server)
        {
            if (!server || !membership.TryGetValue(p, out var r))
                return;
            r.live.Confirm(scene, p);
            r.next?.Confirm(scene, p);
        }
        void Disconnected(PlayerID p, bool server)
        {
            if (!server)
                return;
            directory.Remove(p);
            if (membership.TryGetValue(p, out var room))
                Leave(p, room, true);
        }
        void Leave(PlayerID p, Room r, bool disconnected)
        {
            int slot = r.seats.Find(p);
            r.seats.Remove(slot);
            membership.Remove(p);
            r.live.Leave(net, p, disconnected);
            r.next?.Leave(net, p, disconnected);
            if (!disconnected)
            {
                Reply(p);
                directory.Browse(p);
            }
            if (r.Count > 0)
            {
                if (r.creator == p)
                    r.creator = r.seats.FirstPlayer();
                bool reset;
                try { reset = r.next != null || (r.live.Round != null && r.live.Game.ReturnToWaitingOnLeave(slot)); }
                catch (Exception error) { FaultRoom(r, error); return; }
                if (reset)
                {
                    r.seats.ResetReady();
                    r.live.Round?.Dispose();
                    r.waiting = true;
                }
            }
            RoomChanged(r);
        }
        void Reply(PlayerID p, string notice = null, bool readyReply = false)
        {
            membership.TryGetValue(p, out var r);
            int slot = r == null ? -1 : r.seats.Find(p);
            net.Send(p, new RoomMembership { readyReply = readyReply, notice = notice, room = r?.number ?? 0,
                                         players = r?.Count ?? 0, stage = r?.Stage ?? RoomStage.Waiting,
                                         status = r?.Status, capacity = r?.seats.Capacity ?? 0,
                                         generation = r?.generation ?? 0, game = r?.game.id ?? 0,
                                         slot = slot, selfReady = slot >= 0 && r.seats.IsReady(slot),
                                         canRestart = DevelopmentRoom && r != null && r.creator == p,
                                         scene = r == null || r.waiting ? (ushort)0 : (ushort)r.live.scene.id.value });
        }
        void RoomChanged(Room r)
        {
            directory.Changed();
            r.announced = r.Stage;
            r.announcedStatus = r.Status;
            for (int i = 0; i < r.seats.Capacity; i++)
                if (r.seats[i] is PlayerID player) Reply(player);
        }

        void Prepare(ArenaSceneLoad world, Room room)
        {
            if (world.Game != null || !world.TryBind(net, room.game))
                return;
            for (int i = 0; i < room.seats.Capacity; i++)
                if (room.seats[i] is PlayerID player) world.Invite(net, player);
        }
        void FaultRoom(Room room, Exception error)
        {
            Debug.LogError($"Arena room fault room={room.number} generation={room.generation}: {error}");
            CloseFailedRoom(room, RoomNotice.RoomFault);
        }

        void CloseFailedRoom(Room r, string notice = RoomNotice.InitialLoadTimeout)
        {
            for (int slot = 0; slot < r.seats.Capacity; slot++)
            {
                var seat = r.seats[slot];
                if (seat == null)
                    continue;
                r.seats.Remove(slot);
                membership.Remove(seat.Value);
                Reply(seat.Value, notice);
                directory.Browse(seat.Value);
            }
            directory.Changed();
            retired.Add(r.number);
            Debug.Log($"Arena closed room={r.number} generation={r.generation} reason={notice}");
        }
        void Switch(Room r)
        {
            var next = r.next;
            if (next.Expired(Time.realtimeSinceStartupAsDouble))
            {
                CancelSwitch(r, next.Failed ? RoomNotice.RestartFailed : RoomNotice.LoadTimeout);
                return;
            }
            try { Prepare(next, r); }
            catch (Exception error)
            {
                Debug.LogError($"Arena staged load failed room={r.number} generation={next.generation}: {error}");
                CancelSwitch(r, RoomNotice.RestartFailed);
                return;
            }
            if (!next.Ready)
                return;
            RoomTiming.SceneEvent?.Invoke(r.number, r.generation + 1, r.game.id, "SwitchReady", next.AgeSeconds);
            scenes.Retire(r.live);
            r.live = next;
            r.next = null;
            r.generation++;
            r.waiting = false;
            Debug.Log($"Arena restart room={r.number} generation={r.generation}");
            RoomChanged(r);
        }
        void CancelSwitch(Room room, string notice)
        {
            if (room.waiting)
            {
                CloseFailedRoom(room);
                return;
            }
            scenes.Retire(room.next);
            room.next = null;
            for (int i = 0; i < room.seats.Capacity; i++)
                if (room.seats[i] is PlayerID player) Reply(player, notice);
        }
        void Tick(bool server)
        {
            if (!server)
                return;
#if UNITY_EDITOR || ARENA_DEV
            PollFailureCapture();
#endif
            foreach (var r in rooms.Values)
            {
                long started = RoomTiming.Start();
                try { AdvanceRoom(r); }
                catch (Exception error) { FaultRoom(r, error); }
                finally { RoomTiming.End(r.number, r.generation, r.game.id, "RoomLifecycle", started); }
            }
            FinishTick();
        }

        void AdvanceRoom(Room r)
        {
            if (r.live.Round?.Failure is Exception error && r.Count > 0)
            {
                FaultRoom(r, error);
                return;
            }
            if (r.Count == 0)
            {
                retired.Add(r.number);
                return;
            }
            if (r.waiting && r.next == null)
            {
                r.next = scenes.Load(r.game, r.number, r.generation + 1);
                if (r.next == null)
                {
                    CloseFailedRoom(r);
                    return;
                }
            }
            if (r.next != null)
                Switch(r);
            if (r.waiting)
                return;
            if (r.live.Expired(Time.realtimeSinceStartupAsDouble))
            {
                CloseFailedRoom(r);
                return;
            }
            Prepare(r.live, r);
            if (r.live.Ready && r.live.Round == null && r.seats.CanStart(r.game.minimum))
                r.live.Begin(new RoundContext(net, commands, r.seats, r.number, r.generation));
            r.live.Round?.Tick(Time.realtimeSinceStartupAsDouble);
            if (r.Stage == RoomStage.Running) r.runningStatus = r.live.Game.Status;
            if (r.announced != r.Stage || r.announcedStatus != r.Status)
            {
                RoomChanged(r);
                Debug.Log($"Arena phase room={r.number} generation={r.generation} phase={r.Status}");
            }
        }

        void FinishTick()
        {
            foreach (int id in retired)
            {
                var r = rooms[id];
                scenes.Retire(r.live);
                if (r.next != null)
                    scenes.Retire(r.next);
                rooms.Remove(id);
            }
            retired.Clear();
            directory.Flush(net);
            scenes.Flush();
            if (++measuredTicks == 150)
            {
                Debug.Log($"Arena rooms={rooms.Count} tick={net.tickModule.localTick}");
                measuredTicks = 0;
            }
        }
    }
}
