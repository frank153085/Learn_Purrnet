using PurrNet.Pooling;
using PurrNet.Prediction;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    [RequireComponent(typeof(ArenaMap))]
    public sealed class ArenaPredictedMatch : PredictedIdentity<MatchState>
    {
        ArenaMap arena;
        ArenaMap Map => arena ? arena : arena = GetComponent<ArenaMap>();
        ArenaRules Rules => Map.rules;
        WeaponSimulation weapons;
        EnemyWave wave;
        WeaponSimulation Weapons => weapons ??= new WeaponSimulation(Map);
        EnemyWave Wave => wave ??= new EnemyWave(Map);
        public bool practice;

        protected override MatchState GetInitialState() => new MatchState
        {
            winner = -1, phase = practice ? Phase.Playing : Phase.Waiting,
            first = Spawn(default), second = Spawn(default),
            enemies = DisposableList<EnemyState>.Create(3),
            rockets = DisposableList<RocketState>.Create(4), effects = DisposableList<CombatEffect>.Create(16)
        };

        FighterVitals Spawn(FighterVitals previous) => new FighterVitals
        {
            life = previous.life + 1, score = previous.score, lastShot = previous.lastShot,
            health = Rules.health, ammo = Rules.rocketsPerLife, protection = practice ? 0 : Rules.protectionSeconds,
            born = predictionManager ? predictionManager.localTickInContext : 0
        };

        internal void Begin(int room, int generation, ArenaMode mode)
        {
            currentState.room = room;
            currentState.generation = generation;
            currentState.mode = mode;
            if (mode == ArenaMode.Coop) Wave.StartWave(ref currentState);
            currentState.phase = Phase.Countdown;
            currentState.clock = 3;
        }

        internal void Forfeit(int winner) => MatchOutcome.Finish(ref currentState, winner);

        // Both motors have already consumed the inputs for this prediction tick.
        protected override void LateSimulate(ref MatchState state, float delta)
        {
            if (state.phase == Phase.Countdown)
            {
                state.clock -= delta;
                if (state.clock <= 0)
                {
                    state.clock = state.mode == ArenaMode.Coop ? 0 : Rules.roundSeconds;
                    state.phase = Phase.Playing;
                }
                return;
            }
            if (state.phase != Phase.Playing)
                return;

            Advance(ref state.first, delta);
            Advance(ref state.second, delta);
            Weapons.Fire(ref state, ref state.first, 0);
            if (!practice)
                Weapons.Fire(ref state, ref state.second, 1);
            for (int i = state.rockets.Count - 1; i >= 0; i--)
                Weapons.Fly(ref state, i, delta);

            if (state.mode == ArenaMode.Coop)
            {
                if (isServer)
                {
                    Wave.UpdateWave(ref state, delta);
                    MatchOutcome.CheckCoop(Map, ref state);
                }
            }
            else if (!practice)
                MatchOutcome.AdvanceDuel(Rules, ref state, delta);
        }

        void Advance(ref FighterVitals fighter, float delta)
        {
            if (fighter.health <= 0)
            {
                fighter.respawn -= delta;
                if (fighter.respawn <= 0)
                    fighter = Spawn(fighter);
                return;
            }
            fighter.cooldown = Mathf.Max(0, fighter.cooldown - delta);
            fighter.protection = Mathf.Max(0, fighter.protection - delta);
        }

        // Interpolation returns a borrowed view. PurrDiction owns and duplicates the lists in history.
        protected override MatchState Interpolate(MatchState from, MatchState to, float t) => to;

        internal MatchState Confirmed => isServer ? currentState :
            TryGetLatestVerifiedState(out _, out var state) ? state : default;

        public MatchView ConfirmedView()
        {
            var state = Confirmed;
            return new MatchView
            {
                room = state.room, generation = state.generation, mode = state.mode, gateOpen = state.gateOpen,
                remaining = state.mode == ArenaMode.Coop ? state.LivingEnemies : 0, phase = state.phase, clock = state.clock, winner = state.winner,
                first = state.first.WithMotion(Map.motors[0].ConfirmedMotion),
                second = state.second.WithMotion(Map.motors[1].ConfirmedMotion)
            };
        }
    }
}
