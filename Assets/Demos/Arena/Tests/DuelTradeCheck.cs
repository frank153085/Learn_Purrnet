#if ARENA_SMOKE
using System;
using System.Collections;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    static class DuelTradeCheck
    {
        public static IEnumerator FireInServerTick(ArenaMap map)
        {
            var manager = map.match.predictionManager;
            int elapsed = 0;
            void PlaceAndFire()
            {
                elapsed++;
                for (int slot = 0; slot < 2; slot++)
                {
                    var motor = map.motors[slot];
                    var aim = slot == 0 ? Vector2.right : Vector2.left;
                    var feet = new Vector2(slot == 0 ? -3 : 3, 4);
                    motor.currentState.position = feet;
                    motor.transform.position = feet;
                    motor.currentState.aim = aim;
                    motor.currentState.gun = Gun.Rifle;
                    // Fill the real lag compensation history at the two clear positions first.
                    if (elapsed != 30) continue;
                    ref var state = ref map.match.currentState;
                    ref var fighter = ref (slot == 0 ? ref state.first : ref state.second);
                    fighter.health = map.rules.rifleDamage;
                    fighter.protection = 1;
                    fighter.cooldown = 0;
                    fighter.score = map.rules.winningScore - 1;
                    motor.currentInput = new FighterInput { fire = true, aim = aim, gun = Gun.Rifle,
                        sequence = fighter.lastShot + 1, life = fighter.life, room = state.room, generation = state.generation };
                }
            }
            manager.onBeforePhysicsPass += PlaceAndFire;
            try { yield return new WaitUntil(() => elapsed >= 30); }
            finally { manager.onBeforePhysicsPass -= PlaceAndFire; }
            var result = map.match.currentState;
            if (result.phase != Phase.Results || result.winner != -1 || result.first.health != 0 || result.second.health != 0)
                throw new InvalidOperationException($"Live duel trade phase={result.phase} winner={result.winner} health={result.first.health}/{result.second.health}");
        }

        // Exercise the real tick and its replay query path on a copy of the live 1v1.
        public static void Run(ArenaMap map)
        {
            for (int left = 0; left < 2; left++)
            {
                Check(map, left, true);
                Check(map, left, false);
            }
        }

        static void Check(ArenaMap map, int left, bool bothFire)
        {
            var state = map.match.currentState.Duplicate();
            try
            {
                var frame = new BattleFrame { replay = true, tick = 200 };
                state.effects.Clear();
                state.rockets.Clear();
                for (int slot = 0; slot < 2; slot++)
                {
                    bool onLeft = slot == left;
                    var aim = onLeft ? Vector2.right : Vector2.left;
                    ref var vitals = ref (slot == 0 ? ref state.first : ref state.second);
                    vitals.health = map.rules.rifleDamage;
                    vitals.score = map.rules.winningScore - 1;
                    vitals.lastShot = 0;
                    vitals.cooldown = 0;
                    vitals.protection = bothFire ? 1 : 0;
                    frame.motion[slot] = new FighterMotion { life = vitals.life, aim = aim,
                        position = new Vector2(onLeft ? -3 : 3, 4), gun = Gun.Rifle };
                    frame.input[slot] = new FighterInput { room = state.room, generation = state.generation,
                        life = vitals.life, sequence = onLeft ? 41 : 79, aim = aim, fire = onLeft || bothFire };
                    frame.historicHit[slot] = 4;
                }
                map.match.SimulateBattle(ref state, 1f / 30, frame, new WeaponSimulation(map, frame));
                int shots = 0, kills = 0;
                for (int i = 0; i < state.effects.Count; i++)
                {
                    if (state.effects[i].kind == Cue.Rifle) shots++;
                    if (state.effects[i].kind == Cue.Kill) kills++;
                }
                if (shots != (bothFire ? 2 : 1) || kills != shots || state.phase != Phase.Results ||
                    state.winner != (bothFire ? -1 : left) || state.Get(1-left).health != 0 ||
                    state.Get(left).health != (bothFire ? 0 : map.rules.rifleDamage) ||
                    state.Get(left).score != map.rules.winningScore ||
                    state.Get(1-left).score != map.rules.winningScore - (bothFire ? 0 : 1))
                    throw new InvalidOperationException($"Duel trade left={left} both={bothFire} shots={shots} kills={kills} winner={state.winner}");
            }
            finally { state.Dispose(); }
        }
    }
}
#endif
