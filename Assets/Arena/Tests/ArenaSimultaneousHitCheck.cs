#if ARENA_SMOKE
using System;
using System.IO;
using PurrNet;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Tests
{
    // The acceptance server sets up two real splash impacts during a single prediction tick.
    public sealed class ArenaSimultaneousHitCheck : MonoBehaviour
    {
        const int Sequence = 2000000000;
        NetworkManager net;
        ArenaPredictedMatch match;
        string folder;
        int room, victim, serial, score;
        ulong tick;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-arena-same-tick");
            if (index < 0 || index + 1 >= args.Length)
                return;
            var net = FindFirstObjectByType<NetworkManager>();
            var check = net.gameObject.AddComponent<ArenaSimultaneousHitCheck>();
            check.net = net;
            check.folder = args[index + 1];
            net.onPreTick += check.Prepare;
            net.onPostTick += check.Verify;
        }

        void Prepare(bool server)
        {
            if (!server || tick != 0)
                return;
            if (room == 0)
            {
                var marker = Path.Combine(folder, "room0");
                if (!File.Exists(marker) || !int.TryParse(File.ReadAllText(marker), out room))
                    return;
            }
            if (!match)
            {
                foreach (var candidate in FindObjectsByType<ArenaPredictedMatch>(FindObjectsSortMode.None))
                    if (candidate.predictionManager && candidate.currentState.room == room)
                        match = candidate;
                if (!match)
                    return;
            }
            ref var state = ref match.currentState;
            if (state.phase != Phase.Playing || state.LivingEnemies != 1 || !File.Exists(Path.Combine(folder, "blackout")))
                return;
            for (int i = 0; i < state.enemies.Count; i++)
            {
                var enemy = state.enemies[i];
                if (enemy.health == 0)
                    continue;
                // Stay outside the soldier's hitbox so both rockets hit the floor even after the first kill.
                var world = match.gameObject.scene.GetPhysicsScene();
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector2 probe = enemy.position + new Vector2(side * .6f, .4f);
                    if (!world.Raycast(probe, Vector2.down, out var floor, .6f, ArenaMap.WorldMask))
                        continue;
                    Vector2 start = (Vector2)floor.point + Vector2.up * .19f;
                    for (int slot = 0; slot < 2; slot++)
                        state.rockets.Add(new RocketState { owner = slot, sequence = Sequence + slot, position = start,
                                                            direction = Vector2.down });
                    victim = DamageRules.FirstEnemy + i;
                    serial = state.effectSerial;
                    score = state.first.score + state.second.score;
                    tick = net.tickModule.localTick;
                    return;
                }
            }
        }

        void Verify(bool server)
        {
            if (!server || tick == 0)
                return;
            ref var state = ref match.currentState;
            int impacts = 0, kills = 0;
            for (int i = 0; i < state.effects.Count; i++)
            {
                var cue = state.effects[i];
                if (cue.serial <= serial)
                    continue;
                if (cue.kind == Cue.Explosion && cue.sequence == Sequence + cue.slot && cue.contact)
                    impacts |= 1 << cue.slot;
                if (cue.kind == Cue.Kill && cue.id == victim)
                    kills++;
            }
            if (impacts != 3 || kills != 1 || !state.gateOpen || state.first.score + state.second.score != score + 1)
            {
                Debug.LogError(
                    $"Same tick check failed room={room} generation={state.generation} tick={tick} impacts={impacts} kills={kills}");
                Application.Quit(2);
                return;
            }
            string result = $"room={room} generation={state.generation} tick={tick} impacts=2 kills=1";
            File.WriteAllText(Path.Combine(folder, "same-tick"), result);
            Debug.Log("Arena same-tick " + result);
            net.onPreTick -= Prepare;
            net.onPostTick -= Verify;
        }
    }
}
#endif
