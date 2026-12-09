#if UNITY_EDITOR || ARENA_DEV
using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Tests
{
    public sealed class ArenaSoakMonitor : MonoBehaviour
    {
        string folder;
        ArenaServer server;
        StreamWriter log;
        int baselineScenes, baselineActors, baselineRockets, baselineSubs, cycle, seconds;
        bool occupied;
        double began, next, cycleStarted;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            string dir = ArenaBenchRun.Get("-arena-soak-server");
            if (dir == null) return;
            var probe = FindFirstObjectByType<ArenaServer>().gameObject.AddComponent<ArenaSoakMonitor>();
            probe.folder = dir;
            probe.seconds = ArenaBenchRun.Number("-arena-soak-seconds",7200);
        }
        void Start()
        {
            server = GetComponent<ArenaServer>();
            ArenaBenchRun.Fingerprint(folder,"server-build.txt");
            log = File.CreateText(Path.Combine(folder,"soak.csv"));
            log.WriteLine("elapsed_s,cycle,state,rooms,scenes,actors,rockets,round_subscriptions,rss_bytes,managed_bytes");
            baselineScenes = SceneManager.sceneCount;
            baselineActors = Actors();
            baselineRockets = Rockets();
            baselineSubs = RoundContext.ActiveNetworkSubscriptions;
            began = cycleStarted = Time.realtimeSinceStartupAsDouble;
            Row("baseline");
        }
        int Actors() => FindObjectsByType<ArenaPredictedMotor>(FindObjectsSortMode.None).Length;
        int Rockets() => FindObjectsByType<ArenaPredictedMatch>(FindObjectsSortMode.None)
            .Where(m=>m.predictionManager && m.currentState.room != 0).Sum(m=>m.currentState.rockets.Count);
        void Row(string state)
        {
            log.WriteLine(FormattableString.Invariant($"{Time.realtimeSinceStartupAsDouble-began:F2},{cycle},{state},{server.RoomCount},{SceneManager.sceneCount},{Actors()},{Rockets()},{RoundContext.ActiveNetworkSubscriptions},{ArenaProcessMemory.WorkingSet()},{GC.GetTotalMemory(false)}"));
            log.Flush();
        }
        void Update()
        {
            double now=Time.realtimeSinceStartupAsDouble;
            if(now<next)return;
            next=now+.25;
            if(now-cycleStarted>160){Row("stalled"); Application.Quit(3); return;}
            if(!occupied && server.RoomCount==1 && FindObjectsByType<ArenaPredictedMatch>(FindObjectsSortMode.None)
                .Any(m=>m.predictionManager && m.currentState.generation==2 && m.currentState.phase==Phase.Countdown))
            { Row("restarted"); occupied=true; }
            if(!occupied || server.RoomCount!=0 || !File.Exists(PathFor($"left-{cycle}-0")) ||
                !File.Exists(PathFor($"left-{cycle}-1")) || SceneManager.sceneCount!=baselineScenes) return;
            Row("empty");
            if(Actors()!=baselineActors || Rockets()!=baselineRockets || RoundContext.ActiveNetworkSubscriptions!=baselineSubs)
            { Application.Quit(4); return; }
            if(now-began >= seconds){File.WriteAllText(PathFor("soak-done"),(cycle+1).ToString()); enabled=false; }
            File.WriteAllText(PathFor("empty-"+cycle),"ok");
            cycle++;
            cycleStarted=now;
            occupied=false;
        }
        string PathFor(string name)=>Path.Combine(folder,name);
        void OnDestroy(){log?.Dispose();}
    }
}
#endif
