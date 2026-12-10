#if ARENA_SMOKE
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PurrNet;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Tests
{
    public sealed class ArenaLobbyProbe : MonoBehaviour
    {
        // Hold one real client load so that PurrNet cannot acknowledge it until released.
        internal sealed class DelayedActivation : SceneManagerAPI
        {
            public AsyncOperation operation;
            protected override AsyncOperation LoadSceneAsyncByNameOrIndex(string name, int index,
                LoadSceneParameters parameters, bool synchronous)
            {
                var op = base.LoadSceneAsyncByNameOrIndex(name, index, parameters, synchronous);
                if (operation == null && parameters.loadSceneMode == LoadSceneMode.Additive)
                {
                    operation = op;
                    op.allowSceneActivation = false;
                }
                return op;
            }
        }

        ArenaLobby lobby;
        string folder, role;
        int room;
        readonly List<RoomListing[]> received = new List<RoomListing[]>();
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            var args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "-arena-lobby-probe");
            if (at < 0)
                return;
            var probe = new GameObject("Arena lobby QA").AddComponent<ArenaLobbyProbe>();
            probe.role = args[at + 1];
            probe.folder = args[at + 2];
        }
        bool Host => role == "0";
        string FileFor(string key) => Path.Combine(folder, key);
        bool Has(string key) => File.Exists(FileFor(key));
        void Mark(string key) => File.WriteAllText(FileFor(key), "ok");
        static void Require(bool ok, string reason)
        {
            if (ok) return;
            Debug.LogError("QA FAIL " + reason);
            Application.Quit(2);
            throw new InvalidOperationException(reason);
        }
        IEnumerator Start()
        {
            Application.targetFrameRate = 40;
            QualitySettings.vSyncCount = 0;
            lobby = FindFirstObjectByType<ArenaLobby>();
            lobby.net.Subscribe<LobbyDirectorySnapshot>((p, message, server) => received.Add(message.rooms), false);
            yield return null;
            lobby.Connect("127.0.0.1");
            yield return new WaitUntil(() => received.Count != 0);
            if (role == "observe")
                yield return ObserveRestarts();
            else
                yield return FirstLoad();
            Application.Quit(0);
        }
        IEnumerator ObserveRestarts()
        {
            Require(received[0].Length == 0, "initial lobby list was not empty");
            Mark("observer-ready");
            yield return new WaitUntil(() => Has("restarts-done") && Has("passed2") && Has("passed3"));
            int a = int.Parse(File.ReadAllText(FileFor("room0")));
            int b = int.Parse(File.ReadAllText(FileFor("room1")));
            int starts = 0;
            bool playing = false, bothPlaying = false;
            foreach (var list in received)
            {
                var first = list.FirstOrDefault(r => r.room == a);
                var second = list.FirstOrDefault(r => r.room == b);
                foreach (var r in list)
                    Require(r.players >= 1 && r.players <= 2 && (r.stage != RoomStage.Running || r.players == 2),
                            "invalid public population or phase");
                bool now = first.room == a && first.status == nameof(Phase.Playing);
                if (now && !playing) starts++;
                playing = now;
                bothPlaying |= now && second.room == b && second.status == nameof(Phase.Playing);
            }
            Require(bothPlaying && starts == 21, $"observer saw {starts} starts, both playing={bothPlaying}");
            Mark("observer-passed");
        }
        IEnumerator Enter(string stage)
        {
            if (Host)
                lobby.Request(RoomAction.Create, 0, ShooterGame.Duel);
            else
            {
                yield return new WaitUntil(() => ArenaSessionProbe.TryReadRoom(FileFor(stage + "-room"), out room));
                lobby.Request(RoomAction.Join, room);
            }
            yield return new WaitUntil(() => lobby.Membership.room != 0);
            received.Clear();
            room = lobby.Membership.room;
            if (Host)
                File.WriteAllText(FileFor(stage + "-room"), room.ToString());
        }
        IEnumerator Clean(string stage)
        {
            yield return new WaitUntil(() => lobby.Membership.room == 0 && received.Count > 0 &&
                received[received.Count - 1].All(r => r.room != room));
            Mark(stage + "-returned" + role);
            if (Host)
            {
                yield return new WaitUntil(() => Has(stage + "-returned1"));
                Mark(stage + "-check-clean");
            }
            yield return new WaitUntil(() => Has(stage + "-clean"));
        }
        IEnumerator FirstLoad()
        {
            if (Host) Mark("missing-seat");
            yield return Enter("missing");
            yield return new WaitUntil(() => lobby.Membership.players == 2);
            yield return new WaitUntil(() => lobby.Membership.notice == RoomNotice.InitialLoadTimeout);
            yield return Clean("missing");
            var hold = new DelayedActivation();
            if (Host)
                File.Delete(FileFor("missing-seat"));
            else
            {
                yield return new WaitUntil(() => Has("late-join"));
                SceneManagerAPI.overrideAPI = hold;
            }
            yield return Enter("unconfirmed");
            if (Host)
            {
                yield return new WaitForSecondsRealtime(32);
                Require(lobby.Membership.room == room && lobby.Membership.players == 1, "waiting for teammate expired");
                Mark("late-join");
            }
            else
                yield return new WaitUntil(() => hold.operation != null);
            yield return new WaitUntil(() => lobby.Membership.players == 2);
            float joined = Time.realtimeSinceStartup;
            yield return new WaitUntil(() => lobby.Membership.notice == RoomNotice.InitialLoadTimeout);
            Require(Time.realtimeSinceStartup - joined >= 28, "invited player did not get a fresh load deadline");
            yield return Clean("unconfirmed");

            // Rejoin with the old scene still pending; its late completion must not admit the new seat.
            yield return Enter("healthy");
            if (!Host)
            {
                SceneManagerAPI.overrideAPI = null;
                hold.operation.allowSceneActivation = true;
            }
            yield return new WaitUntil(() => lobby.Membership.players == 2);
            yield return new WaitForSecondsRealtime(32);
            Require(lobby.Membership.room == room && !lobby.Shooter(), "waiting for ready expired");
            lobby.Request(RoomAction.Ready, room);
            yield return new WaitUntil(() => lobby.Shooter() && lobby.ShooterFrame().phase == Phase.Playing);
            Mark("healthy-playing" + role);
            yield return new WaitUntil(() => Has("healthy-playing0") && Has("healthy-playing1"));
            lobby.Request(RoomAction.Leave, room);
            yield return Clean("healthy");
            if (Host)
            {
                Mark("missing-seat");
                yield return Enter("leave-loading");
                lobby.Request(RoomAction.Leave, room);
                yield return new WaitUntil(() => lobby.Membership.room == 0);
                Mark("leave-loading-check-clean");
            }
            yield return new WaitUntil(() => Has("leave-loading-clean"));
            Mark("passed" + role);
        }
    }
}
#endif
