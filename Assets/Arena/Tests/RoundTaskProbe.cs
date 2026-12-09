#if ARENA_SMOKE
using System;
using System.Collections;
using System.IO;
using System.Linq;
using PurrNet;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    public sealed class RoundTaskProbe : MonoBehaviour
    {
        string folder;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-arena-task-server");
            if (index >= 0) new GameObject("Round task QA").AddComponent<RoundTaskProbe>().folder = args[index + 1];
        }
        IEnumerator Start()
        {
            var server = FindFirstObjectByType<ArenaServer>();
            yield return new WaitUntil(() => File.Exists(Path.Combine(folder, "seven")));
            int Room(string key) => int.Parse(File.ReadAllText(Path.Combine(folder, key)));
            var a = server.FindRound(Room("shooter"));
            var b = server.FindRound(Room("table"));
            int old = 0, other = 0;
            a.Schedule(3, () => old++);
            b.Schedule(3, () => other++);
            File.WriteAllText(Path.Combine(folder, "scheduled"), "ok");
            yield return new WaitForSecondsRealtime(3.5f);
            if (a.Active || old != 0 || other != 1 || !b.Active)
            {
                Debug.LogError($"QA FAIL round tasks active={a.Active}/{b.Active} executed={old}/{other}");
                Application.Quit(2);
                yield break;
            }
            File.WriteAllText(Path.Combine(folder, "tasks-ok"), $"retired={old} other={other}");
            yield return new WaitUntil(() => Enumerable.Range(0, 5).All(i => File.Exists(Path.Combine(folder, "passed" + i))));
            var duel = server.FindRound(Room("shooter"));
            var table = server.FindRound(Room("table"));
            server.GetComponent<NetworkManager>().StopServer();
            yield return new WaitUntil(() => server.RoomCount == 0);
            if (duel.Active || table.Active)
            {
                Debug.LogError("QA FAIL stopped server retained a round");
                Application.Quit(2);
                yield break;
            }
            File.WriteAllText(Path.Combine(folder, "server-stop-ok"), "rooms=0 activeRounds=0");
        }
    }
}
#endif
