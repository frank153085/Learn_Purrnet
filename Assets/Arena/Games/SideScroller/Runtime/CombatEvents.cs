

namespace LearnPurrnet.Arena
{
    static class CombatEvents
    {
        internal static void Emit(ref MatchState state, CombatEffect effect)
        {
            effect.serial = ++state.effectSerial;
            if (state.effects.Count >= 32)
                state.effects.RemoveAt(0);
            state.effects.Add(effect);
        }

    }
}
