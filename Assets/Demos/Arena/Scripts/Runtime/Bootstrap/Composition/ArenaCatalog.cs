using System;
using System.Collections.Generic;
using UnityEngine.SceneManagement;
using PurrNet;

namespace LearnPurrnet.Arena
{
    public sealed class ArenaCatalog : UnityEngine.MonoBehaviour, ILobbyContent
    {
        public string OfflineLabel => RangeSession.EntryLabel;
        public void OpenOffline() => RangeSession.Open();
        public GameRegistry Configure(bool development, NetworkManager network,
            Dictionary<ushort, Func<Scene, RoomMembership, Action, IRoomView>> views)
        {
            RegisterViews(views, network, development);
            return Create(development);
        }
        public static void RegisterViews(Dictionary<ushort, Func<Scene, RoomMembership, Action, IRoomView>> views,
                                         NetworkManager net, bool development)
        {
            views.Add(ShooterGame.Duel, ShooterView.Bind);
            views.Add(ShooterGame.Coop, ShooterView.Bind);
#if UNITY_EDITOR || ARENA_DEV
            if (development) views.Add(Tokens.TokenTable.GameId, (scene, player, leave) => Tokens.TokenView.Bind(scene, player, leave, net));
#endif
        }
        public static GameRegistry Create(bool development)
        {
            var games = new GameRegistry();
            ShooterGame.Register(games);
#if UNITY_EDITOR || ARENA_DEV
            if (development) Tokens.TokenTable.Register(games);
#endif
            return games;
        }
    }
}
