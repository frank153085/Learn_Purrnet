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
            public bool ready, loaded;
        }
        sealed class Room
        {
            public int number;
            public SceneID scene;
            public ArenaMap map;
            public Phase announced;
            public Phase phase => map ? map.match.currentState.phase : Phase.Waiting;
            public readonly Seat[] seats = new Seat[2];
            public int Count => (seats[0] != null ? 1 : 0) + (seats[1] != null ? 1 : 0);
        }
        NetworkManager net;
        int nextRoom = 1000;
        readonly Dictionary<int, Room> rooms = new Dictionary<int, Room>();
        readonly Dictionary<PlayerID, Room> membership = new Dictionary<PlayerID, Room>();
        readonly List<int> retired = new List<int>();
        int measuredTicks;
        public int RoomCount => rooms.Count;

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
        void Request(PlayerID player, RoomRequest msg, bool server)
        {
            membership.TryGetValue(player, out var room);
            if (msg.action == RoomAction.List)
            {
                Reply(player);
                return;
            }
            if (msg.action == RoomAction.Leave)
            {
                if (room != null)
                    Leave(player, room, false);
                return;
            }
            if (msg.action == RoomAction.Ready)
            {
                if (room != null && msg.room == room.number && room.phase == Phase.Waiting)
                    room.seats[Slot(room, player)].ready = true;
                return;
            }
            if (room != null)
            {
                Reply(player, "请先离开当前房间");
                return;
            }
            if (msg.action == RoomAction.Create)
            {
                var op = net.sceneModule.LoadSceneAsync(
                    MapName, new PurrSceneSettings { isPublic = false, mode = LoadSceneMode.Additive,
                                                     physicsMode = LocalPhysicsMode.Physics3D });
                if (op == null)
                {
                    Reply(player, "地图加载失败");
                    return;
                }
                room = new Room { number = ++nextRoom, scene = net.sceneModule.lastSceneId };
                rooms.Add(room.number, room);
            }
            else if (msg.action != RoomAction.Join || !rooms.TryGetValue(msg.room, out room) ||
                     room.phase != Phase.Waiting || room.Count != 1)
            {
                Reply(player, "该房间不可加入");
                return;
            }
            int slot = room.seats[0] == null ? 0 : 1;
            room.seats[slot] = new Seat { player = player };
            membership.Add(player, room);
            if (room.map)
                net.scenePlayersModule.AddPlayerToScene(player, room.scene);
            RefreshLobby();
        }
        static int Slot(Room room, PlayerID p) => room.seats[0] != null && room.seats[0].player == p ? 0 : 1;
        void Loaded(PlayerID p, SceneID scene, bool server)
        {
            if (server && membership.TryGetValue(p, out var room) && room.scene.Equals(scene))
                room.seats[Slot(room, p)].loaded = true;
        }
        void Disconnected(PlayerID p, bool server)
        {
            if (server && membership.TryGetValue(p, out var room))
                Leave(p, room, true);
        }
        void Leave(PlayerID p, Room room, bool disconnected)
        {
            int slot = Slot(room, p);
            room.seats[slot] = null;
            membership.Remove(p);
            if (room.map && !disconnected)
                net.scenePlayersModule.RemovePlayerFromScene(p, room.scene);
            if (room.phase == Phase.Playing || room.phase == Phase.Countdown)
            {
                room.map.match.Forfeit(1 - slot);
            }
            if (!disconnected)
                Reply(p);
            RefreshLobby();
        }
        void Reply(PlayerID p, string notice = null)
        {
            membership.TryGetValue(p, out var room);
            var list = rooms.Values.Where(r => r.Count > 0)
                           .Select(r => new RoomListing { room = r.number, players = r.Count, phase = r.phase })
                           .ToArray();
            net.Send(p, new LobbyReply { list = list, notice = notice, room = room?.number ?? 0,
                                         slot = room == null ? -1 : Slot(room, p),
                                         scene = room == null ? (ushort)0 : (ushort)room.scene.id.value });
        }
        void RefreshLobby()
        {
            foreach (var p in net.players)
                Reply(p);
        }
        void Tick(bool server)
        {
            if (!server)
                return;
            foreach (var r in rooms.Values)
            {
                if (!net.sceneModule.TryGetSceneState(r.scene, out var ss))
                    continue;
                if (r.Count == 0)
                {
                    retired.Add(r.number);
                    continue;
                }
                if (!r.map)
                {
                    var map = ss.scene.GetRootGameObjects().Select(g => g.GetComponent<ArenaMap>()).FirstOrDefault(m => m);
                    if (!map || !map.match.predictionManager || map.motors.Any(m => !m.predictionManager))
                        continue;
                    r.map = map;
                    foreach (var light in map.GetComponentsInChildren<Light>())
                        light.enabled = false;
                    foreach (var visual in map.GetComponentsInChildren<Renderer>())
                        visual.enabled = false;
                    foreach (var seat in r.seats)
                        if (seat != null)
                            net.scenePlayersModule.AddPlayerToScene(seat.player, r.scene);
                }
                if (r.phase == Phase.Waiting && r.Count == 2 && r.seats.All(s => s.ready && s.loaded))
                {
                    for (int slot = 0; slot < r.seats.Length; slot++)
                        r.map.motors[slot].owner = r.seats[slot].player;
                    r.map.match.Begin(r.number);
                }
                if (r.announced != r.phase)
                {
                    r.announced = r.phase;
                    RefreshLobby();
                }
            }
            foreach (int id in retired)
            {
                net.sceneModule.UnloadSceneAsync(rooms[id].scene);
                rooms.Remove(id);
            }
            retired.Clear();
            if (++measuredTicks == 150)
            {
                int rockets = rooms.Values.Where(r => r.map).Sum(r => r.map.match.currentState.rockets.Count);
                Debug.Log($"Arena rooms={rooms.Count} rockets={rockets} tick={net.tickModule.localTick}");
                measuredTicks = 0;
            }
        }
    }
}
