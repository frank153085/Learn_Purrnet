using System;
using PurrNet.Prediction;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    // One scene identity per seat. PurrDiction owns the input and motion histories for this room.
    public sealed class ArenaPredictedMotor : PredictedIdentity<FighterInput, FighterMotion>
    {
        public ArenaMap map;
        public int slot;
        internal Func<FighterInput> readInput;

        protected override FighterMotion GetInitialState() => map.SpawnMotion(slot, 1);

        protected override void GetFinalInput(ref FighterInput input)
        {
            input = readInput != null ? readInput() : default;
            input.life = currentState.life;
        }

        protected override void SanitizeInput(ref FighterInput input)
        {
            if (!float.IsFinite(input.move) || !float.IsFinite(input.aim.x) || !float.IsFinite(input.aim.y) ||
                input.aim.sqrMagnitude > 1.6f ||
                input.aim.sqrMagnitude < .5f || (byte)input.gun > (byte)Gun.Launcher)
            {
                input = default;
                return;
            }
            input.move = Mathf.Clamp(input.move, -1, 1);
            input.aim.Normalize();
        }

        protected override void ModifyExtrapolatedInput(ref FighterInput input)
        {
            input.jump = false;
            input.fire = false;
        }

        protected override void Simulate(FighterInput input, ref FighterMotion state, float delta)
        {
            if (!state.canMove)
                return;
            if (input.sequence <= 0 || input.life != state.life)
                input = new FighterInput { aim = state.aim, gun = state.gun };
            map.Move(ref state, input, delta);
        }

        // Called by combat after the server's prediction tick. The opponent is rendered on the relay timeline.
        internal double OpponentHistoryTick(double fallback)
        {
            if (lastVerifiedTick is not ulong tick)
                return fallback;
            var world = predictionManager;
            double viewTick = world.GetLagCompensationTick(owner, tick) - world.GetLagCompensationRelayOffset(owner, tick);
            return world.TryGetColliderRollbackTick(Math.Max(0, viewTick), out double historyTick) ? historyTick : fallback;
        }

        protected override FighterMotion Interpolate(FighterMotion from, FighterMotion to, float t)
        {
            if (from.life == to.life)
                to.position = Vector2.Lerp(from.position, to.position, t);
            return to;
        }
    }
}
