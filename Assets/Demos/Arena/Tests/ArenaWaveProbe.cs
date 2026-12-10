#if ARENA_SMOKE
using System;
using System.Collections;
using System.IO;
using System.Linq;
using PurrNet;
using UnityEngine.SceneManagement;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    public sealed partial class ArenaWaveProbe : MonoBehaviour
    {
        int id, pair, room, generation, finishes, observedGeneration;
        string profile;
        bool load, duel, tie, recovery, release, fight, fireRocket;
        string folder;
        bool wallProbe, wallRifle, wallBlast;
        Vector2 riflePoint, blastPoint;
        ArenaLobby lobby;
        ArenaPlay bound;
        int defeatedMask;
        int listsWhileSeated;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            var args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "-arena-wave");
            if (at < 0)
                return;
            var p = new GameObject("Arena wave QA").AddComponent<ArenaWaveProbe>();
            p.id = int.Parse(args[at + 1]);
            p.pair = p.id / 2;
            p.folder = args[at + 2];
            p.profile = ArenaBenchRun.Profile;
            p.load = args.Contains("-arena-load");
            p.tie = args.Contains("-arena-tie-client");
            p.recovery = args.Contains("-arena-recovery-client");
            p.release = args.Contains("-arena-release-check");
            p.diagnostics = args.Contains("-arena-diagnostics");
            p.duel = p.diagnostics || p.release || p.recovery || args.Contains("-arena-restart-check");
        }
        string PathFor(string marker) => Path.Combine(folder, marker);
        bool Has(string marker) => File.Exists(PathFor(marker));
        void Mark(string marker, string value = "ok")
        {
            var path = PathFor(marker);
            if (File.Exists(path))
                return;
            File.WriteAllText(path + ".tmp" + id, value);
            File.Move(path + ".tmp" + id, path);
        }
        void Check(bool ok, string reason)
        {
            if (ok)
                return;
            Debug.LogError($"QA FAIL room={room} generation={generation} client={id}: {reason}");
            Application.Quit(2);
            throw new Exception(reason);
        }
        IEnumerator Start()
        {
            Application.targetFrameRate = 40;
            QualitySettings.vSyncCount = 0;
            lobby = FindFirstObjectByType<ArenaLobby>();
            if (duel && !release && !recovery)
                lobby.net.Subscribe<LobbyDirectorySnapshot>(CountDirectory, false);
            yield return null;
            if (!load)
            {
                var s = lobby.transport.networkSimulation;
                s.includeInBuild = true;
                s.simulateLatency = true;
                s.minLatency = 96;
                s.maxLatency = 104;
                s.simulatePacketLoss = true;
                s.packetLossChance = 2;
                lobby.transport.networkSimulation = s;
            }
            lobby.Connect("127.0.0.1");
            yield return new WaitUntil(() => lobby.net.isClient);
            if (id % 2 == 0)
                lobby.Request(RoomAction.Create, 0, duel ? ShooterGame.Duel : ShooterGame.Coop);
            else
            {
                int next = 0;
                yield return new WaitUntil(() => ArenaSessionProbe.TryReadRoom(PathFor("room" + pair), out next));
                lobby.Request(RoomAction.Join, next);
            }
            yield return new WaitUntil(() => lobby.Membership.room != 0);
            room = lobby.Membership.room;
            if (id % 2 == 0)
                Mark("room" + pair, room.ToString());
            lobby.Request(RoomAction.Ready, room);
            yield return new WaitUntil(() => Live);
            Mark("ready" + id);
            if (tie && id == 1) StartCoroutine(DisruptFinalKill());
            if (Environment.GetCommandLineArgs().Contains("-arena-capture"))
                CaptureView();
            if (profile == "Soak")
                yield return Soak();
            else if (load)
            {
                if (profile == "Storm") yield return new WaitUntil(() => Has("storm-complete"));
                fight = true;
                yield return new WaitUntil(() => Has("done"));
                if (profile == "Heavy" && pair == 7)
                {
                    yield return new WaitUntil(() => finishes > 0);
                    Mark("heavy-cleared"+id);
                    yield return new WaitUntil(() => Has("heavy-cleared14") && Has("heavy-cleared15"));
                }
                Check(finishes > 0, "no completed wave");
                if (profile == "Storm") Check(lobby.Membership.generation >= 4, "missed coordinated restart");
                FindFirstObjectByType<ArenaInputLatency>()?.Save();
                Mark("passed" + id, finishes.ToString());
            }
            else if (diagnostics)
                yield return DebugScenario();
            else if (release)
                yield return ReleaseScenario();
            else if (recovery)
                yield return RecoveryScenario();
            else if (duel)
                yield return RestartScenario();
            else
                yield return CoopScenario();
            Application.Quit(0);
        }
        void CaptureView()
        {
            var camera = lobby.Shooter().View.vista;
            var rt = RenderTexture.GetTemporary(1024, 600, 24);
            var active = RenderTexture.active;
            var previous = camera.targetTexture;
            var texture = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
            try
            {
                camera.targetTexture = rt;
                camera.Render();
                RenderTexture.active = rt;
                texture.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
                texture.Apply();
                File.WriteAllBytes(PathFor("coop-playing.png"), texture.EncodeToPNG());
            }
            finally
            {
                camera.targetTexture = previous;
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(rt);
                Destroy(texture);
            }
        }

        bool Live => lobby.Shooter() && lobby.ShooterFrame().phase == Phase.Playing;
        void Update()
        {
            if (!lobby)
                return;
            if (profile != "Soak" && Time.realtimeSinceStartup > 300)
                Check(false, "timeout");
            if (!lobby.Shooter())
                return;
            if (bound != lobby.Shooter())
            {
                bound = lobby.Shooter();
                bound.inputOverride = Drive;
                defeatedMask = 0;
                bound.ConfirmedEffect += Observe;
                generation = lobby.Membership.generation;
            }
            if (!duel && lobby.ShooterFrame().phase == Phase.Results && observedGeneration != generation)
            {
                observedGeneration = generation;
                finishes++;
                if (load && profile != "Soak" && id % 2 == 0)
                    lobby.Request(RoomAction.Restart, room);
            }
        }
        void Observe(CombatEffect effect)
        {
            if (wallProbe && effect.slot == 0 && effect.contact)
            {
                if (effect.kind == Cue.Rifle)
                {
                    wallRifle = true;
                    riflePoint = effect.end;
                }
                if (effect.kind == Cue.Explosion)
                {
                    wallBlast = true;
                    blastPoint = effect.end;
                }
            }
            if (effect.kind != Cue.Kill || effect.id < 2)
                return;
            if (profile == "Heavy" && pair == 7) return;
            int bit = 1 << (effect.id - 2);
            Check((defeatedMask & bit) == 0, "duplicate confirmed enemy kill");
            defeatedMask |= bit;
        }
        IEnumerator ReleaseScenario()
        {
            lobby.net.Subscribe<RoomDebugInfo>(ReceiveDebug, false);
            yield return Command(DebugAction.Pause);
            Check(debugInfo.room == 0 && debugInfo.result == "unavailable", "release exposed room debugger");
            Check(!lobby.Membership.canRestart, "release offered development restart");
            yield return new WaitUntil(() => Has("ready0") && Has("ready1"));
            lobby.Request(RoomAction.Restart, room);
            yield return new WaitForSecondsRealtime(1.5f);
            Check(Live && lobby.Membership.generation == 1, "release accepted development restart");
            Mark("passed" + id);
            yield return new WaitUntil(() => Has("passed0") && Has("passed1"));
        }
        IEnumerator RecoveryScenario()
        {
            yield return new WaitUntil(() => Has("ready0") && Has("ready1"));
            if (id == 0)
            {
                fireRocket = true;
                yield return new WaitUntil(() => lobby.Shooter().map.match.currentState.first.ammo == 1);
                fireRocket = false;
                Mark("fail-load");
                lobby.Request(RoomAction.Restart, room);
            }
            yield return new WaitUntil(() => Has("staging-failure") && lobby.Membership.notice == RoomNotice.LoadTimeout);
            Check(Live && lobby.Membership.generation == 1 && lobby.ShooterFrame().first.ammo == 1,
                  "failed load changed live duel");
            Mark("retained" + id);
            yield return new WaitUntil(() => Has("retained0") && Has("retained1"));
            if (id == 0)
            {
                Mark("disconnect-during-load");
                lobby.Request(RoomAction.Restart, room);
                yield return new WaitUntil(() => lobby.Membership.generation == 2 && !lobby.Shooter());
                Check(lobby.Membership.stage == RoomStage.Waiting && lobby.Membership.players == 1,
                      "remaining seat not waiting");
                lobby.Request(RoomAction.Leave, room);
                yield return new WaitUntil(() => lobby.Membership.room == 0);
                Mark("left-last-seat");
                yield return new WaitUntil(() => Has("recovery-clean"));
                Mark("passed0");
            }
            else
            {
                yield return new WaitUntil(() => Has("staging-disconnect"));
                lobby.net.StopClient();
                yield return new WaitUntil(() => !lobby.net.isClient);
                Mark("passed1");
            }
        }

        IEnumerator RestartScenario()
        {
            yield return new WaitUntil(() => Has("observer-ready"));
            if (pair == 1)
            {
                lobby.Request(RoomAction.List);
                int initial = lobby.Membership.generation;
                yield return CompareWall();
                fireRocket = true;
                yield return new WaitUntil(() => Has("restarts-done"));
                Check(Live && lobby.Membership.generation == initial && lobby.ShooterFrame().first.ammo == 0,
                      "other duel interrupted");
            }
            else
            {
                if (id == 1)
                    lobby.Request(RoomAction.Restart, room);
                if (id == 0)
                {
                    lobby.net.SendToServer(
                        new RoomRequest { action = RoomAction.Restart, room = room, generation = 0 });
                    lobby.net.SendToServer(
                        new RoomRequest { action = RoomAction.Restart, room = room + 100, generation = 1 });
                }
                yield return new WaitForSecondsRealtime(.8f);
                Check(lobby.Membership.generation == 1, "invalid restart accepted");
                for (int n = 1; n <= 20; n++)
                {
                    yield return new WaitUntil(() => Live && lobby.Membership.generation == n);
                    var map = lobby.Shooter().map;
                    Check(lobby.Membership.room == room && lobby.ShooterFrame().first.health == 100 &&
                              lobby.ShooterFrame().first.ammo == 2,
                          "dirty new duel");
                    Check(FindObjectsByType<ArenaFighterView>(FindObjectsSortMode.None).Length == 2,
                          "duplicate fighters");
                    Check(map.match.Confirmed.rockets.Count == 0, "old projectile");
                    Mark($"round{n}-{id}");
                    yield return new WaitUntil(() => Has($"round{n}-0") && Has($"round{n}-1"));
                    if (id == 0)
                    {
                        fireRocket = true;
                        yield return new WaitUntil(() => map.match.currentState.rockets.Count > 0);
                        fireRocket = false;
                        lobby.Request(RoomAction.Restart, room);
                        lobby.Request(RoomAction.Restart, room);
                    }
                    yield return new WaitUntil(() => lobby.Membership.generation > n);
                    Check(lobby.Membership.generation == n + 1, "duplicate restart");
                }
                yield return new WaitUntil(() => Live && SceneManager.sceneCount == 2);
                Mark("complete" + id);
                yield return new WaitUntil(() => Has("complete0") && Has("complete1"));
                if (id == 0)
                    Mark("restarts-done");
            }
            Check(listsWhileSeated == 0, "seated player received a lobby list");
            Mark("passed" + id);
            yield return new WaitUntil(() => Enumerable.Range(0, 4).All(i => Has("passed" + i)));
            yield return new WaitUntil(() => Has("observer-passed"));
        }
        void CountDirectory(PlayerID sender, LobbyDirectorySnapshot message, bool server)
        {
            if (lobby.Membership.room != 0)
                listsWhileSeated++;
        }
        IEnumerator CompareWall()
        {
            wallProbe = true;
            yield return new WaitUntil(() => wallRifle && wallBlast);
            // The range check uses the same left cover face (x = -0.7 m).
            Check(Mathf.Abs(riflePoint.x + .7f) < .06f && Mathf.Abs(blastPoint.x + .7f) < .2f, "cover contact moved");
            Mark("wall-points" + id, FormattableString.Invariant(
                                         $"{riflePoint.x:F4},{riflePoint.y:F4},{blastPoint.x:F4},{blastPoint.y:F4}"));
            yield return new WaitUntil(() => Has("wall-points2") && Has("wall-points3"));
            Check(File.ReadAllText(PathFor("wall-points2")) == File.ReadAllText(PathFor("wall-points3")),
                  "clients disagree on cover impacts");
            wallProbe = false;
        }
        IEnumerator CoopScenario()
        {
            yield return new WaitUntil(() => Enumerable.Range(0, 4).All(i => Has("ready" + i)));
            if (pair == 0)
            {
                yield return new WaitUntil(() => lobby.ShooterFrame().first.health == 0 && lobby.ShooterFrame().second.health == 0);
                Mark("both-down" + id);
                yield return new WaitUntil(() => lobby.ShooterFrame().first.motion.life > 1 &&
                                                 lobby.ShooterFrame().second.motion.life > 1);
                fight = true;
                if (!tie && id == 0)
                {
                    lobby.net.Subscribe<RoomDebugInfo>(ReceiveDebug, false);
                    yield return new WaitUntil(() => lobby.Shooter().map.match.Confirmed.first.ammo < lobby.Shooter().map.rules.rocketsPerLife);
                    yield return Command(DebugAction.Inspect);
                    yield return Command(DebugAction.Export);
                    Check(File.Exists(debugInfo.result), "missing co-op rocket capture");
                    yield return Command(DebugAction.Replay);
                    Check(debugInfo.result.StartsWith("replay ok"), debugInfo.result);
                    yield return Command(DebugAction.Record);
                }
                yield return new WaitUntil(() => lobby.ShooterFrame().gateOpen);
                Check(lobby.ShooterFrame().remaining == 0, "gate opened early");
                yield return new WaitUntil(() => lobby.ShooterFrame().phase == Phase.Results);
                Check(lobby.ShooterFrame().first.health > 0 && lobby.ShooterFrame().second.health > 0, "dead fighter at exit");
                yield return new WaitUntil(() => defeatedMask == 7);
                Check(lobby.ShooterFrame().first.score + lobby.ShooterFrame().second.score == 3, "duplicate kill score");
                if (!tie && id == 0)
                {
                    yield return Command(DebugAction.Export);
                    Check(File.Exists(debugInfo.result), "missing co-op results capture");
                    yield return Command(DebugAction.Replay);
                    Check(debugInfo.result.StartsWith("replay ok"), debugInfo.result);
                }
                if (ArenaBenchRun.Has("-arena-rebind")) yield return CheckRebind();
                Mark("won" + id);
                yield return new WaitUntil(() => Has("won0") && Has("won1"));
                if (id == 0)
                    lobby.Request(RoomAction.Restart, room);
                yield return new WaitUntil(() => Live && lobby.Membership.generation == 2);
                Check(!lobby.ShooterFrame().gateOpen && lobby.ShooterFrame().remaining == 3, "new generation kept old wave");
                Mark("reset" + id);
                yield return new WaitUntil(() => Has("reset0") && Has("reset1"));
                if (id == 1)
                    lobby.Request(RoomAction.Leave, room);
                else
                    yield return new WaitUntil(() => !lobby.Shooter() && lobby.Membership.room == room &&
                                                     lobby.Membership.scene != 0);
            }
            else
            {
                yield return new WaitUntil(() => Has("reset0"));
                Check(Live && lobby.Membership.generation == 1 && lobby.ShooterFrame().remaining == 3 && !lobby.ShooterFrame().gateOpen,
                      "foreign wave mutation");
                var state = lobby.Shooter().map.match.Confirmed;
                for (int i = 0; i < state.enemies.Count; i++)
                    Check(state.enemies[i].health == lobby.Shooter().map.rules.enemyHealth, "foreign damage");
            }
            Mark("passed" + id);
            yield return new WaitUntil(() => Enumerable.Range(0, 4).All(i => Has("passed" + i)));
        }
        FighterInput Drive()
        {
            var play = lobby.Shooter();
            var own = play.map.motors[lobby.Membership.slot].currentState;
            if (wallProbe)
            {
                var wallGun = wallRifle ? Gun.Launcher : Gun.Rifle;
                Vector2 wallAim = (new Vector2(0, .49f) - ArenaMap.Shoulder(own.position, wallGun)).normalized;
                return new FighterInput { gun = wallGun, aim = wallAim, fire = id == 2 && !wallBlast };
            }
            if (diagnostics)
            {
                var opponent = lobby.ShooterFrame().Get(1 - lobby.Membership.slot);
                return new FighterInput { aim = (opponent.position + Vector2.up * 1.65f - ArenaMap.Shoulder(own.position, Gun.Rifle)).normalized,
                    fire = pair == 1 ? id == 2 : debugFire, gun = Gun.Rifle };
            }
            if (duel)
                return new FighterInput { gun = Gun.Launcher, aim = Vector2.up, fire = fireRocket && id % 2 == 0,
                                          move = pair == 1 ? .2f * Mathf.Sign(Mathf.Sin(Time.time * 2)) : 0 };
            if (!fight)
                return new FighterInput { aim = Vector2.right };
            var state = play.map.match.Confirmed;
            var gun = !tie && state.first.ammo > 0 && lobby.Membership.slot == 0 ? Gun.Launcher : Gun.Rifle;
            Vector2 origin = ArenaMap.Shoulder(own.position, gun);
            Vector2 aim = Vector2.right;
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < state.enemies.Count; i++)
            {
                var e = state.enemies[i];
                if (e.health == 0)
                    continue;
                var to = e.position + Vector2.up * 1.55f - origin;
                float d = to.magnitude;
                if (d >= nearest || play.map.gameObject.scene.GetPhysicsScene().Raycast(origin, to.normalized, out _, d,
                                                                                        ArenaMap.WorldMask))
                    continue;
                nearest = d;
                aim = to.normalized;
            }
            bool visible = !float.IsPositiveInfinity(nearest);
            float move = state.gateOpen ? (own.position.x < 7.45f ? 1 : 0)
                         : !visible     ? (own.position.x > 5.7f ? -1 : 1)
                                        : .18f * Mathf.Sin(Time.time * 2 + id);
            return new FighterInput { gun = gun, aim = aim, fire = visible && (!tie || state.LivingEnemies > 1),
                                      move = move, jump = Mathf.Abs(move) > .8f && own.grounded };
        }
    }
}
#endif
