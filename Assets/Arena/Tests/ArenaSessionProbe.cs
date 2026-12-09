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
        bool shooting, testingAmmo = true;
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
            StartCoroutine(Scenario());
        }
        void Mark(string s)
        {
            File.WriteAllText(Path.Combine(folder, s), "ok");
            Debug.Log("QA " + id + " " + s);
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
                               " state=" + (lobby ? lobby.Latest.phase.ToString() : "none"));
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
                lobby.Request(RoomAction.Create);
            else
            {
                yield return new WaitUntil(() => File.Exists(mapping));
                lobby.Request(RoomAction.Join, int.Parse(File.ReadAllText(mapping)));
            }
            yield return new WaitUntil(() => lobby.Membership.room != 0);
            room = lobby.Membership.room;
            if (id % 2 == 0)
            {
                File.WriteAllText(mapping + ".tmp", room.ToString());
                File.Move(mapping + ".tmp", mapping);
            }
            Debug.Log("QA room " + id + " " + room);
            lobby.net.Subscribe<BattleCue>(AuditCue, false);
            lobby.net.Subscribe<RoomFrame>(AuditFrame, false);
            lobby.Request(RoomAction.Ready, room);
            yield return new WaitUntil(() => lobby.Play && lobby.Latest.phase == Phase.Playing);
            Mark("started" + id);
            lobby.Play.inputOverride = Drive;
            var transmit = lobby.Play.send;
            lobby.Play.send = input =>
            {
                transmit(input);
                if (input.sequence % 3 == 0)
                    transmit(input);
            };
            yield return new WaitUntil(() => Enumerable.Range(0, 4).All(j => Exists("started" + j)));
            began = Time.realtimeSinceStartup;
            yield return new WaitUntil(() => explosions >= 2 && lobby.Latest.first.ammo == 0);
            yield return new WaitForSecondsRealtime(1);
            int rtt = lobby.transport.GetRoundTripTime(default, false);
            Check(rtt >= 75, "latency simulation inactive: " + rtt + " ms");
            Debug.Log("QA measured RTT " + rtt + " ms");
            Check(launches == 2, "empty launcher or duplicate command spawned an extra rocket");
            testingAmmo = false;
            Check(lobby.Latest.first.health == 100 && lobby.Latest.second.health == 100,
                  "wall blast damaged a player");
            Mark("wall" + id);
            yield return new WaitUntil(() => Enumerable.Range(0, 4).All(j => Exists("wall" + j)));
            if (pair == 0)
            {
                shooting = true;
                shootTime = Time.realtimeSinceStartup;
                yield return new WaitUntil(() => lobby.Latest.phase == Phase.Results);
                Check(lobby.Latest.winner == 0 && lobby.Latest.first.score == 5 && hitEvents >= 5,
                      "win/score/hits");
                Mark("won" + id);
                yield return new WaitUntil(() => Exists("won0") && Exists("won1"));
                lobby.Request(RoomAction.Leave, room);
                yield return new WaitUntil(() => lobby.Membership.room == 0);
                for (int n = 0; n < 20; n++)
                {
                    string tag = "cycle" + n;
                    if (id == 0)
                        lobby.Request(RoomAction.Create);
                    else
                    {
                        yield return new WaitUntil(() => Exists(tag + "-room"));
                        lobby.Request(RoomAction.Join,
                                      int.Parse(File.ReadAllText(Path.Combine(folder, tag + "-room"))));
                    }
                    yield return new WaitUntil(() => lobby.Membership.room != 0);
                    room = lobby.Membership.room;
                    if (id == 0)
                    {
                        File.WriteAllText(Path.Combine(folder, tag + "-tmp"), room.ToString());
                        File.Move(Path.Combine(folder, tag + "-tmp"), Path.Combine(folder, tag + "-room"));
                    }
                    lobby.Request(RoomAction.Ready, room);
                    yield return new WaitUntil(() => lobby.Latest.phase == Phase.Playing);
                    Mark(tag + "-live" + id);
                    yield return new WaitUntil(() => Exists(tag + "-live0") && Exists(tag + "-live1"));
                    if (id == 0)
                    {
                        yield return new WaitUntil(() => lobby.Latest.phase == Phase.Results);
                        Check(lobby.Latest.winner == 0, "recycled match forfeit");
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
                Check(lobby.Latest.first.score == 0 && lobby.Latest.second.score == 0 &&
                          lobby.Latest.phase == Phase.Playing,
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
                    yield return new WaitUntil(() => lobby.Latest.phase == Phase.Results);
                    Check(lobby.Latest.winner == 0, "forfeit winner");
                    lobby.Request(RoomAction.Leave, room);
                    yield return new WaitUntil(() => lobby.Membership.room == 0);
                }
            }
            yield return new WaitUntil(
                () => !UnityEngine.SceneManagement.SceneManager.GetSceneByName(ArenaServer.MapName).isLoaded);
            Mark("passed" + id);
            Application.Quit(0);
        }
        void AuditFrame(PlayerID sender, RoomFrame f, bool server)
        {
            if (lobby.Membership.room == room && room != 0)
                Check(f.room == room, "foreign room snapshot");
        }
        void AuditCue(PlayerID sender, BattleCue cue, bool server)
        {
            Check(cue.room == room, "foreign room combat event");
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
            var own = lobby.Latest.Get(slot);
            var target = lobby.Latest.Get(1 - slot);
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
