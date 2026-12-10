#if ARENA_SMOKE
using System;
using System.Collections;
using System.IO;
using System.Linq;
using LearnPurrnet.Arena.Tokens;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    public sealed class MixedRoomProbe : MonoBehaviour
    {
        ArenaLobby lobby;
        string folder;
        int id, room;
        bool tasks;
        TokenView Table => lobby.ActiveView as TokenView;
        bool ShooterLive => lobby.Shooter() && lobby.ShooterFrame().phase == Phase.Playing;
        bool Has(string tag) => File.Exists(Path.Combine(folder, tag));
        void Mark(string tag, string value = "ok") => File.WriteAllText(Path.Combine(folder, tag), value);
        void Check(bool ok, string reason)
        {
            if (ok) return;
            Debug.LogError($"QA FAIL mixed client={id} room={room}: {reason}");
            Application.Quit(2);
            throw new InvalidOperationException(reason);
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            var args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "-arena-mixed");
            if (at < 0) return;
            var probe = new GameObject("Mixed rooms QA").AddComponent<MixedRoomProbe>();
            probe.id = int.Parse(args[at + 1]);
            probe.folder = args[at + 2];
            probe.tasks = args.Contains("-arena-tasks");
        }

        IEnumerator Start()
        {
            Application.targetFrameRate = 40;
            lobby = FindFirstObjectByType<ArenaLobby>();
            yield return null;
            lobby.Connect("127.0.0.1");
            yield return new WaitUntil(() => lobby.net.isClient);
            bool shooter = id < 2;
            bool creator = id == 0 || id == 2;
            string key = shooter ? "shooter" : "table";
            ushort game = shooter ? ShooterGame.Duel : TokenTable.GameId;
            if (creator) lobby.Request(RoomAction.Create, 0, game);
            else
            {
                yield return new WaitUntil(() => ArenaSessionProbe.TryReadRoom(Path.Combine(folder, key), out room));
                lobby.Request(RoomAction.Join, room);
            }
            yield return new WaitUntil(() => lobby.Membership.room != 0);
            room = lobby.Membership.room;
            if (creator) Mark(key, room.ToString());
            Check(lobby.Membership.capacity == (shooter ? 2 : 3) && lobby.Membership.game == game, "wrong registration");
            lobby.Request(RoomAction.Ready, room);
            Check(lobby.ReadyPending && !lobby.Membership.selfReady, "missing pending readiness");
            lobby.Request(RoomAction.Ready, room);
            yield return new WaitUntil(() => lobby.Membership.selfReady && !lobby.ReadyPending);
            yield return new WaitUntil(() => shooter ? ShooterLive : Table && Table.Synchronized);
            Check(lobby.Membership.players == lobby.Membership.capacity, "incomplete room");
            Mark("active" + id);
            yield return new WaitUntil(() => Enumerable.Range(0, 5).All(i => Has("active" + i)));
            if (shooter) yield return CheckDuel();
            else yield return CheckTable();
            if(ArenaBenchRun.Has("-arena-ack"))
            {
                Mark("measured"+id);
                yield return new WaitUntil(()=>Has("done"));
                FindFirstObjectByType<ArenaInputLatency>()?.Save();
            }
            Mark("finished" + id);
            yield return new WaitUntil(() => Enumerable.Range(0, 5).All(i => Has("finished" + i)));
            if (tasks)
            {
                Mark("passed" + id);
                yield return new WaitUntil(() => Has("server-stop-ok"));
            }
            else
            {
                if (id == 0)
                {
                    yield return new WaitUntil(() => lobby.ShooterFrame().phase == Phase.Results);
                    Check(lobby.ShooterFrame().winner == 0, "wrong duel forfeit winner");
                }
                if (id >= 3)
                {
                    yield return new WaitUntil(() => lobby.Membership.generation == 3);
                    Check(!lobby.Membership.selfReady && !lobby.ReadyPending, "server reset retained readiness");
                    lobby.net.SendToServer(new RoomRequest { room = room, generation = 2, action = RoomAction.Ready });
                    yield return new WaitUntil(() => lobby.Membership.readyReply);
                    Check(!lobby.Membership.selfReady, "old ready crossed restart");
                    lobby.Request(RoomAction.Ready, room);
                    yield return new WaitUntil(() => lobby.Membership.selfReady && !lobby.ReadyPending);
                    Mark("ready-again" + id);
                    yield return new WaitUntil(() => Has("ready-again3") && Has("ready-again4"));
                }
                lobby.Request(RoomAction.Leave, room);
                yield return new WaitUntil(() => lobby.Membership.room == 0);
                Check(!lobby.Membership.selfReady && !lobby.ReadyPending && lobby.ActiveView == null, "leave kept player state");
                Mark("passed" + id);
            }
            Application.Quit(0);
        }

        IEnumerator CheckDuel()
        {
            if (id == 1)
            {
                int foreign = int.Parse(File.ReadAllText(Path.Combine(folder, "table")));
                lobby.net.SendToServer(new TokenRequest { room = foreign, generation = 1, revision = 0, take = 2 });
            }
            yield return new WaitUntil(() => Has("seven") && (!tasks || Has("scheduled")));
            if (id == 0)
            {
                yield return new WaitForSecondsRealtime(1);
                lobby.Request(RoomAction.Restart, room);
            }
            yield return new WaitUntil(() => lobby.Membership.generation == 2 && ShooterLive);
            Check(lobby.ShooterFrame().first.ammo == 2 && lobby.ShooterFrame().first.score == 0, "dirty duel restart");
            Mark("duel-reset" + id);
            yield return new WaitUntil(() => Has("won-table"));
            int launched = -1;
            bool exploded = false;
            lobby.Shooter().ConfirmedEffect += e =>
            {
                if (e.kind == Cue.Launch && e.slot == 0) launched = e.sequence;
                if (e.kind == Cue.Explosion && launched >= 0 && e.sequence == launched && e.slot == 0) exploded = true;
            };
            Mark("watch-rocket" + id);
            yield return new WaitUntil(() => Has("watch-rocket0") && Has("watch-rocket1"));
            if (id == 0)
                lobby.Shooter().inputOverride = () => new FighterInput { aim = new Vector2(.96f, .28f), gun = Gun.Launcher,
                    fire = lobby.Shooter().map.match.currentState.first.ammo == 2 };
            yield return new WaitUntil(() => launched >= 0);
            Mark("rocket" + id);
            yield return new WaitUntil(() => Has("table-reset") && exploded);
            Check(ShooterLive && lobby.Membership.generation == 2 && lobby.ShooterFrame().first.ammo == 1 &&
                  lobby.ShooterFrame().first.score == 0 && lobby.ShooterFrame().second.score == 0, "table restart mutated duel");
        }

        IEnumerator CheckTable()
        {
            int slot = lobby.Membership.slot;
            Check(Resources.FindObjectsOfTypeAll<ArenaFighterView>().Length == 0 && !FindFirstObjectByType<ArenaPlay>() &&
                  !FindFirstObjectByType<ArenaPredictedMatch>() &&
                  !FindFirstObjectByType<PurrNet.Prediction.PredictionManager>(), "shooter loaded in table");
            Table.Take(slot == 0 ? 3 : 2);
            yield return new WaitForSecondsRealtime(.4f);
            Check(Table.State.remaining == 9 && Table.State.turn == 0, "invalid move accepted");
            Mark("rejected" + id);
            yield return new WaitUntil(() => Enumerable.Range(2, 3).All(i => Has("rejected" + i)));
            var latency = FindFirstObjectByType<ArenaInputLatency>();
            long issued = System.Diagnostics.Stopwatch.GetTimestamp();
            if (slot == 0) { Table.Take(2); Table.Take(2); }
            yield return new WaitUntil(() => Table.State.revision == 1);
            Check(Table.State.remaining == 7 && Table.State.turn == 1, "duplicate move");
            if (slot == 0) { latency?.ConfirmTurn(1, issued); Mark("seven"); }
            yield return new WaitUntil(() => Has("duel-reset0") && Has("duel-reset1") && (!tasks || Has("tasks-ok")));
            Check(lobby.Membership.generation == 1 && Table.State.remaining == 7 && Table.State.turn == 1,
                  "duel restart mutated table");
            Mark("stable" + id);
            yield return new WaitUntil(() => Enumerable.Range(2, 3).All(i => Has("stable" + i)));
            while (Table.State.winner < 0)
            {
                int revision = Table.State.revision;
                bool acting = slot == Table.State.turn;
                issued = System.Diagnostics.Stopwatch.GetTimestamp();
                if (acting) Table.Take(Math.Min(2, Table.State.remaining));
                yield return new WaitUntil(() => Table.State.revision > revision);
                if (acting) latency?.ConfirmTurn(revision + 1, issued);
            }
            Check(Table.State.remaining == 0 && Table.State.winner == 1 && Table.State.revision == 5, "wrong winner");
            Mark("won" + id);
            yield return new WaitUntil(() => Enumerable.Range(2, 3).All(i => Has("won" + i)));
            if (slot == 0)
            {
                Mark("won-table");
                yield return new WaitUntil(() => Has("rocket0") && Has("rocket1"));
                lobby.Request(RoomAction.Restart, room);
            }
            yield return new WaitUntil(() => lobby.Membership.generation == 2 && Table && Table.Synchronized);
            lobby.net.SendToServer(new TokenRequest { room = room, generation = 1, revision = 0, take = 2 });
            yield return new WaitForSecondsRealtime(.3f);
            Check(Table.State.generation == 2 && Table.State.remaining == 9 && Table.State.turn == 0 &&
                  Table.State.revision == 0 && Table.State.winner == -1, "stale move or dirty reset");
            if (slot == 0) Mark("table-reset");
        }
    }
}
#endif
