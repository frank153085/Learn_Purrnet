using System;
using System.Collections.Generic;
using PurrNet;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    public interface ILobbyContent
    {
        GameRegistry Configure(bool development, NetworkManager network,
            Dictionary<ushort, Func<Scene, RoomMembership, Action, IRoomView>> views);
        string OfflineLabel { get; }
        void OpenOffline();
    }
}
