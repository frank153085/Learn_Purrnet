#if ARENA_DEV || UNITY_EDITOR
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LearnPurrnet.Arena.Tests
{
    static class ArenaProcessMemory
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [StructLayout(LayoutKind.Sequential)]
        struct Counters
        {
            public uint size, faults;
            public UIntPtr peak, working, peakPaged, paged, peakNonpaged, nonpaged, pagefile, peakPagefile;
        }
        [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
        [DllImport("psapi", SetLastError = true)]
        static extern bool GetProcessMemoryInfo(IntPtr process, ref Counters counters, uint size);
        static readonly uint Size=(uint)Marshal.SizeOf(typeof(Counters));
#endif
        public static long WorkingSet()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            var counters=new Counters { size=Size };
            if(!GetProcessMemoryInfo(GetCurrentProcess(),ref counters,Size))throw new Win32Exception(Marshal.GetLastWin32Error());
            return (long)counters.working.ToUInt64();
#else
            using var process=Process.GetCurrentProcess();
            return process.WorkingSet64;
#endif
        }
    }
}
#endif
