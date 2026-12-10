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
            var scenes = options.scenes ?? Array.Empty<string>();
            if (!scenes.Any(p => p.StartsWith("Assets/Arena/",StringComparison.Ordinal))) return;
            bool development = (options.extraScriptingDefines ?? Array.Empty<string>()).Contains("ARENA_DEV");
            var games = ArenaCatalog.Create(development);
            var views = new Dictionary<ushort,Func<Scene,RoomMembership,Action,IRoomView>>();
            ArenaCatalog.RegisterViews(views,null,development);
            RoomBuildValidation.Validate(games,views,new HashSet<string>(scenes));

            var shooterMaps = games.Games.Where(g => g.id == ShooterGame.Duel || g.id == ShooterGame.Coop)
                .ToDictionary(g => g.scenePath,g => g.id == ShooterGame.Coop);
            foreach (string path in scenes.Distinct())
            {
                if (shooterMaps.TryGetValue(path,out bool coop)) ShooterMapValidation.Validate(path,coop);
                else if (path.StartsWith("Assets/Arena/",StringComparison.Ordinal)) ShooterMapValidation.Validate(path,null);
            }
        }
    }
}
