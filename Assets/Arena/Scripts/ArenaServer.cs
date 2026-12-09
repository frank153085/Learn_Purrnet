using System;
using System.Collections.Generic;
using System.Linq;
using PurrNet;
using PurrNet.Modules;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    [RequireComponent(typeof(NetworkManager))]
    public sealed class ArenaServer : MonoBehaviour
    {
        public const string MapName = "DuelMap";
        sealed class Seat
        {
            public PlayerID player;
            public bool ready;
        }
        sealed class Room
        {
            public int number, generation = 1;
            public PlayerID creator;
            public ArenaMode mode;
            public ArenaSceneLoad live, next;
            public Phase announced;
            public bool waiting;
            public Phase phase => waiting || !live.map ? Phase.Waiting : live.map.match.currentState.phase;
            public readonly Seat[] seats = new Seat[2];
            public int Count => (seats[0] != null ? 1 : 0) + (seats[1] != null ? 1 : 0);
        }
        NetworkManager net;
        int nextRoom = 1000, measuredTicks;
        readonly Dictionary<int, Room> rooms = new Dictionary<int, Room>();
        readonly Dictionary<PlayerID, Room> membership = new Dictionary<PlayerID, Room>();
        readonly List<int> retired = new List<int>();
        readonly List<ArenaSceneLoad> unloading = new List<ArenaSceneLoad>();
        ArenaLobbyDirectory directory;
        public int RoomCount => rooms.Count;
#if UNITY_EDITOR || ARENA_DEV
        const bool DevelopmentRoom = true;
#else
        static readonly bool DevelopmentRoom = false;
#endif
        void Awake()
        {
            net = GetComponent<NetworkManager>();
            directory = new ArenaLobbyDirectory(() => rooms.Values.Where(r => r.Count > 0)
                .Select(r => new RoomListing { room = r.number, players = r.Count, phase = r.phase, mode = r.mode })
                .ToArray());
            net.Subscribe<RoomRequest>(Request, true);
            net.onPlayerLoadedScene += Loaded;
            net.onPlayerLeft += Disconnected;
            net.onTick += Tick;
        }
        void OnDestroy()
        {
            net.Unsubscribe<RoomRequest>(Request, true);
            net.onPlayerLoadedScene -= Loaded;
            net.onPlayerLeft -= Disconnected;
            net.onTick -= Tick;
        }
        ArenaSceneLoad Load(ArenaMode mode)
        {
            var name = mode == ArenaMode.Coop ? "CoopMap" : MapName;
            var op = net.sceneModule.LoadSceneAsync(
                name, new PurrSceneSettings { isPublic = false, mode = LoadSceneMode.Additive,
                                              physicsMode = LocalPhysicsMode.Physics3D });
            return op == null ? null : new ArenaSceneLoad(net.sceneModule.lastSceneId);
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
                    room.phase == Phase.Waiting)
                    room.seats[Slot(room, p)].ready = true;
                return;
            case RoomAction.Restart:
                if (DevelopmentRoom && room != null && room.creator == p && msg.room == room.number &&
                    msg.generation == room.generation && room.Count == 2 && room.next == null &&
                    room.phase != Phase.Waiting)
                {
                    room.next = Load(room.mode);
                    if (room.next == null)
                        Reply(p, RoomNotice.RestartFailed);
                }
                return;
            }
            if (room != null)
            {
                Reply(p, RoomNotice.AlreadyInRoom);
                return;
            }
            if (msg.action == RoomAction.Create && (msg.mode == ArenaMode.Duel || msg.mode == ArenaMode.Coop))
            {
                var world = Load(msg.mode);
                if (world == null)
                {
                    Reply(p, RoomNotice.MapUnavailable);
                    return;
                }
                room = new Room { number = ++nextRoom, creator = p, mode = msg.mode, live = world };
                rooms.Add(room.number, room);
            }
            else if (msg.action != RoomAction.Join || !rooms.TryGetValue(msg.room, out room) ||
                     room.phase != Phase.Waiting || room.Count != 1)
            {
                Reply(p, RoomNotice.RoomUnavailable);
                return;
            }
            int slot = room.seats[0] == null ? 0 : 1;
            room.seats[slot] = new Seat { player = p };
            membership.Add(p, room);
            directory.Remove(p);
            if (room.live.map && !room.waiting)
                room.live.Invite(net, p);
            if (room.next != null && room.next.map)
                room.next.Invite(net, p);
            RoomChanged(room);
        }
        static int Slot(Room room, PlayerID p) => room.seats[0] != null && room.seats[0].player == p ? 0 : 1;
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
            int slot = Slot(r, p);
            r.seats[slot] = null;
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
                var other = r.seats[1 - slot];
                if (r.creator == p)
                    r.creator = other.player;
                if (r.next != null || (r.mode == ArenaMode.Coop && r.phase != Phase.Waiting))
                {
                    other.ready = false;
                    r.waiting = true;
                }
                else if (r.phase == Phase.Playing || r.phase == Phase.Countdown)
                    r.live.map.match.Forfeit(1 - slot);
            }
            RoomChanged(r);
        }
        void Reply(PlayerID p, string notice = null)
        {
            membership.TryGetValue(p, out var r);
            net.Send(p, new RoomMembership { notice = notice, room = r?.number ?? 0,
                                         players = r?.Count ?? 0, phase = r?.phase ?? Phase.Waiting,
                                         generation = r?.generation ?? 0, mode = r?.mode ?? ArenaMode.Duel,
                                         slot = r == null ? -1 : Slot(r, p),
                                         canRestart = DevelopmentRoom && r != null && r.creator == p,
                                         scene = r == null || r.waiting ? (ushort)0 : (ushort)r.live.scene.id.value });
        }
        void RoomChanged(Room r)
        {
            directory.Changed();
            foreach (var seat in r.seats)
                if (seat != null)
                    Reply(seat.player);
        }

        void Prepare(ArenaSceneLoad world, Room room)
        {
            if (world.map || !world.TryBind(net))
                return;
            foreach (var seat in room.seats)
                if (seat != null)
                    world.Invite(net, seat.player);
        }
        void CloseFailedRoom(Room r)
        {
            for (int slot = 0; slot < r.seats.Length; slot++)
            {
                var seat = r.seats[slot];
                if (seat == null)
                    continue;
                r.seats[slot] = null;
                membership.Remove(seat.player);
                Reply(seat.player, RoomNotice.InitialLoadTimeout);
                directory.Browse(seat.player);
            }
            directory.Changed();
            retired.Add(r.number);
            Debug.Log($"Arena load failed room={r.number} generation={r.generation}");
        }
        void Switch(Room r)
        {
            var next = r.next;
            if (next.Expired(Time.realtimeSinceStartupAsDouble))
            {
                if (r.waiting)
                {
                    CloseFailedRoom(r);
                    return;
                }
                unloading.Add(next);
                r.next = null;
                foreach (var seat in r.seats)
                    if (seat != null)
                        Reply(seat.player, RoomNotice.LoadTimeout);
                return;
            }
            Prepare(next, r);
            if (!next.Ready)
                return;
            unloading.Add(r.live);
            r.live = next;
            r.next = null;
            r.generation++;
            r.waiting = false;
            r.announced = Phase.Waiting;
            Debug.Log($"Arena restart room={r.number} generation={r.generation}");
            RoomChanged(r);
        }
        void Tick(bool server)
        {
            if (!server)
                return;
            foreach (var r in rooms.Values)
            {
                if (r.Count == 0)
                {
                    retired.Add(r.number);
                    continue;
                }
                if (r.waiting && r.next == null)
                {
                    r.next = Load(r.mode);
                    if (r.next == null)
                    {
                        CloseFailedRoom(r);
                        continue;
                    }
                }
                if (r.next != null)
                    Switch(r);
                if (r.waiting)
                    continue;
                if (r.live.Expired(Time.realtimeSinceStartupAsDouble))
                {
                    CloseFailedRoom(r);
                    continue;
                }
                Prepare(r.live, r);
                if (!r.live.Ready)
                    continue;
                if (r.phase == Phase.Waiting && r.Count == 2 && r.seats.All(s => s.ready))
                {
                    for (int i = 0; i < 2; i++)
                        r.live.map.motors[i].owner = r.seats[i].player;
                    r.live.map.match.Begin(r.number, r.generation, r.mode);
                }
                if (r.announced != r.phase)
                {
                    r.announced = r.phase;
                    RoomChanged(r);
                    Debug.Log($"Arena phase room={r.number} generation={r.generation} phase={r.phase}");
                }
            }
            foreach (int id in retired)
            {
                var r = rooms[id];
                unloading.Add(r.live);
                if (r.next != null)
                    unloading.Add(r.next);
                rooms.Remove(id);
            }
            retired.Clear();
            directory.Flush(net);
            for (int i = unloading.Count - 1; i >= 0; i--)
                if (net.sceneModule.TryGetSceneState(unloading[i].scene, out var ss) && ss.scene.isLoaded)
                {
                    net.sceneModule.UnloadSceneAsync(unloading[i].scene);
                    unloading.RemoveAt(i);
                }
            if (++measuredTicks == 150)
            {
                int rockets = rooms.Values.Where(r => r.live.map).Sum(r => r.live.map.match.currentState.rockets.Count);
                Debug.Log($"Arena rooms={rooms.Count} rockets={rockets} tick={net.tickModule.localTick}");
                measuredTicks = 0;
            }
        }
    }
}
