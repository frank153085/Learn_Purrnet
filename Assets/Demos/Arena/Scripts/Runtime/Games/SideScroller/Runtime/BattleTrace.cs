#if UNITY_EDITOR || ARENA_DEV
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using PurrNet.Packing;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    sealed class BattleTrace
    {
        const int Capacity = 300;
        readonly Queue<TraceTick> frames = new Queue<TraceTick>(Capacity);
        readonly Queue<PredictionSample> clients = new Queue<PredictionSample>(Capacity * 2);
        readonly ArenaMap map;
        TraceTick next;
        int initialSerial;
        public BattleTrace(ArenaMap map) => this.map = map;
        public void Clear() { frames.Clear(); clients.Clear(); next = null; }

        public void Sample(PredictionSample sample)
        {
            if (clients.Count == Capacity * 2) clients.Dequeue();
            clients.Enqueue(sample);
        }

        public void Begin(MatchState state, BattleFrame frame, float delta)
        {
            initialSerial = state.effectSerial;
            next = new TraceTick {
                tick = frame.tick, gameTick = state.gameTick, paused = state.debugPaused, delta = delta,
                checkpoint = TracePacking.Encode(state),
                initialPoses = TracePacking.Pair(map.motors[0].beforeMotion, map.motors[1].beforeMotion),
                inputs = TracePacking.Pair(frame.input[0], frame.input[1]),
                firstSequence = frame.input[0].sequence, secondSequence = frame.input[1].sequence
            };
        }

        public void End(MatchState state, BattleFrame frame)
        {
            next.hit0 = frame.historicHit[0];
            next.hit1 = frame.historicHit[1];
            next.firstPosition = frame.motion[0].position;
            next.secondPosition = frame.motion[1].position;
            next.gate = state.gateOpen;
            next.phase = state.phase.ToString();
            next.key = TracePacking.Key(state, frame);
            next.enemyCount = state.enemies.Count;
            next.rocketCount = state.rockets.Count;
            next.effectCount = state.effects.Count;
            next.enemyBytes = TracePacking.Bytes(state.enemies);
            next.rocketBytes = TracePacking.Bytes(state.rockets);
            next.effectBytes = TracePacking.Bytes(state.effects);
            long start = Stopwatch.GetTimestamp();
            var copy = state.Duplicate();
            next.duplicateTimerTicks = Stopwatch.GetTimestamp() - start;
            copy.Dispose();
            var cues = new StringBuilder();
            for (int i = 0; i < state.effects.Count; i++)
            {
                var e = state.effects[i];
                if (e.serial > initialSerial)
                    cues.Append($"{e.serial} {e.kind} seat={e.slot} seq={e.sequence} target={e.id}\n");
            }
            next.events = cues.ToString();
            if (frames.Count == Capacity) frames.Dequeue();
            frames.Enqueue(next);
        }

        public string Export()
        {
            if (frames.Count == 0) throw new InvalidOperationException("No recorded gameplay tick");
            var file = BattleTraceFile.Header(map);
            file.room = map.match.currentState.room;
            file.generation = map.match.currentState.generation;
            file.frames = frames.ToArray();
            file.clients = clients.ToArray();
            return file.Write();
        }

        public string Replay(string path)
        {
            var file = JsonUtility.FromJson<BattleTraceFile>(File.ReadAllText(path));
            var local = BattleTraceFile.Header(map);
            if (file.schema != 1 || file.map != local.map || file.geometry != local.geometry || file.rules != local.rules)
                return "incompatible trace/map/rules";
            var frames = file.frames;
            if (frames == null || frames.Length == 0) return "empty trace";
            var frame = new BattleFrame { replay = true };
            var simulation = new WeaponSimulation(map, frame);
            TracePacking.ReadPair(frames[0].initialPoses, frame.motion);
            using var pack = BitPackerPool.Get(Convert.FromBase64String(frames[0].checkpoint));
            MatchState state = default;
            Packer<MatchState>.Read(pack, ref state);
            try
            {
                foreach (var recorded in frames)
                {
                    frame.tick = recorded.tick;
                    frame.historicHit[0] = recorded.hit0;
                    frame.historicHit[1] = recorded.hit1;
                    state.gameTick = recorded.gameTick;
                    state.debugPaused = recorded.paused;
                    TracePacking.ReadPair(recorded.inputs, frame.input);
                    for (int i = 0; i < 2; i++)
                        ArenaPredictedMotor.AdvanceMotion(map, i, state, frame.input[i], ref frame.motion[i], recorded.delta);
                    map.match.SimulateBattle(ref state, recorded.delta, frame, simulation);
                    string actual = TracePacking.Key(state, frame);
                    if (actual != recorded.key)
                        return $"first divergence room={file.room} generation={file.generation} tick={frame.tick} seq={recorded.firstSequence}/{recorded.secondSequence} expected={recorded.key} actual={actual}";
                }
                return $"replay ok room={file.room} generation={file.generation} ticks={frames.Length}";
            }
            finally { state.Dispose(); }
        }
    }
}
#endif
