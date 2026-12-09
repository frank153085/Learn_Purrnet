#if ARENA_SMOKE
using System;
using System.IO;
using PurrNet;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Tests
{
    // Temporarily hide the gameplay root from ArenaServer.Prepare, as for an incomplete map.
    public sealed class ArenaSceneRecoveryFixture : MonoBehaviour
    {
        string folder;
        NetworkManager net;
        GameObject holder;
        Transform map;
        bool waitingForDisconnect;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            var args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "-arena-recovery-server");
            if (at < 0)
                return;
            var net = FindFirstObjectByType<NetworkManager>();
            var fixture = net.gameObject.AddComponent<ArenaSceneRecoveryFixture>();
            fixture.net = net;
            fixture.folder = args[at + 1];
            SceneManager.sceneLoaded += fixture.Stall;
        }

        void Stall(Scene scene, LoadSceneMode mode)
        {
            if (scene.name != ArenaServer.MapName)
                return;
            if (File.Exists(Path.Combine(folder, "missing-seat")))
            {
                foreach (var root in scene.GetRootGameObjects())
                    if (root.TryGetComponent<ArenaMap>(out var arena))
                        arena.motors = new[] { arena.motors[0] };
                return;
            }
            if (!File.Exists(Path.Combine(folder, "fail-load")))
                return;
            foreach (var root in scene.GetRootGameObjects())
            {
                if (!root.GetComponent<ArenaMap>())
                    continue;
                holder = new GameObject("QA incomplete gameplay root");
                SceneManager.MoveGameObjectToScene(holder, scene);
                map = root.transform;
                map.SetParent(holder.transform, true);
                waitingForDisconnect = File.Exists(Path.Combine(folder, "disconnect-during-load"));
                File.WriteAllText(Path.Combine(folder, waitingForDisconnect ? "staging-disconnect" : "staging-failure"),
                                  "ok");
                return;
            }
        }

        void Update()
        {
            if (GetComponent<ArenaServer>().RoomCount == 0 && SceneManager.sceneCount == 1)
                foreach (string stage in new[] { "missing", "unconfirmed", "leave-loading", "healthy" })
                {
                    var request = Path.Combine(folder, stage + "-check-clean");
                    if (File.Exists(request))
                    {
                        File.Delete(request);
                        File.WriteAllText(Path.Combine(folder, stage + "-clean"), "rooms=0 gameplayScenes=0");
                    }
                }
            if (waitingForDisconnect && net.players.Count == 1 && map)
            {
                map.SetParent(null, true);
                Destroy(holder);
                waitingForDisconnect = false;
                SceneManager.sceneLoaded -= Stall;
            }
            if (File.Exists(Path.Combine(folder, "left-last-seat")) && net.players.Count <= 1 &&
                GetComponent<ArenaServer>().RoomCount == 0 && SceneManager.sceneCount == 1)
            {
                File.WriteAllText(Path.Combine(folder, "recovery-clean"), "rooms=0 gameplayScenes=0");
                enabled = false;
            }
        }
        void OnDestroy() => SceneManager.sceneLoaded -= Stall;
    }
}
#endif
