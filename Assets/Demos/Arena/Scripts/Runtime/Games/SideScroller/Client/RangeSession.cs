using System.Collections;
using PurrNet;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    [RequireComponent(typeof(ArenaPlay))]
    public sealed class RangeSession : MonoBehaviour
    {
        public const string EntryLabel = "进入离线双武器靶场";
        public const string Path = "Assets/Demos/Arena/Scenes/WeaponRange.unity";
        public static void Open() => SceneManager.LoadScene(Path);
        public NetworkManager host;
        IEnumerator Start()
        {
            var play = GetComponent<ArenaPlay>();
            var map = play.map;
            host.StartHost();
            yield return new WaitUntil(() => host.isLocalPlayerReady && map.match.predictionManager &&
                                             map.motors[0].predictionManager);
            map.motors[0].owner = host.localPlayer;
            play.leave = Leave;
            play.Bind(0);
        }
        void Leave()
        {
            host.StopClient();
            host.StopServer();
            SceneManager.LoadScene("ArenaLobby");
        }
    }
}
