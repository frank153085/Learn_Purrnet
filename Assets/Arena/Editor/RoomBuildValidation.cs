using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Editor
{
    internal static class RoomBuildValidation
    {
        internal static void Validate(GameRegistry games, Dictionary<ushort, Func<Scene, RoomMembership, Action, IRoomView>> views,
            HashSet<string> selectedScenes)
        {
            foreach (var game in games.Games)
            {
                if (!views.TryGetValue(game.id, out var view) || view == null)
                    throw new BuildFailedException($"Game {game.id} ({game.name}) has no client view");
                if (selectedScenes.Contains("Assets/Arena/Scenes/ArenaLobby.unity") && !selectedScenes.Contains(game.scenePath))
                    throw new BuildFailedException($"Lobby game {game.id} ({game.name}) missing from build: {game.scenePath}");
                if (!AssetDatabase.LoadAssetAtPath<SceneAsset>(game.scenePath))
                    throw new BuildFailedException($"Game {game.id} scene not found: {game.scenePath}");
            }
            foreach (var id in views.Keys)
                if (!games.TryGet(id, out _)) throw new BuildFailedException($"View {id} has no registered game");
        }
    }
}
