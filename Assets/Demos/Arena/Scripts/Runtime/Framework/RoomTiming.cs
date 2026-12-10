using System;
using System.Diagnostics;

namespace LearnPurrnet.Arena
{
    // Values are Stopwatch ticks. Count is work performed (queries, actors, or calls).
    public static class RoomTiming
    {
        public delegate void Sink(int room, int generation, ushort game, string stage, long elapsed, int count);
        public static Sink Sample;
        public static Action<int, int, ushort, long> SnapshotPrepared;
        public static Action<int, int, ushort, string, double> SceneEvent;
        public static long Start() => Sample == null ? 0 : Stopwatch.GetTimestamp();
        public static void End(int room, int generation, ushort game, string stage, long start, int count = 1)
        {
            if (start != 0) Sample?.Invoke(room, generation, game, stage, Stopwatch.GetTimestamp() - start, count);
        }
    }
}
