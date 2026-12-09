#if UNITY_EDITOR || ARENA_DEV
using System;
using System.IO;
using PurrNet;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    public sealed partial class ShooterGame : IGameDebugControl
    {
        RoundContext debugRound;
        readonly PredictionSample[] peers = new PredictionSample[2];
        string exported;
        public int GameTick => map.match.currentState.gameTick;
        public bool Recording => map.match.currentState.tracing;
        public bool Paused => map.match.currentState.debugPaused;

        void BindDebugger(RoundContext round)
        {
            debugRound = round;
            round.Subscribe<PredictionSample>(Observe);
            if (RoomTiming.Sample != null)
            {
                var manager = map.match.predictionManager;
                ushort game = mode == ArenaMode.Coop ? Coop : Duel;
                manager.stageMeasured = (stage, ticks) => RoomTiming.Sample?.Invoke(round.room, round.generation, game, stage, ticks, 1);
                round.Closing += () => manager.stageMeasured = null;
            }
        }

        void Observe(PlayerID sender, PredictionSample sample, bool server)
        {
            int slot = debugRound.seats.Find(sender);
            if (!server || !debugRound.Active || sample.room != debugRound.room || sample.generation != debugRound.generation ||
                slot < 0 || sample.slot != slot) return;
            if (!sample.presented)
            {
                if (sample.tick <= peers[slot].tick) return;
                peers[slot] = sample;
            }
            if (Recording) map.match.Trace.Sample(sample);
        }

        public string Describe()
        {
            var state = map.match.currentState;
            string Seat(int i) => $"Seat {i}  confirmed tick {peers[i].tick}  seq {peers[i].sequence}  " +
                (peers[i].matched ? $"correction {Vector2.Distance(peers[i].confirmed, peers[i].predicted):F4} m" : "—");
            return $"{Seat(0)}\n{Seat(1)}\n{Status}   rockets {state.rockets.Count}   enemies {state.LivingEnemies}   cues {state.effectSerial}";
        }

        public string Execute(DebugAction action)
        {
            ref var state = ref map.match.currentState;
            switch (action)
            {
                case DebugAction.Pause: state.debugPaused = true; return "paused";
                case DebugAction.Step:
                    if (!Paused || map.match.stepPending) return "rejected";
                    map.match.stepPending = true;
                    return "step";
                case DebugAction.Resume:
                    map.match.stepPending = false;
                    state.debugPaused = false;
                    return "running";
                case DebugAction.Record:
                    if (Recording) return "already recording";
                    map.match.Trace.Clear();
                    state.tracing = true;
                    return "recording";
                case DebugAction.Export:
                    if (!Recording) return "no active capture";
                    exported = map.match.Trace.Export();
                    state.tracing = false;
                    return exported;
                case DebugAction.Replay:
                    string path = exported ?? BattleTraceFile.Option("-arena-replay");
                    if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "no exported capture";
                    return map.match.Trace.Replay(path);
                default: return "unsupported";
            }
        }
    }

    public sealed partial class ArenaPredictedMatch
    {
        BattleTrace trace;
        internal BattleTrace Trace => trace ??= new BattleTrace(Map);
    }
}
#endif
