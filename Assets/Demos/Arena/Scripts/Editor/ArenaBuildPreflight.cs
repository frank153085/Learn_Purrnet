using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Editor
{
    public sealed class ArenaBuildPreflight : BuildPlayerProcessor
    {
        public override void PrepareForBuild(BuildPlayerContext context)
        {
            var options = context.BuildPlayerOptions;
            bool development = (options.extraScriptingDefines ?? Array.Empty<string>()).Contains("ARENA_DEV");
            ValidateScenes(options.scenes ?? Array.Empty<string>(), development);
        }

        internal static void ValidateScenes(string[] scenes, bool development)
        {
            if (!scenes.Any(p => p.StartsWith(ArenaBuild.Root, StringComparison.Ordinal))) return;
            var games = ArenaCatalog.Create(development);
            var views = new Dictionary<ushort,Func<Scene,RoomMembership,Action,IRoomView>>();
            ArenaCatalog.RegisterViews(views,null,development);
            RoomBuildValidation.Validate(games,views,new HashSet<string>(scenes));

            var shooterMaps = games.Games.Where(g => g.id == ShooterGame.Duel || g.id == ShooterGame.Coop)
                .ToDictionary(g => g.scenePath,g => g.id == ShooterGame.Coop);
            foreach (string path in scenes.Distinct())
            {
                if (!path.StartsWith(ArenaBuild.Root, StringComparison.Ordinal)) continue;
                if (!AssetDatabase.LoadAssetAtPath<SceneAsset>(path))
                    throw new BuildFailedException($"Arena scene not found: {path}");
                if (shooterMaps.TryGetValue(path,out bool coop)) ShooterMapValidation.Validate(path,coop);
                else ShooterMapValidation.Validate(path,null);
            }
        }
    }
}
