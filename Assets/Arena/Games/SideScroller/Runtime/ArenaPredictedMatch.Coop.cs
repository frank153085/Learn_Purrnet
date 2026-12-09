using UnityEngine;

namespace LearnPurrnet.Arena
{
    public sealed partial class ArenaPredictedMatch
    {
        // Actors 0 and 1 are player seats. Authored patrol points give the three enemies stable IDs.
        internal const int FirstEnemy = 2;
        void StartWave(ref MatchState state)
        {
            foreach (var anchor in Map.patrols)
                state.enemies.Add(new EnemyState { position = anchor.position, health = Rules.enemyHealth, target = -1,
                                                   direction = 1, cooldown = Rules.enemyInterval, aim = Vector2.left });
        }
        void UpdateWave(ref MatchState state, float dt)
        {
            for (int i = 0; i < state.enemies.Count; i++)
            {
                var e = state.enemies[i];
                if (e.health <= 0)
                    continue;
                var origin = ArenaMap.Shoulder(e.position, Gun.Rifle);
                float nearest = float.PositiveInfinity;
                e.target = -1;
                for (int slot = 0; slot < 2; slot++)
                {
                    if (state.Get(slot).health <= 0)
                        continue;
                    var to = Map.motors[slot].currentState.position + Vector2.up * 1.28f - origin;
                    float length = to.magnitude;
                    if (length >= nearest ||
                        PhysicsWorld.Raycast(origin, to.normalized, out _, length, ArenaMap.WorldMask))
                        continue;
                    nearest = length;
                    e.target = slot;
                    e.aim = to.normalized;
                }
                e.cooldown = Mathf.Max(0, e.cooldown - dt);
                if (e.target < 0)
                {
                    float anchor = Map.patrols[i].position.x;
                    e.position.x =
                        Mathf.Clamp(e.position.x + e.direction * Rules.enemySpeed * dt, anchor - .55f, anchor + .55f);
                    if (Mathf.Abs(e.position.x - anchor) >= .549f)
                        e.direction = e.position.x > anchor ? -1 : 1;
                    e.aim = Vector2.right * e.direction;
                }
                else if (e.cooldown <= 0)
                {
                    Vector2 end = origin + e.aim * nearest;
                    Emit(ref state, new CombatEffect { kind = Cue.Rifle, slot = FirstEnemy + i, start = origin,
                                                       end = end, contact = true });
                    Damage(ref state, FirstEnemy + i, e.target, Rules.enemyDamage);
                    e.cooldown = Rules.enemyInterval;
                }
                state.enemies[i] = e;
            }
            if (!state.gateOpen && state.LivingEnemies == 0)
            {
                state.gateOpen = true;
                Debug.Log(
                    $"Arena gate room={state.room} generation={state.generation} tick={predictionManager.localTickInContext}");
            }
            if (!state.gateOpen || state.first.health <= 0 || state.second.health <= 0)
                return;
            var bounds = Map.exit.bounds;
            if (bounds.Contains((Vector3)Map.motors[0].currentState.position + Vector3.up) &&
                bounds.Contains((Vector3)Map.motors[1].currentState.position + Vector3.up))
                Finish(ref state, -1);
        }

        int FirstTarget(MatchState state, int shooter, Ray ray, float limit, float radius, out float distance)
        {
            distance = limit;
            if (state.mode != ArenaMode.Coop)
            {
                int opponent = 1 - shooter;
                if (state.Get(opponent).health <= 0)
                    return -1;
                if (radius == 0)
                    return HitFighter(opponent, state.Get(opponent), ray, limit, out distance) ? opponent : -1;
                var b = HurtBounds(opponent);
                b.Expand(radius * 2);
                return b.IntersectRay(ray, out distance) && distance <= limit ? opponent : -1;
            }
            int actor = -1;
            for (int i = 0; i < state.enemies.Count; i++)
            {
                var e = state.enemies[i];
                var b = ArenaPredictedMotor.HurtBounds(e.position);
                b.Expand(radius * 2);
                if (e.health > 0 && b.IntersectRay(ray, out float hit) && hit <= distance)
                {
                    distance = hit;
                    actor = FirstEnemy + i;
                }
            }
            return actor;
        }

        void Damage(ref MatchState state, int attacker, int victim, int amount)
        {
            if (state.mode == ArenaMode.Coop && !isServer)
                return;
            bool killed;
            if (victim >= FirstEnemy)
            {
                int i = victim - FirstEnemy;
                var e = state.enemies[i];
                if (e.health <= 0)
                    return;
                e.health = Mathf.Max(0, e.health - amount);
                killed = e.health == 0;
                if (killed)
                    e.target = -1;
                state.enemies[i] = e;
            }
            else
            {
                ref var fighter = ref(victim == 0 ? ref state.first : ref state.second);
                if (fighter.health <= 0 || fighter.protection > 0)
                    return;
                fighter.health = Mathf.Max(0, fighter.health - amount);
                killed = fighter.health == 0;
                if (killed)
                    fighter.respawn = Rules.respawnSeconds;
            }
            var cue = new CombatEffect { kind = Cue.Hit, slot = attacker, id = victim, contact = true };
            Emit(ref state, cue);
            if (!killed)
                return;
            if (attacker == 0)
                state.first.score++;
            if (attacker == 1)
                state.second.score++;
            cue.kind = Cue.Kill;
            Emit(ref state, cue);
        }
    }
}
