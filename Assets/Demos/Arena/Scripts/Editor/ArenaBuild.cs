using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Editor
{
    public sealed class ArenaBuild : IProcessSceneWithReport, IPreprocessBuildWithReport
    {
        internal const string Root = "Assets/Demos/Arena/";
        internal const string Scenes = Root + "Scenes/";
        internal const string Lobby = Scenes + "ArenaLobby.unity";
        internal const string Rules = Root + "MatchRules.asset";
        static readonly string[] TestResources = { "Assets/Resources/PerformanceTestRunInfo.json",
                                                   "Assets/Resources/PerformanceTestRunSettings.json" };
        static string[] generatedResources = Array.Empty<string>();
        public int callbackOrder => 1;

        public void OnPreprocessBuild(BuildReport report)
        {
            // Unity Performance Testing 3.x creates these in its order-0 callback for every build.
            if (Path.GetFileName(report.summary.outputPath) != "ArenaServer.exe")
                return;
            foreach (var path in generatedResources)
                if (File.Exists(path))
                    File.Delete(path);
            AssetDatabase.Refresh();
        }

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report == null) return;
            bool server = Path.GetFileName(report.summary.outputPath) == "ArenaServer.exe";
            foreach (var root in scene.GetRootGameObjects())
            {
                if (!root) continue;
                if (server && root.TryGetComponent<ArenaLobby>(out var lobby) && lobby.lobbyCamera)
                    UnityEngine.Object.DestroyImmediate(lobby.lobbyCamera.gameObject);
                if (!server && root.TryGetComponent<ArenaMap>(out var map) && !map.match.practice)
                    root.AddComponent<ShooterViewAssets>().prefab = ShooterViewAssets.EditorPrefab();
            }
        }
        [MenuItem("Arena/Build Windows client and server")]
        public static void Windows() => Pair("Builds/Arena", false);
        [MenuItem("Arena/Build Windows development client and server")]
        public static void Development() => Pair("Builds/ArenaDev", true);
        [MenuItem("Arena/Build Windows allocation profiling server")]
        public static void AllocationProfile() =>
            Build("Builds/ArenaProfile/Server/ArenaServer.exe", "ARENA_DEV", "ARENA_ALLOCATION_PROFILE");
        static void Pair(string folder, bool dev)
        {
            string[] flags = dev ? new[] { "ARENA_DEV" } : Array.Empty<string>();
            Build(folder + "/Client/Arena.exe", flags);
            Build(folder + "/Server/ArenaServer.exe", flags);
            File.WriteAllText(folder + "/StartServer.cmd",
                              "@echo off\r\ncd /d \"%~dp0Server\"\r\nArenaServer.exe -arena-server -arena-port 5130 " +
                                  "-batchmode -nographics -logFile ArenaServer.log %*\r\n");
            File.WriteAllText(folder + "/StartClient.cmd",
                              "@echo off\r\nstart \"\" \"%~dp0Client\\Arena.exe\" -arena-port 5130 %*\r\n");
            File.WriteAllText(folder + "/Server/StartServer.cmd",
                              "@echo off\r\ncd /d \"%~dp0\"\r\nArenaServer.exe -arena-server -batchmode -nographics " +
                                  "-logFile ArenaServer.log %*\r\n");
        }
        internal static string[] GetScenes(bool development, bool server)
        {
            var scenes = ArenaCatalog.Create(development).Games.Select(g => g.scenePath).Prepend(Lobby);
            if (!server)
                scenes = scenes.Append(RangeSession.Path);
            return scenes.Distinct().ToArray();
        }

        public static void Build(string path, params string[] defines)
        {
            var allowed = new[] { "Arena.Rooms", "PurrNet.Runtime" };
            var lobbyAssembly = typeof(ArenaLobby).Assembly;
            var dependencies = lobbyAssembly.GetReferencedAssemblies().Select(reference => reference.Name).ToArray();
            if (lobbyAssembly.GetName().Name != "Arena.Lobby" ||
                dependencies.Any(name => (name.StartsWith("Arena.") || name.StartsWith("PurrNet")) && !allowed.Contains(name)))
                throw new BuildFailedException("Unexpected lobby dependencies: " + string.Join(", ", dependencies));
            Debug.Log("Arena.Lobby assembly references: " + string.Join(", ", dependencies));
            bool server = Path.GetFileName(path) == "ArenaServer.exe";
            bool development = defines.Contains("ARENA_DEV");
            var scenes = GetScenes(development, server);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            generatedResources = server ? TestResources.Where(p => !File.Exists(p)).ToArray() : Array.Empty<string>();
            var options = BuildOptions.DetailedBuildReport | BuildOptions.CleanBuildCache;
            if (defines.Contains("ARENA_ALLOCATION_PROFILE"))
                options |= BuildOptions.Development;
            BuildReport report;
            try
            {
                report = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = scenes, locationPathName = path,
                                                                            target = BuildTarget.StandaloneWindows64,
                                                                            extraScriptingDefines = defines,
                                                                            options = options });
            }
            finally
            {
                generatedResources = Array.Empty<string>();
            }
            if (report.summary.result != BuildResult.Succeeded)
                throw new Exception("Arena build failed: " + path);
            var paths = report.packedAssets.SelectMany(a => a.contents)
                            .Select(c => c.sourceAssetPath)
                            .Where(s => !string.IsNullOrEmpty(s))
                            .Distinct()
                            .OrderBy(s => s)
                            .ToArray();
            if (!paths.Contains(Rules))
                throw new Exception("Unity build report has no packed Arena rules: " + path);
            var manifest = scenes.Concat(paths).Distinct().ToArray();
            foreach (var definition in ArenaCatalog.Create(true).Games)
            {
                bool expected = scenes.Contains(definition.scenePath);
                if (manifest.Contains(definition.scenePath) != expected)
                    throw new Exception("Unexpected gameplay scene in build: " + definition.scenePath);
            }
            File.WriteAllLines(Path.Combine(Path.GetDirectoryName(path), "PackedAssets.txt"), manifest);
            if (server)
            {
                var invalid =
                    paths
                        .Where(s => s.StartsWith(Root + "Prefabs/") || s.StartsWith(Root + "Materials/") ||
                                    s.StartsWith(Root + "Audio/") || s.StartsWith("Assets/RawRes/") ||
                                    s == RangeSession.Path ||
                                    TestResources.Contains(s))
                        .ToArray();
                if (invalid.Length > 0)
                    throw new Exception("Server contains presentation assets: " + string.Join(", ", invalid));
            }
            Debug.Log($"ARENA BUILD OK {path}");
        }
    }
}
