using UnityEngine;

namespace LearnPurrnet.Arena
{
    // The only external query in a battle tick is the historic pose for a duel rifle ray.
    // Keep its answer with the inputs so replay can run after collider history expires.
    sealed class BattleFrame
    {
        public readonly FighterMotion[] motion = new FighterMotion[2];
        public readonly FighterInput[] input = new FighterInput[2];
        public readonly float[] historicHit = new float[2];
        public ulong tick;
        public bool replay;
        public void Read(ArenaMap map)
        {
            tick = map.match.predictionManager.localTickInContext;
            for (int i = 0; i < 2; i++)
            {
                motion[i] = map.motors[i].currentState;
                input[i] = map.motors[i].currentInput;
                historicHit[i] = -1;
            }
        }
    }
}
