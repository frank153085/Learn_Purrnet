#if ARENA_DEV || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    // Aggregate within one process tick. Buffer value types so CSV formatting is outside measurement.
    sealed class ArenaRoomSamples : IDisposable
    {
        struct Totals { public long elapsed; public int calls, count; }
        readonly Dictionary<(ulong number,int room,int gen,ushort game,string stage), Totals> tick = new();
        readonly Dictionary<string,int> names = new();
        readonly List<string> stages = new();
        BinaryWriter samples;
        readonly StreamWriter scenes;
        readonly string folder;
        readonly bool detail, storm;
        readonly Func<ulong> clock;
        public bool active;
        public ArenaRoomSamples(string folder, bool detail, bool storm, Func<ulong> clock)
        {
            this.folder = folder;
            this.clock = clock;
            this.detail = detail;
            this.storm = storm;
            scenes = File.CreateText(Path.Combine(folder,"scenes.csv"));
            scenes.WriteLine("wall_s,tick,room,generation,game,event,async_ms,scenes,rss_bytes");
            if (detail)
            {
                samples = new BinaryWriter(new FileStream(Path.Combine(folder,"room-ticks.tmp"),FileMode.Create,FileAccess.Write,FileShare.Read,65536));
                RoomTiming.Sample = Record;
            }
            RoomTiming.SceneEvent = SceneEvent;
        }
        void Record(int room,int gen,ushort game,string stage,long elapsed,int count)
        {
            if (!active || room == 0) return;
            var key = (clock(),room,gen,game,stage);
            tick.TryGetValue(key,out var value);
            value.elapsed += elapsed;
            value.calls++;
            value.count += count;
            tick[key] = value;
        }
        void SceneEvent(int room,int gen,ushort game,string name,double seconds)
        {
            long bytes = 0;
            if (storm) bytes=ArenaProcessMemory.WorkingSet();
            scenes.WriteLine(FormattableString.Invariant($"{Time.realtimeSinceStartupAsDouble:F6},{clock()},{room},{gen},{game},{name},{seconds*1000:F3},{UnityEngine.SceneManagement.SceneManager.sceneCount},{bytes}"));
            scenes.Flush();
        }
        public void EndTick()
        {
            foreach (var pair in tick)
            {
                var (number,room,gen,game,stage) = pair.Key;
                var v = pair.Value;
                if (!names.TryGetValue(stage,out int index))
                { index=stages.Count; names.Add(stage,index); stages.Add(stage); }
                samples.Write(number); samples.Write(room); samples.Write(gen); samples.Write(game);
                samples.Write(index); samples.Write(v.elapsed); samples.Write(v.calls); samples.Write(v.count);
            }
            tick.Clear();
        }
        public void Save()
        {
            active = false;
            if (!detail) return;
            using var writer = File.CreateText(Path.Combine(folder,"room-ticks.csv"));
            writer.WriteLine("tick,room,generation,game,stage,microseconds,calls,units");
            EndTick();
            samples.Dispose(); samples=null;
            string path=Path.Combine(folder,"room-ticks.tmp");
            using(var input=new BinaryReader(File.OpenRead(path)))
                while(input.BaseStream.Position<input.BaseStream.Length)
                    writer.WriteLine(FormattableString.Invariant($"{input.ReadUInt64()},{input.ReadInt32()},{input.ReadInt32()},{input.ReadUInt16()},{stages[input.ReadInt32()]},{input.ReadInt64()*1e6/Stopwatch.Frequency:F3},{input.ReadInt32()},{input.ReadInt32()}"));
            File.Delete(path);
        }
        public void Dispose()
        {
            if (detail) RoomTiming.Sample = null;
            RoomTiming.SceneEvent = null;
            samples?.Dispose();
            scenes.Dispose();
        }
    }
}
#endif
