using System;
using System.Collections.Generic;
using UnityEngine.SceneManagement;
using PurrNet;

namespace LearnPurrnet.Arena
{
    public static class ArenaCatalog
    {
        public static void RegisterViews(Dictionary<ushort, Func<Scene, RoomMembership, Action, IRoomView>> views,
                                         ArenaRoomView prefab, NetworkManager net)
        {
            IRoomView Bind(Scene scene, RoomMembership member, Action leave) => ShooterView.Bind(scene, member, prefab, leave);
            views.Add(ShooterGame.Duel, Bind);
            views.Add(ShooterGame.Coop, Bind);
        }
        public static GameRegistry Create(bool development)
        {
            var games = new GameRegistry();
            ShooterGame.Register(games);
            return games;
        }
    }
}
