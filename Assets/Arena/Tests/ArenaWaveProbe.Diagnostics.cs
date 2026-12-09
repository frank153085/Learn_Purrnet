#if ARENA_SMOKE
using System;
using System.Collections;
using System.IO;
using System.Linq;
using PurrNet;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    public sealed partial class ArenaWaveProbe
    {
        bool diagnostics, gotDebug, debugFire;
        RoomDebugInfo debugInfo;
        void ReceiveDebug(PlayerID sender, RoomDebugInfo info, bool server)
        {
            debugInfo = info;
            gotDebug = true;
        }
        IEnumerator Command(DebugAction action, int? revision = null, int? gen = null)
        {
            gotDebug = false;
            lobby.net.SendToServer(new RoomDebugRequest { room = room, generation = gen ?? generation,
                revision = revision ?? debugInfo.revision, action = action });
            yield return new WaitUntil(() => gotDebug);
        }
        IEnumerator DebugScenario()
        {
            lobby.net.Subscribe<RoomDebugInfo>(ReceiveDebug, false);
            yield return new WaitUntil(() => Enumerable.Range(0, 4).All(i => Has("ready" + i)));
            var match = bound.map.match;
            var motor = bound.map.motors[bound.LocalSlot];
            if (pair == 1)
            {
                yield return new WaitUntil(() => Has("frozen"));
                int baseTick = match.Confirmed.gameTick, serial = match.Confirmed.effectSerial;
                yield return new WaitUntil(() => Has("stepped"));
                Check(match.Confirmed.gameTick > baseTick && match.Confirmed.effectSerial > serial, "B stopped fighting");
                Mark("independent" + id);
            }
            else if (id == 1)
            {
                yield return Command(DebugAction.Pause);
                Check(debugInfo.result == "rejected", "guest paused room");
                Mark("guest");
                yield return new WaitUntil(() => match.Confirmed.debugPaused && Has("frozen"));
                int frozen = match.Confirmed.gameTick;
                yield return new WaitUntil(() => Has("stepped") && match.Confirmed.gameTick == frozen + 1);
                Check(match.currentState.debugPaused, "peer predicted through pause");
                Mark("peer-step");
                yield return new WaitUntil(() => Has("retaliate"));
                debugFire = true;
                yield return new WaitUntil(() => match.Confirmed.first.health == 0);
                debugFire = false;
            }
            else
            {
                yield return new WaitUntil(() => Has("guest"));
                yield return Command(DebugAction.Inspect);
                Check(debugInfo.mayControl && debugInfo.supported, "missing shooter controls");
                yield return Command(DebugAction.Record);
                yield return Command(DebugAction.Pause);
                yield return new WaitUntil(() => match.Confirmed.debugPaused);
                int frozen = match.Confirmed.gameTick;
                ulong network = debugInfo.networkTick;
                Mark("frozen");
                yield return new WaitForSecondsRealtime(1.2f);
                yield return Command(DebugAction.Inspect);
                Check(debugInfo.gameTick == frozen && debugInfo.networkTick > network + 15, "room or network clock wrong");
                int revision = debugInfo.revision;
                yield return Command(DebugAction.Step);
                yield return Command(DebugAction.Step, revision);
                Check(debugInfo.result == "rejected", "duplicate step accepted");
                yield return new WaitForSecondsRealtime(.55f);
                Check(match.Confirmed.gameTick == frozen + 1 && match.currentState.gameTick == frozen + 1, "did not advance exactly one confirmed tick");
                Mark("stepped");
                yield return new WaitUntil(() => Has("independent2") && Has("independent3") && Has("peer-step"));
                yield return Command(DebugAction.Resume);
                yield return new WaitUntil(() => !match.Confirmed.debugPaused && match.Confirmed.gameTick > frozen + 2);
                var flashes = bound.View.gameObject.AddComponent<ArenaFlashProbe>();
                int injected = 0;
                float until = Time.unscaledTime + .45f;
                motor.testWireInput = input => {
                    if (input.fire && Time.unscaledTime < until)
                    {
                        if (injected == 0) injected = input.sequence;
                        motor.currentState.position = motor.ConfirmedMotion.position + Vector2.right * .6f;
                    }
                    return input;
                };
                debugFire = true;
                yield return new WaitUntil(() => match.Confirmed.second.health < bound.map.rules.health && Time.unscaledTime >= until);
                debugFire = false;
                yield return new WaitForSecondsRealtime(.65f);
                Check(!flashes.duplicate && flashes.played.Count > 0, "duplicate or missing local gun sound dispatch");
                Check(Vector2.Distance(motor.currentState.position, motor.ConfirmedMotion.position) < .05f, "local error did not reconcile");
                yield return Command(DebugAction.Export);
                string trace = debugInfo.result;
                Check(File.Exists(trace), "capture missing: " + trace);
                yield return Command(DebugAction.Replay);
                Check(debugInfo.result.StartsWith("replay ok"), debugInfo.result);
                Mark("replayed", debugInfo.result);
                var file = JsonUtility.FromJson<BattleTraceFile>(File.ReadAllText(trace));
                Check(file.clients.Any(c => c.slot == 0 && c.presented && c.matched && c.cue == Cue.Rifle &&
                    file.frames.Any(f => f.firstSequence == c.sequence && Vector2.Distance(c.predicted, f.firstPosition) > .3f && f.events.Contains($"Hit seat=0 seq={c.sequence}"))),
                    "no corrected shot joined to its authority hit and confirmed cue");
                Check(file.clients.Any(c => c.slot == 1), "missing second client sample");
                var altered = file.frames[file.frames.Length / 2];
                string original = File.ReadAllText(trace);
                try
                {
                    altered.key = "intentional-test-difference";
                    File.WriteAllText(trace, JsonUtility.ToJson(file));
                    yield return Command(DebugAction.Replay);
                    Check(debugInfo.result.Contains($"tick={altered.tick} ") && debugInfo.result.StartsWith("first divergence"), "first divergence not localized");
                }
                finally { File.WriteAllText(trace, original); }
                Mark("shot", injected.ToString());
                int accepted = match.Confirmed.first.lastShot;
                for (int test = 0; test < 2; test++)
                {
                    int hp = match.Confirmed.second.health;
                    motor.testWireInput = input => {
                        if (test == 0) input.sequence = accepted; else input.generation--;
                        input.fire = true;
                        return input;
                    };
                    yield return new WaitForSecondsRealtime(.85f);
                    Check(match.Confirmed.first.lastShot == accepted && match.Confirmed.second.health == hp, "duplicate or old round input damaged target");
                }
                motor.testWireInput = null;
                int oldLife = motor.ConfirmedMotion.life;
                Mark("retaliate");
                yield return new WaitUntil(() => motor.ConfirmedMotion.life > oldLife);
                motor.testWireInput = input => { input.life = oldLife; input.fire = true; return input; };
                int health = match.Confirmed.second.health;
                yield return new WaitForSecondsRealtime(1.5f);
                Check(match.Confirmed.first.lastShot == accepted && match.Confirmed.second.health == health, "pre-respawn input damaged target");
                motor.testWireInput = null;
                yield return Command(DebugAction.Pause, gen: generation - 1);
                Check(debugInfo.result == "unavailable" && !match.Confirmed.debugPaused, "old round control accepted");
                Mark("negative-inputs");
            }
            Mark("passed" + id);
            yield return new WaitUntil(() => Enumerable.Range(0, 4).All(i => Has("passed" + i)));
        }
    }
}
#endif
