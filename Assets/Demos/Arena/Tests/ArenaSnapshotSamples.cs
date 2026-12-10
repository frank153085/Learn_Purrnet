#if ARENA_DEV || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using PurrNet.Packing;
using PurrNet.Pooling;

namespace LearnPurrnet.Arena.Tests
{
    // The wrappers delegate to the registered PurrNet writers. Count only calls inside the
    // actual PredictionManager snapshot preparation interval on the Unity main thread.
    internal sealed class ArenaSnapshotSamples : IDisposable
    {
        readonly List<(long start, long elapsed, string stage, int bits)> writes = new(32);
        readonly List<Action> restore = new(3);
        internal ArenaSnapshotSamples()
        {
            Wrap<EnemyState>("PackEnemies");
            Wrap<RocketState>("PackRockets");
            Wrap<CombatEffect>("PackEffects");
            RoomTiming.SnapshotPrepared += Flush;
        }

        void Wrap<T>(string stage)
        {
            var full = Packer<DisposableList<T>>.WriteFunc;
            var delta = DeltaPacker<DisposableList<T>>.WriteFunc;
            Packer<DisposableList<T>>.WriteFunc = (packer, value) =>
            {
                int bits = packer.positionInBits;
                long start = Stopwatch.GetTimestamp();
                full(packer, value);
                writes.Add((start, Stopwatch.GetTimestamp()-start, stage, packer.positionInBits-bits));
            };
            DeltaPacker<DisposableList<T>>.WriteFunc = (packer, baseline, value) =>
            {
                int bits = packer.positionInBits;
                long start = Stopwatch.GetTimestamp();
                bool changed = delta(packer, baseline, value);
                writes.Add((start, Stopwatch.GetTimestamp()-start, stage, packer.positionInBits-bits));
                return changed;
            };
            restore.Add(() =>
            {
                Packer<DisposableList<T>>.WriteFunc = full;
                DeltaPacker<DisposableList<T>>.WriteFunc = delta;
            });
        }

        void Flush(int room, int generation, ushort game, long since)
        {
            foreach (var write in writes)
                if (write.start >= since)
                    RoomTiming.Sample?.Invoke(room, generation, game, write.stage, write.elapsed, write.bits);
            writes.Clear();
        }

        public void Dispose()
        {
            RoomTiming.SnapshotPrepared -= Flush;
            foreach (var reset in restore) reset();
        }
    }
}
#endif
