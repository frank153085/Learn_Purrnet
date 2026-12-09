using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace LearnPurrnet.Arena.Editor
{
    public static class ArenaBuild
    {
        public static readonly string[] Scenes = { "Assets/Arena/Scenes/ArenaLobby.unity",
                                                   "Assets/Arena/Scenes/DuelMap.unity",
                                                   "Assets/Arena/Scenes/WeaponRange.unity" };
        [MenuItem("Arena/Build Windows client and server")]
        public static void Windows()
        {
            Build("Builds/Arena/Client/Arena.exe");
            Build("Builds/Arena/Server/ArenaServer.exe");
            File.WriteAllText("Builds/Arena/Server/StartServer.cmd",
                              "@echo off\r\ncd /d \"%~dp0\"\r\nArenaServer.exe -arena-server -batchmode " +
                              "-nographics -logFile ArenaServer.log %*\r\n");
        }
        public static void Build(string path, params string[] defines)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var report =
                BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = Scenes, locationPathName = path,
                                                                   target = BuildTarget.StandaloneWindows64,
                                                                   extraScriptingDefines = defines });
            if (report.summary.result != BuildResult.Succeeded)
                throw new Exception("Arena build failed: " + report.summary.result);
            Debug.Log($"ARENA BUILD OK {path}");
        }
    }
}
