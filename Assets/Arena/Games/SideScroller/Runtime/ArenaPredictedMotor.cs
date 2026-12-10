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
        PredictedEvent<CombatEffect> shotFeedback;
        internal PredictedEvent<CombatEffect> LocalShot =>
            shotFeedback ??= new PredictedEvent<CombatEffect>(predictionManager, this);

        protected override FighterMotion GetInitialState() => map.SpawnMotion(slot, 1);

#if ARENA_SMOKE
        internal Func<FighterInput, FighterInput> testWireInput;
#endif
        protected override void GetFinalInput(ref FighterInput input)
        {
            input = readInput != null ? readInput() : default;
            input.life = currentState.life;
            input.room = map.match.currentState.room;
            input.generation = map.match.currentState.generation;
#if ARENA_SMOKE
            if (testWireInput != null) input = testWireInput(input);
#endif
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

        internal FighterMotion ConfirmedMotion => isServer ? currentState :
            TryGetLatestVerifiedState(out _, out var motion) ? motion : default;

        static readonly Vector3 HurtSize = new Vector3(.67f, 1.91f, .65f);
        internal static Bounds HurtBounds(Vector2 feet) => new Bounds((Vector3)feet + Vector3.up * (HurtSize.y * .5f), HurtSize);
        PurrNet.Modules.RollbackModule history;
        BoxCollider hitbox;
        internal bool hasHitHistory => history != null;

        protected override void Simulate(FighterInput input, ref FighterMotion state, float delta)
        {
            if (map.RoundStopped) return;
            try { SimulateMotion(input, ref state, delta); }
            catch (Exception error) when (map.round != null) { map.round.ReportFailure(error); }
        }

        void SimulateMotion(FighterInput input, ref FighterMotion state, float delta)
        {
            var match = map.match.currentState;
            beforeMotion = state;
            if (!map.match.CanAdvance) return;
            AdvanceMotion(map, slot, match, input, ref state, delta);
#if UNITY_EDITOR || ARENA_DEV
            if (!isServer && isOwner && !predictionManager.isReplaying && match.tracing && state.sequence > 0)
                samples.Remember(state);
#endif
            TrackHitbox(state, match.Get(slot));
        }

        internal FighterMotion beforeMotion;
#if UNITY_EDITOR || ARENA_DEV
        internal readonly PredictionSamples samples = new PredictionSamples();
#endif
        internal static void AdvanceMotion(ArenaMap map, int slot, MatchState match, FighterInput input, ref FighterMotion state, float delta)
        {
            var fighter = match.Get(slot);
            if (fighter.life != 0 && fighter.life != state.life)
                state = map.SpawnMotion(slot, fighter.life);
            state.canMove = match.phase == Phase.Playing && fighter.health > 0 && !(map.match.practice && slot == 1);
            if (state.canMove)
            {
                if (input.sequence <= 0 || input.life != state.life || input.room != match.room || input.generation != match.generation)
                    input = new FighterInput { aim = state.aim, gun = state.gun };
                if (input.sequence > 0) state.sequence = input.sequence;
                SideScrollerMovement.Move(map, ref state, input, delta, match.gateOpen);
            }
            else
                state.moving = false;
        }

        void TrackHitbox(FighterMotion state, FighterVitals fighter)
        {
            // Clients predict contact against their local pose. The server queries recorded collider poses.
            if (!isServer || map.match.practice)
                return;
            if (history == null && predictionManager.lagCompensation.module is { } module)
            {
                hitbox = gameObject.AddComponent<BoxCollider>();
                gameObject.layer = ArenaMap.FighterLayer + slot;
                hitbox.size = HurtSize;
                hitbox.center = Vector3.up * (HurtSize.y * .5f);
                history = module;
                history.Register(hitbox, .3f);
            }
            transform.position = state.position;
            if (hitbox)
                hitbox.enabled = fighter.health > 0;
        }

#if UNITY_EDITOR || ARENA_DEV
        void LateUpdate() => samples.Publish(this);
#endif
        protected override void OnDestroy()
        {
            if (hitbox)
                history?.Unregister(hitbox);
            base.OnDestroy();
        }

        protected override FighterMotion Interpolate(FighterMotion from, FighterMotion to, float t)
        {
            if (from.life == to.life)
                to.position = Vector2.Lerp(from.position, to.position, t);
            return to;
        }
    }
}
