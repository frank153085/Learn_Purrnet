#if ARENA_SMOKE
using System;
using System.Collections;
using System.IO;
using System.Linq;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Tests
{
    public sealed partial class RoomLimitsProbe : MonoBehaviour
    {
        ArenaLobby lobby;
        string folder;
        int id;
        bool server;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            string path = ArenaBenchRun.Get("-arena-limits-dir");
            if (path == null) return;
            var probe = new GameObject("Room limits QA").AddComponent<RoomLimitsProbe>();
            probe.folder = path;
            probe.server = ArenaBenchRun.Has("-arena-server");
            probe.id = ArenaBenchRun.Number("-arena-limits-seat", -1);
        }
        bool Has(string tag) => File.Exists(Path.Combine(folder, tag));
        void Mark(string tag, string value = "ok")
        {
            string path = Path.Combine(folder, tag);
            File.WriteAllText(path + ".tmp", value);
            File.Move(path + ".tmp", path);
        }
        int Room(string tag) => int.Parse(File.ReadAllText(Path.Combine(folder, tag)));
        void OnEnable() => Application.logMessageReceived += OnLog;
        void OnDisable() => Application.logMessageReceived -= OnLog;
        void OnLog(string message, string stack, LogType type)
        {
            if (type != LogType.Exception) return;
            File.WriteAllText(Path.Combine(folder, server ? "server-error" : "client-error" + id), message + Environment.NewLine + stack);
            Application.Quit(2);
        }
        IEnumerator Start()
        {
            lobby = FindFirstObjectByType<ArenaLobby>();
            yield return null;
            if (server) { yield return CheckServer(); yield break; }
            if (id == 5)
            {
                yield return new WaitUntil(() => Enumerable.Range(0, 5).All(i => Has("connected" + i)));
                bool refused = false;
                lobby.transport.onDisconnected += (_, reason, asServer) => refused |= !asServer && reason == DisconnectReason.ServerRequest;
                lobby.Connect("127.0.0.1");
                yield return new WaitUntil(() => refused);
                Mark("connection-full");
            }
            else
            {
                lobby.Connect("127.0.0.1");
                yield return new WaitUntil(() => lobby.net.isClient);
                Mark("connected" + id);
                if (id < 4) yield return Fighter();
                else yield return LobbyVisitor();
            }
            yield return new WaitUntil(() => Has("limits-clean"));
            Mark("passed" + id);
        }

        IEnumerator Fighter()
        {
            string key = "duel" + (id % 2);
            if (id <= 2)
            {
                if (id == 2) yield return new WaitUntil(() => Has("duel0") && Has("duel1"));
                lobby.Request(RoomAction.Create, 0, ShooterGame.Duel);
                yield return new WaitUntil(() => lobby.Membership.room != 0);
                Mark(id == 2 ? "temporary" : key, lobby.Membership.room.ToString());
            }
            if (id == 3)
            {
                yield return new WaitUntil(() => Has("temporary"));
                lobby.Request(RoomAction.Create, 0, ShooterGame.Duel);
                yield return new WaitUntil(() => lobby.Membership.notice == RoomNotice.RoomsFull);
                Mark("rooms-full");
            }
            if (id == 2)
            {
                yield return new WaitUntil(() => Has("rooms-full"));
                lobby.Request(RoomAction.Leave, lobby.Membership.room);
                yield return new WaitUntil(() => lobby.Membership.room == 0);
                Mark("vacated");
            }
            if (id >= 2)
            {
                yield return new WaitUntil(() => Has("vacated"));
                lobby.Request(RoomAction.Join, Room(key));
                yield return new WaitUntil(() => lobby.Membership.room == Room(key));
            }
            lobby.Request(RoomAction.Ready, Room(key));
            yield return new WaitUntil(() => lobby.Shooter() && lobby.ShooterFrame().phase == Phase.Playing);
            Mark("playing" + id);
            if (id % 2 == 0)
            {
                yield return new WaitUntil(() => lobby.ShooterFrame().phase == Phase.Results);
                var result = lobby.ShooterFrame();
                if (result.winner != -1 || result.first.health != 0 || result.second.health != 0 ||
                    result.first.score != lobby.Shooter().map.rules.winningScore || result.second.score != result.first.score)
                    throw new InvalidOperationException("Client did not confirm the mutual kill and tie score");
                Mark("trade-view" + id);
            }
            yield return new WaitUntil(() => lobby.Membership.generation == 2 && lobby.Shooter() && lobby.ShooterFrame().phase == Phase.Playing);
            Mark("restarted" + id);
            if (id == 0)
            {
                yield return new WaitUntil(() => Has("fault-bound"));
                lobby.net.SendToServer(new FaultCommand { room = lobby.Membership.room, generation = 2 });
            }
            if (id % 2 == 0)
            {
                yield return new WaitUntil(() => lobby.Membership.room == 0 && lobby.Membership.notice == RoomNotice.RoomFault);
                Mark("returned" + id);
                if (id == 0)
                {
                    yield return new WaitUntil(() => Has("held-load"));
                    lobby.Request(RoomAction.Create, 0, ShooterGame.Duel);
                    yield return new WaitUntil(() => lobby.Membership.notice == RoomNotice.LoadQueued);
                    if (lobby.Membership.scene != 0) throw new InvalidOperationException("Queued room received a scene");
                    int cancelledRoom = lobby.Membership.room;
                    lobby.Request(RoomAction.Leave, cancelledRoom);
                    yield return new WaitUntil(() => lobby.Membership.room == 0);
                    Mark("cancelled-load", cancelledRoom.ToString());
                }
                yield break;
            }
            yield return new WaitUntil(() => Has("fault-clean"));
            if (id == 1)
                lobby.Shooter().inputOverride = () => new FighterInput { aim = Vector2.up, gun = Gun.Launcher, fire = lobby.ShooterFrame().first.ammo == 2 };
            yield return new WaitUntil(() => lobby.ShooterFrame().first.ammo < 2 && lobby.ShooterFrame().generation == 2);
            Mark("continued" + id);
            yield return new WaitUntil(() => Has("continued1") && Has("continued3"));
            lobby.Request(RoomAction.Leave, lobby.Membership.room);
        }

        IEnumerator LobbyVisitor()
        {
            yield return new WaitUntil(() => Enumerable.Range(0, 4).All(i => Has("playing" + i)));
            lobby.Request(RoomAction.Create, 0, ShooterGame.Duel);
            yield return new WaitUntil(() => lobby.Membership.room == 0 && lobby.Membership.notice == RoomNotice.PlaySeatsFull);
            Mark("seats-full");
            yield return new WaitUntil(() => Has("returned0") && Has("returned2") && Has("fault-clean"));
            var hold = new ArenaLobbyProbe.DelayedActivation();
            SceneManagerAPI.overrideAPI = hold;
            lobby.Request(RoomAction.Create, 0, ShooterGame.Duel);
            yield return new WaitUntil(() => lobby.Membership.room != 0 && hold.operation != null);
            Mark("held-load");
            yield return new WaitUntil(() => Has("cancelled-load"));
            hold.operation.allowSceneActivation = true;
            yield return new WaitUntil(() => hold.operation.isDone);
            SceneManagerAPI.overrideAPI = null;
            lobby.Request(RoomAction.Leave, lobby.Membership.room);
            yield return new WaitUntil(() => lobby.Membership.room == 0);
            Mark("slot-reused");
        }
    }
}
#endif
