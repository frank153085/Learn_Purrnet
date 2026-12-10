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
        public static void Run()
        {
            var game = ArenaCatalog.Create(true).Games.Single(g => g.id == ShooterGame.Coop);
            string copy = AssetDatabase.GenerateUniqueAssetPath("Assets/Arena/Scenes/ValidationCopy.unity");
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
                // Use Unity's normal build entry point and capture its preflight error.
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
            finally { AssetDatabase.DeleteAsset(copy); }
        }
    }
}
