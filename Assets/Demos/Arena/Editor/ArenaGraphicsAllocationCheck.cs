using System;
using System.Collections.Generic;
using System.IO;
using UnityEditorInternal;
using UnityEngine;

namespace LearnPurrnet.Arena.Editor
{
    public static class ArenaGraphicsAllocationCheck
    {
        public static void Run()
        {
            string folder=Environment.GetEnvironmentVariable("ARENA_GRAPHICS_RESULTS");
            var captures = Directory.GetFiles(folder,"alloc.raw",SearchOption.AllDirectories);
            if (captures.Length != 2) throw new Exception("Expected both graphical captures in "+folder);
            foreach (var file in captures)
                Read(file);
        }
        static void Read(string path)
        {
            if (!ProfilerDriver.LoadProfile(path,false)) throw new Exception("Cannot load "+path);
            var categories=new HashSet<string>();
            using var output=File.CreateText(Path.Combine(Path.GetDirectoryName(path),"effect-allocations.csv"));
            output.WriteLine("frame,effect,gc_bytes");
            long total=0;
            for (int frame=ProfilerDriver.firstFrameIndex;frame<=ProfilerDriver.lastFrameIndex;frame++)
            {
                using var data=ProfilerDriver.GetRawFrameDataView(frame,0);
                if (!data.valid) continue;
                int allocation=data.GetMarkerId("GC.Alloc");
                for (int i=0;i<data.sampleCount;i++)
                {
                    string name=data.GetSampleName(i);
                    if (!name.StartsWith("ArenaFX.",StringComparison.Ordinal)) continue;
                    int end=i+data.GetSampleChildrenCountRecursive(i);
                    long bytes=0;
                    for (int child=i+1;child<=end;child++)
                        if (data.GetSampleMarkerId(child)==allocation && data.GetSampleMetadataCount(child)>0)
                            bytes+=data.GetSampleMetadataAsLong(child,0);
                    string category=name.Substring("ArenaFX.".Length);
                    categories.Add(category);
                    output.WriteLine($"{frame},{category},{bytes}");
                    total+=bytes;
                    i=end;
                }
            }
            if (categories.Count!=5) throw new Exception($"Incomplete effect sample markers in {path}: {string.Join(",",categories)}");
            Debug.Log($"GRAPHICS ALLOC PASS {path} attributed bytes={total}");
        }
    }
}
