#if ARENA_SMOKE
using System;
using System.Collections;
using System.IO;
using System.Linq;
using PurrNet;
using PurrNet.Transports;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    // Compiled only into the acceptance client. All actions use the regular lobby and input protocol.
    public sealed class ArenaSessionProbe : MonoBehaviour
    {
        int id, pair, room, explosions, launches, hitEvents;
        float began, shootTime;
        bool shooting, testingMotion, predictedAmmo, testingAmmo = true;
        string folder;
        ArenaLobby lobby;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-arena-test");
            if (i < 0)
                return;
            var go = new GameObject("Arena acceptance");
            DontDestroyOnLoad(go);
            var probe = go.AddComponent<ArenaSessionProbe>();
            probe.id = int.Parse(args[i + 1]);
            probe.pair = probe.id / 2;
            probe.folder = args[i + 2];
        }
        void Start()
        {
            Application.targetFrameRate = 40;
            QualitySettings.vSyncCount = 0;
            StartCoroutine(Scenario());
        }
        void Mark(string s)
        {
            File.WriteAllText(Path.Combine(folder, s), "ok");
            Debug.Log("QA " + id + " " + s);
        }
        internal static bool TryReadRoom(string path, out int number)
        {
            number = 0;
            try
            {
                return File.Exists(path) && int.TryParse(File.ReadAllText(path), out number);
            }
            catch (IOException)
            {
                // A second Unity process can see the marker before Windows releases its file handle.
                return false;
            }
        }
        bool Exists(string s) => File.Exists(Path.Combine(folder, s));
        void Check(bool ok, string error)
        {
            if (!ok)
            {
                Debug.LogError("QA FAIL " + id + " " + error);
                Application.Quit(2);
                throw new Exception(error);
            }
        }
        void Update()
        {
            if (Time.realtimeSinceStartup > 210)
            {
                Debug.LogError("QA TIMEOUT " + id + " room=" + room +
                               " state=" + (lobby ? lobby.ShooterFrame().phase.ToString() : "none"));
                Application.Quit(3);
            }
        }
        IEnumerator Scenario()
        {
            lobby = FindFirstObjectByType<ArenaLobby>();
            yield return null;
            var sim = lobby.transport.networkSimulation;
            sim.includeInBuild = true;
            sim.simulateLatency = true;
            sim.minLatency = 96;
            sim.maxLatency = 104;
            sim.simulatePacketLoss = true;
            sim.packetLossChance = 2;
            lobby.transport.networkSimulation = sim;
            lobby.Connect("127.0.0.1");
            yield return new WaitUntil(() => lobby.net.isClient);
            var mapping = Path.Combine(folder, "room-" + pair);
            if (id % 2 == 0)
                lobby.Request(RoomAction.Create, 0, ShooterGame.Duel);
            else
            {
                int next = 0;
                yield return new WaitUntil(() => TryReadRoom(mapping, out next));
                lobby.Request(RoomAction.Join, next);
            }
            yield return new WaitUntil(() => lobby.Membership.room != 0);
            room = lobby.Membership.room;
            if (id % 2 == 0)
            {
                File.WriteAllText(mapping + ".tmp", room.ToString());
                File.Move(mapping + ".tmp", mapping);
            }
            Debug.Log("QA room " + id + " " + room);
            lobby.Request(RoomAction.Ready, room);
            yield return new WaitUntil(() => lobby.Shooter() && lobby.ShooterFrame().phase == Phase.Playing);
            lobby.Shooter().ConfirmedEffect += AuditCue;
            Mark("started" + id);
            lobby.Shooter().inputOverride = Drive;
            var motor = lobby.Shooter().map.motors[lobby.Membership.slot];
            yield return new WaitUntil(() => motor.isOwner && motor.currentState.canMove &&
                                            motor.predictionManager.verifiedServerTick > 0);
            Check(!lobby.Shooter().map.motors[1 - lobby.Membership.slot].isOwner, "remote seat ownership");
            yield return new WaitUntil(() => Enumerable.Range(0, 4).All(j => Exists("started" + j)));
            CheckRoomCharacters();
            began = Time.realtimeSinceStartup;
            yield return new WaitUntil(() => explosions >= 2 && lobby.ShooterFrame().first.ammo == 0);
            yield return new WaitForSecondsRealtime(1);
            int rtt = lobby.transport.GetRoundTripTime(default, false);
            Check(rtt >= 75, "latency simulation inactive: " + rtt + " ms");
            Debug.Log("QA measured RTT " + rtt + " ms");
            Check(launches == 2, "empty launcher or duplicate command spawned an extra rocket");
            if (id % 2 == 0)
                Check(predictedAmmo, "launcher ammo waited for the server echo");
            testingAmmo = false;
            Check(lobby.ShooterFrame().first.health == 100 && lobby.ShooterFrame().second.health == 100,
                  "wall blast damaged a player");
            Mark("wall" + id);
            yield return new WaitUntil(() => Enumerable.Range(0, 4).All(j => Exists("wall" + j)));
            if (id == 1)
            {
                Vector2 start = motor.currentState.position;
                testingMotion = true;
                yield return new WaitUntil(() => motor.currentState.position.y > start.y + .1f);
                Check(lobby.ShooterFrame().Get(1).position.y < start.y + .05f, "jump waited for server echo");
                yield return new WaitUntil(() => lobby.Shooter().fighters[1].State.position.y > start.y + .1f);
                Check(lobby.ShooterFrame().Get(1).position.y < start.y + .05f, "local view waited for server echo");
                yield return new WaitUntil(() => Mathf.Abs(lobby.ShooterFrame().Get(1).position.x - start.x) > .05f);
                testingMotion = false;
                yield return new WaitUntil(() => motor.currentState.grounded && lobby.ShooterFrame().Get(1).grounded);
                yield return new WaitForSecondsRealtime(.35f);
                var authoritative = lobby.ShooterFrame().Get(1).position;
                // Inject a local-only position error. A verified PurrDiction frame must remove it.
                motor.currentState.position += Vector2.right * .6f;
                yield return new WaitUntil(() => Vector2.Distance(motor.currentState.position, authoritative) < .05f);
                Check(Vector2.Distance(lobby.ShooterFrame().Get(1).position, authoritative) < .05f, "client error reached server");
                Mark("prediction-corrected");
            }
            else if (id == 0)
            {
                var remote = lobby.Shooter().fighters[1];
                float floor = lobby.Shooter().map.spawns[1].position.y;
                yield return new WaitUntil(() => remote.State.position.y > floor + .15f);
                Mark("remote-jump");
            }
            yield return new WaitUntil(() => Exists("prediction-corrected") && Exists("remote-jump"));
            if (pair == 0)
            {
                shooting = true;
                shootTime = Time.realtimeSinceStartup;
                yield return new WaitUntil(() => lobby.ShooterFrame().phase == Phase.Results);
                Check(lobby.ShooterFrame().winner == 0 && lobby.ShooterFrame().first.score == 5 && hitEvents >= 5,
                      "win/score/hits");
                Mark("won" + id);
                yield return new WaitUntil(() => Exists("won0") && Exists("won1"));
                lobby.Request(RoomAction.Leave, room);
                yield return new WaitUntil(() => lobby.Membership.room == 0);
                for (int n = 0; n < 20; n++)
                {
                    string tag = "cycle" + n;
                    if (id == 0)
                        lobby.Request(RoomAction.Create, 0, ShooterGame.Duel);
                    else
                    {
                        int next = 0;
                        yield return new WaitUntil(() => TryReadRoom(Path.Combine(folder, tag + "-room"), out next));
                        lobby.Request(RoomAction.Join, next);
                    }
                    yield return new WaitUntil(() => lobby.Membership.room != 0);
                    room = lobby.Membership.room;
                    if (id == 0)
                    {
                        File.WriteAllText(Path.Combine(folder, tag + "-tmp"), room.ToString());
                        File.Move(Path.Combine(folder, tag + "-tmp"), Path.Combine(folder, tag + "-room"));
                    }
                    lobby.Request(RoomAction.Ready, room);
                    yield return new WaitUntil(() => lobby.ShooterFrame().phase == Phase.Playing);
                    CheckRoomCharacters();
                    Mark(tag + "-live" + id);
                    yield return new WaitUntil(() => Exists(tag + "-live0") && Exists(tag + "-live1"));
                    if (id == 0)
                    {
                        yield return new WaitUntil(() => lobby.ShooterFrame().phase == Phase.Results);
                        Check(lobby.ShooterFrame().winner == 0, "recycled match forfeit");
                    }
                    lobby.Request(RoomAction.Leave, room);
                    yield return new WaitUntil(() => lobby.Membership.room == 0);
                }
                if (id == 0)
                    Mark("recycled20");
            }
            else
            {
                yield return new WaitUntil(() => Exists("recycled20"));
                Check(lobby.ShooterFrame().first.score == 0 && lobby.ShooterFrame().second.score == 0 &&
                          lobby.ShooterFrame().phase == Phase.Playing,
                      "other room affected B");
                Mark("isolated" + id);
                yield return new WaitUntil(() => Exists("isolated2") && Exists("isolated3"));
                if (id == 3)
                {
                    lobby.net.StopClient();
                    yield return new WaitUntil(() => !lobby.net.isClient);
                }
                else
                {
                    yield return new WaitUntil(() => lobby.ShooterFrame().phase == Phase.Results);
                    Check(lobby.ShooterFrame().winner == 0, "forfeit winner");
                    lobby.Request(RoomAction.Leave, room);
                    yield return new WaitUntil(() => lobby.Membership.room == 0);
                }
            }
            yield return new WaitUntil(
                () => !UnityEngine.SceneManagement.SceneManager.GetSceneByName(ShooterGame.DuelMap).isLoaded);
            Mark("passed" + id);
            Application.Quit(0);
        }
        void CheckRoomCharacters()
        {
            // Include the persistent lobby and other loaded scenes: their models share the match camera.
            var demoPlayers = FindObjectsByType<DemoPlayer>(FindObjectsSortMode.None);
            var fighters = FindObjectsByType<ArenaFighterView>(FindObjectsSortMode.None);
            var seats = lobby.Shooter().fighters;
            Check(demoPlayers.Length == 0 && fighters.Length == 2 && seats[0] != seats[1] &&
                  fighters.Contains(seats[0]) && fighters.Contains(seats[1]),
                  $"room {lobby.Membership.room} has {fighters.Length} Arena fighters and {demoPlayers.Length} Demo players");
        }
        void AuditCue(CombatEffect cue)
        {
            Check(lobby.ShooterFrame().room == room, "foreign room combat event");
            if (cue.kind == Cue.Launch)
                launches++;
            if (cue.kind == Cue.Explosion && cue.contact && Mathf.Abs(Mathf.Abs(cue.end.x) - .7f) < .21f)
                explosions++;
            if (cue.kind == Cue.Hit)
                hitEvents++;
        }
        FighterInput Drive()
        {
            int slot = lobby.Membership.slot;
            if (testingMotion)
                return new FighterInput { move = -.5f, jump = true, aim = Vector2.left, gun = Gun.Launcher };
            var own = lobby.ShooterFrame().Get(slot);
            if (testingAmmo && slot == 0 && lobby.Shooter().map.match.currentState.first.ammo < own.ammo)
                predictedAmmo = true;
            var target = lobby.ShooterFrame().Get(1 - slot);
            bool rifle = shooting && id == 0;
            var gun = rifle ? Gun.Rifle : Gun.Launcher;
            Vector2 dest = rifle ? target.position + Vector2.up * 1.65f : new Vector2(0, .49f);
            float t = Time.realtimeSinceStartup - shootTime;
            return new FighterInput { gun = gun, aim = (dest - ArenaMap.Shoulder(own.position, gun)).normalized,
                                      move = shooting && id == 1 ? .45f * Mathf.Sign(Mathf.Sin(t * 3)) : 0,
                                      jump = shooting && id == 1 && Mathf.Repeat(t, 2) < .08f,
                                      fire = id % 2 == 0 && (rifle || (began > 0 && testingAmmo)) };
        }
    }
}
#endif
