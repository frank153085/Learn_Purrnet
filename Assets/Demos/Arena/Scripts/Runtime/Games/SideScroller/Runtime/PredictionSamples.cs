using System;
using PurrNet.Packing;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    [Serializable]
    public struct PredictionSample : IPackedAuto, IRoomCommand
    {
        public int room, generation, slot, sequence, life, confirmedShot;
        public int Room => room;
        public int Generation => generation;
        public ulong tick;
        public Vector2 predicted, confirmed;
        public bool matched, presented;
        public Cue cue;
    }

#if UNITY_EDITOR || ARENA_DEV
    sealed class PredictionSamples
    {
        readonly FighterMotion[] poses = new FighterMotion[256];
        ulong last;
        public void Remember(FighterMotion motion) => poses[(uint)motion.sequence % poses.Length] = motion;

        public void Presented(ArenaPredictedMotor motor, CombatEffect cue)
        {
            var state = motor.map.match.Confirmed;
            if (!state.tracing || motor.isServer || cue.sequence <= 0 || cue.slot != motor.slot) return;
            var pose = poses[(uint)cue.sequence % poses.Length];
            motor.predictionManager.networkManager.SendToServer(new PredictionSample {
                room = state.room, generation = state.generation, slot = motor.slot, tick = motor.lastVerifiedTick ?? 0,
                sequence = cue.sequence, confirmedShot = state.Get(motor.slot).lastShot, life = pose.life,
                predicted = pose.position, confirmed = motor.ConfirmedMotion.position, matched = pose.sequence == cue.sequence, presented = true, cue = cue.kind
            });
        }

        public void Publish(ArenaPredictedMotor motor)
        {
            if (!motor.predictionManager || motor.isServer || !motor.isOwner) return;
            if (!motor.TryGetLatestVerifiedState(out ulong tick, out var motion) || tick <= last) return;
            var state = motor.map.match.Confirmed;
            if (state.room == 0 || (!state.tracing && tick - last < 15)) return;
            last = tick;
            var prediction = poses[(uint)motion.sequence % poses.Length];
            motor.predictionManager.networkManager.SendToServer(new PredictionSample {
                room = state.room, generation = state.generation, slot = motor.slot, tick = tick,
                sequence = motion.sequence, life = motion.life, predicted = prediction.position,
                confirmed = motion.position, confirmedShot = state.Get(motor.slot).lastShot,
                matched = motion.sequence > 0 && prediction.sequence == motion.sequence && prediction.life == motion.life
            }, PurrNet.Transports.Channel.Unreliable);
        }
    }
#endif
}
