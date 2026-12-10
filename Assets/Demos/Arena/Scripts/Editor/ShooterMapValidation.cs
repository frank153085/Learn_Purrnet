using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Editor
{
    internal static class ShooterMapValidation
    {
        internal static void Validate(string path, bool? expectedCoop)
        {
            var scene = SceneManager.GetSceneByPath(path);
            bool opened = !scene.IsValid() || !scene.isLoaded;
            if (opened) scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try { Inspect(scene, expectedCoop); }
            finally { if (opened) EditorSceneManager.CloseScene(scene, true); }
        }

        static void Inspect(Scene scene, bool? expectedCoop)
        {
            void Require(bool condition, string field)
            {
                if (!condition) throw new BuildFailedException($"{scene.path}: invalid or missing {field}");
            }
            var maps = scene.GetRootGameObjects().Select(root => root.GetComponent<ArenaMap>()).Where(map => map).ToArray();
            if (!expectedCoop.HasValue && maps.Length == 0) return;
            Require(maps.Length == 1, "ArenaMap");
            var map = maps[0];
            bool coop = map.authoredMode == ArenaMode.Coop;
            Require(!expectedCoop.HasValue || expectedCoop.Value == coop, "ArenaMap.authoredMode / registered game");
            if (!expectedCoop.HasValue && map.match && map.match.practice) return;
            Require(map.rules, "ArenaMap.rules");
            Require(map.match, "ArenaPredictedMatch");
            Require(map.spawns?.Length == 2 && map.spawns.All(p => p && p.gameObject.scene == scene) &&
                    map.spawns.Distinct().Count() == 2, "ArenaMap.spawns[0..1]");
            Require(map.motors?.Length == 2, "ArenaMap.motors");
            for (int i=0;i<2;i++)
            {
                var motor = map.motors[i];
                Require(motor && motor.map == map && motor.slot == i && motor.gameObject.scene == scene, $"ArenaMap.motors[{i}]");
            }
            Require(map.cover?.Length > 0 && map.cover.All(c => c && c.enabled && !c.isTrigger &&
                c.gameObject.scene == scene && c.gameObject.layer == ArenaMap.WorldLayer), "ArenaMap.cover / WorldLayer");
            if (!coop) return;
            Require(map.patrols?.Length > 0 && map.patrols.All(p => p && p.gameObject.scene == scene), "ArenaMap.patrols");
            Require(map.exit && map.exit.enabled && map.exit.isTrigger && map.exit.gameObject.scene == scene, "ArenaMap.exit");
        }
    }
}
