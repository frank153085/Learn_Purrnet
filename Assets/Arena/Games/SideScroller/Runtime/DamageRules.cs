using UnityEngine;

namespace LearnPurrnet.Arena
{
    static class DamageRules
    {
        internal const int FirstEnemy = 2;
        public static void Apply(ArenaMap map, ref MatchState state, int attacker, int victim, int amount, int sequence = 0)
        {
            if (state.mode == ArenaMode.Coop && !map.match.isServer)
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
                    fighter.respawn = map.rules.respawnSeconds;
            }
            var cue = new CombatEffect { kind = Cue.Hit, slot = attacker, id = victim, sequence = sequence, contact = true };
            CombatEvents.Emit(ref state, cue);
            if (!killed)
                return;
            if (attacker == 0)
                state.first.score++;
            if (attacker == 1)
                state.second.score++;
            cue.kind = Cue.Kill;
            CombatEvents.Emit(ref state, cue);
        }
    }
}
