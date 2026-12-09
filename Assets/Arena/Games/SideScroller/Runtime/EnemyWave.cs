using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    sealed class EnemyWave
    {
        readonly ArenaMap map;
        ArenaRules Rules => map.rules;
        PhysicsScene PhysicsWorld => map.gameObject.scene.GetPhysicsScene();
        public EnemyWave(ArenaMap map) => this.map = map;

        public void StartWave(ref MatchState state)
        {
            foreach (var anchor in map.patrols)
                state.enemies.Add(new EnemyState { position = anchor.position, health = Rules.enemyHealth, target = -1,
                                                   direction = 1, cooldown = Rules.enemyInterval, aim = Vector2.left });
        }
        public void UpdateWave(ref MatchState state, float dt, BattleFrame frame)
        {
            long stamp = RoomTiming.Start();
            int alive = 0, rays = 0;
            for (int i = 0; i < state.enemies.Count; i++)
            {
                var e = state.enemies[i];
                if (e.health <= 0)
                    continue;
                alive++;
                var origin = ArenaMap.Shoulder(e.position, Gun.Rifle);
                float nearest = float.PositiveInfinity;
                e.target = -1;
                for (int slot = 0; slot < 2; slot++)
                {
                    if (state.Get(slot).health <= 0)
                        continue;
                    var to = frame.motion[slot].position + Vector2.up * 1.28f - origin;
                    float length = to.magnitude;
                    if (length >= nearest) continue;
                    rays++;
                    if (PhysicsWorld.Raycast(origin, to.normalized, out _, length, ArenaMap.WorldMask))
                        continue;
                    nearest = length;
                    e.target = slot;
                    e.aim = to.normalized;
                }
                e.cooldown = Mathf.Max(0, e.cooldown - dt);
                if (e.target < 0)
                {
                    float anchor = map.patrols[i % map.patrols.Length].position.x;
                    e.position.x =
                        Mathf.Clamp(e.position.x + e.direction * Rules.enemySpeed * dt, anchor - .55f, anchor + .55f);
                    if (Mathf.Abs(e.position.x - anchor) >= .549f)
                        e.direction = e.position.x > anchor ? -1 : 1;
                    e.aim = Vector2.right * e.direction;
                }
                else if (e.cooldown <= 0)
                {
                    Vector2 end = origin + e.aim * nearest;
                    CombatEvents.Emit(ref state, new CombatEffect { kind = Cue.Rifle, slot = DamageRules.FirstEnemy + i, start = origin,
                                                       end = end, contact = true });
                    DamageRules.Apply(map, ref state, DamageRules.FirstEnemy + i, e.target, Rules.enemyDamage);
                    e.cooldown = Rules.enemyInterval;
                }
                state.enemies[i] = e;
            }
            RoomTiming.End(state.room, state.generation, state.GameId, "EnemyAI", stamp, alive);
            RoomTiming.Sample?.Invoke(state.room, state.generation, state.GameId, "SightRays", 0, rays);
        }
    }
}
