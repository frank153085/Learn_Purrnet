#if ARENA_DEV || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Unity.Profiling;
using UnityEngine.LowLevel;

namespace LearnPurrnet.Arena.Tests
{
    sealed class ArenaFrameSamples : IDisposable
    {
        readonly List<(long wall,long bytes,ulong tick,int scenes,long rss,long frameBytes)> samples = new(8192);
        ProfilerRecorder frameAllocations;
        static readonly bool threadCounterWorks = CheckThreadCounter();
        readonly Func<ulong> currentTick;
        readonly bool trackOverlap;
        bool entered;
        long start, allocated;
        struct FrameBegin { }
        struct FrameEnd { }

        static bool CheckThreadCounter()
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            var allocation = new byte[4096];
            long after = GC.GetAllocatedBytesForCurrentThread();
            GC.KeepAlive(allocation);
            return after - before >= allocation.Length;
        }

        public static long ThreadBytes() => threadCounterWorks ? GC.GetAllocatedBytesForCurrentThread() : -1;
        public static long ThreadDelta(long start) => start >= 0 ? ThreadBytes() - start : -1;

        public ArenaFrameSamples(Func<ulong> currentTick, bool trackOverlap)
        {
            this.currentTick = currentTick;
            this.trackOverlap=trackOverlap;
#if ENABLE_PROFILER
            frameAllocations = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
#endif
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            var entries = loop.subSystemList.ToList();
            entries.Insert(0, new PlayerLoopSystem { type = typeof(FrameBegin), updateDelegate = Begin });
            entries.Add(new PlayerLoopSystem { type = typeof(FrameEnd), updateDelegate = End });
            loop.subSystemList = entries.ToArray();
            PlayerLoop.SetPlayerLoop(loop);
        }
        void Begin()
        {
            allocated = ThreadBytes();
            start = Stopwatch.GetTimestamp();
            entered = true;
        }
        void End()
        {
            if(!entered)return;
            long wall=Stopwatch.GetTimestamp()-start, bytes=ThreadDelta(allocated);
            long rss=0;
            if(trackOverlap)rss=ArenaProcessMemory.WorkingSet();
            long frameBytes = frameAllocations.Valid && frameAllocations.Count > 0 ? frameAllocations.LastValue : -1;
            samples.Add((wall,bytes,currentTick(),UnityEngine.SceneManagement.SceneManager.sceneCount,rss,frameBytes));
        }
        public void Dispose()
        {
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            loop.subSystemList = loop.subSystemList.Where(e => e.type != typeof(FrameBegin) && e.type != typeof(FrameEnd)).ToArray();
            PlayerLoop.SetPlayerLoop(loop);
            entered = false;
            if (frameAllocations.Valid) frameAllocations.Dispose();
        }
        public void Write(string folder)
        {
            using var w = File.CreateText(Path.Combine(folder,"main-frames.csv"));
            w.WriteLine("frame,last_tick,wall_ms,main_alloc_bytes,scenes,rss_bytes,unity_frame_alloc_bytes");
            for (int i=0;i<samples.Count;i++)
            {
                var s=samples[i];
                w.WriteLine(FormattableString.Invariant($"{i},{s.tick},{s.wall*1000d/Stopwatch.Frequency:F4},{s.bytes},{s.scenes},{s.rss},{s.frameBytes}"));
            }
        }
    }
}
#endif
