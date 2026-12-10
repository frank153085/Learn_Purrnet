using UnityEngine;

namespace LearnPurrnet.Arena
{
    static class MatchOutcome
    {
        public static void Finish(ref MatchState state, int winner)
        {
            state.phase = Phase.Results;
            state.winner = winner;
            state.clock = 0;
            state.rockets.Clear();
        }

        public static void CheckCoop(ArenaMap map, ref MatchState state, BattleFrame frame)
        {
            if (!state.gateOpen && state.LivingEnemies == 0)
            {
                state.gateOpen = true;
                if (!frame.replay) Debug.Log(
                    $"Arena gate room={state.room} generation={state.generation} tick={map.match.predictionManager.localTickInContext}");
            }
            if (!state.gateOpen || state.first.health <= 0 || state.second.health <= 0)
                return;
            var bounds = map.exit.bounds;
            if (bounds.Contains((Vector3)frame.motion[0].position + Vector3.up) &&
                bounds.Contains((Vector3)frame.motion[1].position + Vector3.up))
                Finish(ref state, -1);
        }

        public static void AdvanceDuel(ArenaRules rules, ref MatchState state, float delta)
        {
            state.clock -= delta;
            if (rules.IsFinished(state.clock, state.first.score, state.second.score, out int winner))
                Finish(ref state, winner);
        }
    }
}
