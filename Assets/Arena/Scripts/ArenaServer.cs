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
            public bool ready, loaded, staged;
        }
        sealed class World
        {
            public SceneID scene;
            public ArenaMap map;
            public bool invited;
            public double deadline;
        }
        sealed class Room
        {
            public int number, generation = 1;
            public PlayerID creator;
            public ArenaMode mode;
            public World live, next;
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
        readonly List<World> unloading = new List<World>();
        public int RoomCount => rooms.Count;
#if UNITY_EDITOR || ARENA_DEV
        const bool DevelopmentRoom = true;
#else
        static readonly bool DevelopmentRoom = false;
#endif
        void Awake()
        {
            net = GetComponent<NetworkManager>();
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
        World Load(ArenaMode mode)
        {
            var name = mode == ArenaMode.Coop ? "CoopMap" : MapName;
            var op = net.sceneModule.LoadSceneAsync(
                name, new PurrSceneSettings { isPublic = false, mode = LoadSceneMode.Additive,
                                              physicsMode = LocalPhysicsMode.Physics3D });
            return op == null ? null
                              : new World { scene = net.sceneModule.lastSceneId,
                                            deadline = Time.realtimeSinceStartupAsDouble + 30 };
        }
        void Request(PlayerID p, RoomRequest msg, bool server)
        {
            membership.TryGetValue(p, out var room);
            switch (msg.action)
            {
            case RoomAction.List:
                Reply(p);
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
            if (room.live.invited && !room.waiting)
                net.scenePlayersModule.AddPlayerToScene(p, room.live.scene);
            if (room.next?.invited == true)
                net.scenePlayersModule.AddPlayerToScene(p, room.next.scene);
            RefreshLobby();
        }
        static int Slot(Room room, PlayerID p) => room.seats[0] != null && room.seats[0].player == p ? 0 : 1;
        void Loaded(PlayerID p, SceneID scene, bool server)
        {
            if (!server || !membership.TryGetValue(p, out var r))
                return;
            var seat = r.seats[Slot(r, p)];
            if (scene.Equals(r.live.scene))
                seat.loaded = true;
            if (r.next != null && scene.Equals(r.next.scene))
                seat.staged = true;
        }
        void Disconnected(PlayerID p, bool server)
        {
            if (server && membership.TryGetValue(p, out var room))
                Leave(p, room, true);
        }
        void Leave(PlayerID p, Room r, bool disconnected)
        {
            int slot = Slot(r, p);
            r.seats[slot] = null;
            membership.Remove(p);
            if (!disconnected)
            {
                if (r.live.invited)
                    net.scenePlayersModule.RemovePlayerFromScene(p, r.live.scene);
                if (r.next?.invited == true)
                    net.scenePlayersModule.RemovePlayerFromScene(p, r.next.scene);
                Reply(p);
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
                    r.next ??= Load(r.mode);
                }
                else if (r.phase == Phase.Playing || r.phase == Phase.Countdown)
                    r.live.map.match.Forfeit(1 - slot);
            }
            RefreshLobby();
        }
        void Reply(PlayerID p, string notice = null)
        {
            membership.TryGetValue(p, out var r);
            var list =
                rooms.Values.Where(x => x.Count > 0)
                    .Select(x => new RoomListing { room = x.number, players = x.Count, phase = x.phase, mode = x.mode })
                    .ToArray();
            net.Send(p, new LobbyReply { list = list, notice = notice, room = r?.number ?? 0,
                                         generation = r?.generation ?? 0, mode = r?.mode ?? ArenaMode.Duel,
                                         slot = r == null ? -1 : Slot(r, p),
                                         canRestart = DevelopmentRoom && r != null && r.creator == p,
                                         scene = r == null || r.waiting ? (ushort)0 : (ushort)r.live.scene.id.value });
        }
        void RefreshLobby()
        {
            foreach (var p in net.players)
                Reply(p);
        }

        bool Prepare(World world, Room room)
        {
            if (world.invited)
                return true;
            if (!net.sceneModule.TryGetSceneState(world.scene, out var ss) || !ss.scene.isLoaded)
                return false;
            world.map = ss.scene.GetRootGameObjects().Select(g => g.GetComponent<ArenaMap>()).FirstOrDefault(m => m);
            if (!world.map || !world.map.match || !world.map.match.predictionManager || world.map.motors == null ||
                world.map.motors.Length != 2 || world.map.motors.Any(m => !m || !m.predictionManager))
                return false;
            world.invited = true;
            foreach (var seat in room.seats)
                if (seat != null)
                    net.scenePlayersModule.AddPlayerToScene(seat.player, world.scene);
            return true;
        }
        void Switch(Room r)
        {
            var next = r.next;
            if (Time.realtimeSinceStartupAsDouble > next.deadline)
            {
                unloading.Add(next);
                r.next = null;
                foreach (var seat in r.seats)
                    if (seat != null)
                    {
                        seat.staged = false;
                        Reply(seat.player, RoomNotice.LoadTimeout);
                    }
                return;
            }
            if (!Prepare(next, r) || r.seats.Any(s => s != null && !s.staged))
                return;
            unloading.Add(r.live);
            r.live = next;
            r.next = null;
            r.generation++;
            foreach (var seat in r.seats)
                if (seat != null)
                {
                    seat.loaded = true;
                    seat.staged = false;
                }
            r.waiting = false;
            r.announced = Phase.Waiting;
            Debug.Log($"Arena restart room={r.number} generation={r.generation}");
            RefreshLobby();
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
                    r.next = Load(r.mode);
                if (r.next != null)
                    Switch(r);
                if (r.waiting || !Prepare(r.live, r))
                    continue;
                if (r.phase == Phase.Waiting && r.Count == 2 && r.seats.All(s => s.ready && s.loaded))
                {
                    for (int i = 0; i < 2; i++)
                        r.live.map.motors[i].owner = r.seats[i].player;
                    r.live.map.match.Begin(r.number, r.generation, r.mode);
                }
                if (r.announced != r.phase)
                {
                    r.announced = r.phase;
                    RefreshLobby();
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
