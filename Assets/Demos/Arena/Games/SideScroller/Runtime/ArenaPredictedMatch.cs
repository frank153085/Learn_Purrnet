using PurrNet.Pooling;
using PurrNet.Prediction;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    [RequireComponent(typeof(ArenaMap))]
    public sealed partial class ArenaPredictedMatch : PredictedIdentity<MatchState>
    {
        ArenaMap arena;
        ArenaMap Map => arena ? arena : arena = GetComponent<ArenaMap>();
        ArenaRules Rules => Map.rules;
        WeaponSimulation weapons;
        EnemyWave wave;
        readonly BattleFrame live = new BattleFrame();
        WeaponSimulation Weapons => weapons ??= new WeaponSimulation(Map, live);
        EnemyWave Wave => wave ??= new EnemyWave(Map);
        public bool practice;

        protected override MatchState GetInitialState() => new MatchState
        {
            winner = -1, phase = practice ? Phase.Playing : Phase.Waiting,
            first = Spawn(default), second = Spawn(default),
            enemies = DisposableList<EnemyState>.Create(3),
            rockets = DisposableList<RocketState>.Create(4), effects = DisposableList<CombatEffect>.Create(16)
        };

        FighterVitals Spawn(FighterVitals previous, ulong tick = 0) => new FighterVitals
        {
            life = previous.life + 1, score = previous.score, lastShot = previous.lastShot,
            health = Rules.health, ammo = Rules.rocketsPerLife, protection = practice ? 0 : Rules.protectionSeconds,
            born = tick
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
            if (state.phase == Phase.Waiting || !CanAdvance || Map.RoundStopped) return;
            try { AdvanceTick(ref state, delta); }
            catch (System.Exception error) when (Map.round != null) { Map.round.ReportFailure(error); }
        }

        void AdvanceTick(ref MatchState state, float delta)
        {
            live.Read(Map);
#if UNITY_EDITOR || ARENA_DEV
            stepPending = false;
            if (state.room != 0) state.gameTick++;
            var capture = isServer && state.tracing ? Trace : null;
            capture?.Begin(state, live, delta);
#endif
            SimulateBattle(ref state, delta, live, Weapons);
#if UNITY_EDITOR || ARENA_DEV
            capture?.End(state, live);
#endif
        }

        internal bool CanAdvance => !currentState.debugPaused || (isServer && stepPending);
        internal bool stepPending;
        internal void SimulateBattle(ref MatchState state, float delta, BattleFrame frame, WeaponSimulation simulation)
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

            Advance(ref state.first, delta, frame.tick);
            Advance(ref state.second, delta, frame.tick);
            simulation.FirePlayers(ref state);
            long stamp = RoomTiming.Start();
            int rockets = state.rockets.Count;
            for (int i = rockets - 1; i >= 0; i--)
                simulation.Fly(ref state, i, delta);
            RoomTiming.End(state.room, state.generation, state.GameId, "Projectiles", stamp, rockets);

            if (state.mode == ArenaMode.Coop)
            {
                if (isServer)
                {
                    Wave.UpdateWave(ref state, delta, frame);
                    MatchOutcome.CheckCoop(Map, ref state, frame);
                }
            }
            else if (!practice)
                MatchOutcome.AdvanceDuel(Rules, ref state, delta);
        }

        void Advance(ref FighterVitals fighter, float delta, ulong tick)
        {
            if (fighter.health <= 0)
            {
                fighter.respawn -= delta;
                if (fighter.respawn <= 0)
                    fighter = Spawn(fighter, tick);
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
