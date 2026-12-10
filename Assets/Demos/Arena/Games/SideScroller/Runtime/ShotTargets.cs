using System;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    sealed class ShotTargets
    {
        readonly ArenaMap map;
        readonly BattleFrame frame;
        public ShotTargets(ArenaMap map, BattleFrame frame) { this.map = map; this.frame = frame; }
        PurrNet.Prediction.PredictionManager predictionManager => map.match.predictionManager;

        bool HitFighter(int slot, FighterVitals target, Ray ray, float limit, out float distance)
        {
            if (frame.replay) { distance = frame.historicHit[slot]; return distance >= 0 && distance <= limit; }
            bool hit = QueryHistory(slot, target, ray, limit, out distance);
            frame.historicHit[slot] = hit ? distance : -1;
            return hit;
        }

        bool QueryHistory(int slot, FighterVitals target, Ray ray, float limit, out float distance)
        {
            var motor = map.motors[slot];
            var history = predictionManager.lagCompensation;
            var shooter = map.motors[1 - slot];
            ulong now = predictionManager.localTickInContext;
            double viewed = shooter.lagCompensationTick - predictionManager.GetLagCompensationRelayOffset(shooter.owner, now);
            double tick = Math.Max(target.born, Math.Max(now - predictionManager.maxLagCompensationTicks, viewed));
            if (motor.hasHitHistory && history.TryResolve(tick, out _, out _))
            {
                bool hit = history.Raycast(tick, ray, out var result, limit, 1 << (ArenaMap.FighterLayer + slot));
                distance = hit ? result.distance : 0;
                return hit;
            }
            return HurtBounds(slot).IntersectRay(ray, out distance) && distance <= limit;
        }

        public Bounds HurtBounds(int slot) => ArenaPredictedMotor.HurtBounds(frame.motion[slot].position);

        public int FirstTarget(MatchState state, int shooter, Ray ray, float limit, float radius, out float distance)
        {
            long stamp = RoomTiming.Start();
            try { return Find(state, shooter, ray, limit, radius, out distance); }
            finally { RoomTiming.End(state.room, state.generation, state.GameId, "TargetQuery", stamp); }
        }

        int Find(MatchState state, int shooter, Ray ray, float limit, float radius, out float distance)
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
                    actor = DamageRules.FirstEnemy + i;
                }
            }
            return actor;
        }
    }
}
