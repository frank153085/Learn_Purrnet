#if ARENA_DEV || UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    static class ArenaBenchRun
    {
        static readonly string[] Args = Environment.GetCommandLineArgs();
        public static bool Has(string key) => Array.IndexOf(Args, key) >= 0;
        public static string Get(string key, string fallback = null)
        {
            int index = Array.IndexOf(Args, key);
            return index >= 0 && index + 1 < Args.Length ? Args[index + 1] : fallback;
        }
        public static int Number(string key, int fallback) => int.TryParse(Get(key), out int n) ? n : fallback;
        public static string Profile => Get("-arena-profile", "Capacity");
        public static void Fingerprint(string folder, string name)
        {
            File.WriteAllLines(Path.Combine(folder, name), new[] {
                "build=" + Application.buildGUID, "version=" + Application.version,
                "unity=" + Application.unityVersion, "cpu=" + SystemInfo.processorType,
                $"threads={SystemInfo.processorCount} memory_mib={SystemInfo.systemMemorySize}",
                "os=" + SystemInfo.operatingSystem, "profile=" + Profile,
                "arguments=" + string.Join(" ", Args.Skip(1))
            });
        }
    }
}
#endif
