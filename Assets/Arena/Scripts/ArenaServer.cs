using System;
using System.Collections.Generic;
using System.Linq;
using PurrNet;
using PurrNet.Modules;
using PurrNet.Transports;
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
            public int lastSeen;
            public readonly Queue<FighterInput> inputs = new Queue<FighterInput>();
        }
        sealed class Room
        {
            public int number, winner = -1;
            public SceneID scene;
            public ArenaBattle battle;
            public ArenaMap map;
            public Phase phase;
            public float clock;
            public readonly Seat[] seats = new Seat[2];
            public int Count => (seats[0] != null ? 1 : 0) + (seats[1] != null ? 1 : 0);
        }
        NetworkManager net;
        int nextRoom = 1000;
        readonly Dictionary<int, Room> rooms = new Dictionary<int, Room>();
        readonly Dictionary<PlayerID, Room> membership = new Dictionary<PlayerID, Room>();
        readonly List<int> retired = new List<int>();
        long tickCosts, worstCost;
        int measuredTicks;
        public int RoomCount => rooms.Count;

        void Awake()
        {
            net = GetComponent<NetworkManager>();
            net.Subscribe<RoomRequest>(Request, true);
            net.Subscribe<FighterInput>(Command, true);
            net.onPlayerLoadedScene += Loaded;
            net.onPlayerLeft += Disconnected;
            net.onTick += Tick;
        }
        void OnDestroy()
        {
            net.Unsubscribe<RoomRequest>(Request, true);
            net.Unsubscribe<FighterInput>(Command, true);
            net.onPlayerLoadedScene -= Loaded;
            net.onPlayerLeft -= Disconnected;
            net.onTick -= Tick;
            foreach (var room in rooms.Values)
                room.battle?.Dispose();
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
            if (room.battle != null)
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
            if (room.battle != null && !disconnected)
                net.scenePlayersModule.RemovePlayerFromScene(p, room.scene);
            if (room.phase == Phase.Playing || room.phase == Phase.Countdown)
            {
                room.phase = Phase.Results;
                room.winner = 1 - slot;
                room.clock = 0;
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
        void Command(PlayerID p, FighterInput input, bool server)
        {
            if (!membership.TryGetValue(p, out var room) || room.number != input.room ||
                room.phase != Phase.Playing)
                return;
            var seat = room.seats[Slot(room, p)];
            if (input.sequence <= seat.lastSeen || input.sequence - seat.lastSeen > 240 ||
                seat.inputs.Count >= 15 || !Finite(input.move) || !Finite(input.aim.x) || !Finite(input.aim.y) ||
                input.aim.sqrMagnitude < .5f || input.aim.sqrMagnitude > 1.6f ||
                double.IsInfinity(input.shotTick) || double.IsNaN(input.shotTick) || (byte)input.gun > 1)
                return;
            seat.lastSeen = input.sequence;
            input.aim.Normalize();
            seat.inputs.Enqueue(input);
        }
        static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        static FighterInput Next(Room room, int slot)
        {
            var seat = room.seats[slot];
            var s = room.battle.Get(slot);
            return seat != null && seat.inputs.Count > 0
                       ? seat.inputs.Dequeue()
                       : new FighterInput { aim = s.aim, gun = s.gun, sequence = s.ack };
        }
        void Tick(bool server)
        {
            if (!server)
                return;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            int tick = (int)net.tickModule.localTick;
            foreach (var r in rooms.Values)
            {
                if (!net.sceneModule.TryGetSceneState(r.scene, out var ss))
                    continue;
                if (r.Count == 0)
                {
                    retired.Add(r.number);
                    continue;
                }
                if (r.battle == null)
                {
                    r.map = ss.scene.GetRootGameObjects().Select(g => g.GetComponent<ArenaMap>()).First(m => m);
                    var factory = net.GetModule<ColliderRollbackFactory>(true);
                    if (!factory.TryGetModule(r.scene, out var rollback))
                        continue;
                    r.map.effects.enabled = false;
                    foreach (var light in r.map.GetComponentsInChildren<Light>())
                        light.enabled = false;
                    foreach (var visual in r.map.GetComponentsInChildren<Renderer>())
                        visual.enabled = false;
                    r.battle = new ArenaBattle(r.map, false, rollback);
                    r.battle.OnCue += cue =>
                    {
                        cue.room = r.number;
                        foreach (var seat in r.seats)
                            if (seat != null)
                                net.Send(seat.player, cue);
                    };
                    foreach (var seat in r.seats)
                        if (seat != null)
                            net.scenePlayersModule.AddPlayerToScene(seat.player, r.scene);
                }
                if (r.phase == Phase.Waiting && r.Count == 2 && r.seats.All(s => s.ready && s.loaded))
                {
                    r.phase = Phase.Countdown;
                    r.clock = 3;
                    RefreshLobby();
                }
                else if (r.phase == Phase.Countdown)
                {
                    r.clock -= ArenaRules.Step;
                    if (r.clock <= 0)
                    {
                        r.phase = Phase.Playing;
                        r.clock = r.map.rules.roundSeconds;
                        RefreshLobby();
                    }
                }
                else if (r.phase == Phase.Playing)
                {
                    r.battle.Step(Next(r, 0), Next(r, 1), tick);
                    r.clock -= ArenaRules.Step;
                    int a = r.battle.Get(0).score, b = r.battle.Get(1).score;
                    if (r.map.rules.IsFinished(r.clock, a, b, out int winner))
                    {
                        r.phase = Phase.Results;
                        r.clock = 0;
                        r.winner = winner;
                        RefreshLobby();
                    }
                }
                if ((tick & 1) == 0)
                {
                    var frame = r.battle.Frame(r.number, r.phase, r.clock, r.winner);
                    frame.tick = tick;
                    foreach (var seat in r.seats)
                        if (seat != null && seat.loaded)
                            net.Send(seat.player, frame, Channel.UnreliableSequenced);
                }
            }
            foreach (int id in retired)
            {
                var room = rooms[id];
                room.battle?.Dispose();
                net.sceneModule.UnloadSceneAsync(room.scene);
                rooms.Remove(id);
            }
            retired.Clear();
            long elapsed = System.Diagnostics.Stopwatch.GetTimestamp() - start;
            tickCosts += elapsed;
            worstCost = Math.Max(worstCost, elapsed);
            if (++measuredTicks == 150)
            {
                double ms = 1000d / System.Diagnostics.Stopwatch.Frequency;
                int rockets = rooms.Values.Sum(r => r.battle?.ActiveMissiles ?? 0);
                Debug.Log(
                    $"Arena rooms={rooms.Count} rockets={rockets} tickAvgMs={tickCosts*ms/measuredTicks:F3} tickMaxMs={worstCost*ms:F3}");
                measuredTicks = 0;
                tickCosts = 0;
                worstCost = 0;
            }
        }
    }
}
