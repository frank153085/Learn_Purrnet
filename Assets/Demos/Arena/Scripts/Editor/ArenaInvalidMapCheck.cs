using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LearnPurrnet.Arena.Editor
{
    public static class ArenaInvalidMapCheck
    {
        // Batch-mode smoke check for isolated projects. Exercise the same selection and
        // preflight as BuildPlayer, without building four extra Windows players.
        public static void RunPreflight()
        {
            if (!AssetDatabase.LoadAssetAtPath<ArenaRules>(ArenaBuild.Rules))
                throw new BuildFailedException($"Missing ArenaRules at {ArenaBuild.Rules}");
            ShooterViewAssets.EditorPrefab();
            foreach (bool development in new[] { false, true })
            foreach (bool server in new[] { false, true })
            {
                var scenes = ArenaBuild.GetScenes(development, server);
                if (scenes.FirstOrDefault() != ArenaBuild.Lobby ||
                    scenes.Contains(RangeSession.Path) != !server ||
                    scenes.Contains(Tokens.TokenTable.Path) != development)
                    throw new BuildFailedException($"Wrong Arena scenes for development={development}, server={server}");
                ArenaBuildPreflight.ValidateScenes(scenes, development);
            }

            var coop = ArenaCatalog.Create(false).Games.Single(g => g.id == ShooterGame.Coop);
            var incomplete = ArenaBuild.GetScenes(false, true).Where(path => path != coop.scenePath).ToArray();
            ExpectRejection(incomplete, coop.scenePath, "missing from build");
            WithInvalidMap(copy => ExpectRejection(new[] { copy }, copy, "ArenaMap.exit"));
            Debug.Log("ARENA PREFLIGHT PASS");
        }

        static void ExpectRejection(string[] scenes, string path, string reason)
        {
            try { ArenaBuildPreflight.ValidateScenes(scenes, false); }
            catch (BuildFailedException error) when (error.Message.Contains(path) && error.Message.Contains(reason))
            {
                Debug.Log("Expected preflight rejection: " + error.Message);
                return;
            }
            throw new Exception($"Preflight accepted {path} despite {reason}");
        }

        public static void Run() => WithInvalidMap(CheckBuildPipeline);

        static void WithInvalidMap(Action<string> check)
        {
            var game = ArenaCatalog.Create(true).Games.Single(g => g.id == ShooterGame.Coop);
            string copy = AssetDatabase.GenerateUniqueAssetPath(ArenaBuild.Scenes + "ValidationCopy.unity");
            if (!AssetDatabase.CopyAsset(game.scenePath, copy)) throw new Exception("Could not copy fixture map");
            try
            {
                var scene = EditorSceneManager.OpenScene(copy, OpenSceneMode.Additive);
                try
                {
                    var map = scene.GetRootGameObjects().Select(o => o.GetComponent<ArenaMap>()).Single(m => m);
                    map.exit = null;
                    EditorSceneManager.MarkSceneDirty(scene);
                    if (!EditorSceneManager.SaveScene(scene)) throw new Exception("Could not save fixture");
                }
                finally { EditorSceneManager.CloseScene(scene, true); }
                check(copy);
            }
            finally
            {
                if (!AssetDatabase.DeleteAsset(copy))
                    throw new Exception($"Could not remove temporary map {copy}");
            }
        }

        // Use Unity's normal build entry point and capture its preflight error.
        static void CheckBuildPipeline(string copy)
        {
            string detail = null;
            void Capture(string message, string stack, LogType type)
            {
                if (message.Contains(copy) && message.Contains("ArenaMap.exit")) detail = message;
            }
            Application.logMessageReceived += Capture;
            try
            {
                System.IO.Directory.CreateDirectory("obj/ArenaQA/InvalidMap");
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                    scenes = new[] { copy }, locationPathName = "obj/ArenaQA/InvalidMap/Invalid.exe",
                    target = BuildTarget.StandaloneWindows64 });
                if (report.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded)
                    throw new Exception("Invalid map passed preflight");
            }
            catch (BuildFailedException error) when (error.Message.Contains(copy) && error.Message.Contains("ArenaMap.exit"))
            { detail = error.Message; }
            finally { Application.logMessageReceived -= Capture; }
            if (detail == null) throw new Exception("Missing scene and exit field in build failure");
            Debug.Log("MAP VALIDATION PASS " + detail);
        }
    }
}
