#if ARENA_SMOKE
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using PurrNet.Pooling;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Profiling;
using Debug = UnityEngine.Debug;

namespace LearnPurrnet.Arena.Tests
{
    // Render the same schedule twice with RunGraphicsCheck. One effect category per sampled frame
    // lets the frame allocation counter be compared with interleaved quiet frames.
    public sealed class ArenaGraphicsProbe : MonoBehaviour
    {
        const int Warmup=120, Frames=600;
        readonly List<(string kind, int created, long work, long bytes, double frame, long frameBytes)> rows = new(Frames);
        string folder;
        int created;
        static readonly string[] Markers = {
            "ArenaFX.muzzle", "ArenaFX.tracer", "ArenaFX.quiet", "ArenaFX.rocket", "ArenaFX.quiet",
            "ArenaFX.muzzle", "ArenaFX.tracer", "ArenaFX.quiet", "ArenaFX.explosion", "ArenaFX.quiet"
        };
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            string folder = ArenaBenchRun.Get("-arena-graphics");
            if (folder == null) return;
            var probe = new GameObject("Graphical effects profiling").AddComponent<ArenaGraphicsProbe>();
            probe.folder = folder;
            DontDestroyOnLoad(probe.gameObject);
        }
        IEnumerator Start()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) throw new Exception("Graphics device required");
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 120;
            yield return null;
            FindFirstObjectByType<ArenaLobby>().OpenOffline();
            ArenaPlay play = null;
            yield return new WaitUntil(() => (play = FindFirstObjectByType<ArenaPlay>()) && play.View && play.fighters[0]);
            var fx = play.View.effects;
            var rockets = DisposableList<RocketState>.Create(1);
            var gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory,"GC Allocated In Frame");
            try
            {
                yield return RecordRangeCombat(play, gc);
                fx.instanceCreated = _ => created++;
                for (int i=0; i<Warmup+Frames+40; i++)
                {
                    if (i == Warmup+Frames)
                    {
                        Profiler.logFile = Path.Combine(folder,"alloc.raw");
                        Profiler.enableBinaryLog = true;
                        Profiler.enabled = true;
                    }
                    int phase = i%10;
                    created=0;
                    string kind = "quiet";
                    long bytes = ArenaFrameSamples.ThreadBytes();
                    long start = Stopwatch.GetTimestamp();
                    Profiler.BeginSample(Markers[phase]);
                    switch (phase)
                    {
                        case 0:
                        case 5:
                            kind = "muzzle";
                            fx.Flash(new Vector2(-3,1.5f),Vector2.right,Gun.Rifle);
                            break;
                        case 1:
                        case 6:
                            kind = "tracer";
                            fx.Present(new CombatEffect {kind=Cue.Rifle,start=new Vector2(-3,1.5f),end=Vector2.right});
                            break;
                        case 3:
                            kind = "rocket";
                            rockets.Clear();
                            rockets.Add(new RocketState {owner=0,sequence=i,position=Vector2.up,direction=Vector2.right});
                            fx.ShowRockets(rockets);
                            break;
                        case 8:
                            kind = "explosion";
                            fx.Present(new CombatEffect {kind=Cue.Explosion,end=Vector2.up});
                            break;
                    }
                    Profiler.EndSample();
                    long elapsed = Stopwatch.GetTimestamp()-start;
                    long direct = ArenaFrameSamples.ThreadDelta(bytes);
                    int instances = created;
                    yield return null;
                    if (i>=Warmup && i<Warmup+Frames) rows.Add((kind,instances,elapsed,direct,Time.unscaledDeltaTime*1000d,
                        gc.Valid && gc.Count>0 ? gc.LastValue : -1));
                }
                Profiler.enabled = false;
                Profiler.enableBinaryLog = false;
                if (!rows.Any(r => r.frameBytes>0 || r.bytes>0)) throw new Exception("No working allocation counter");
                using (var output=File.CreateText(Path.Combine(folder,"effects.csv")))
                {
                    output.WriteLine("effect,instances,cpu_ms,direct_alloc_bytes,frame_ms,frame_alloc_bytes");
                    foreach (var r in rows) output.WriteLine(FormattableString.Invariant(
                        $"{r.kind},{r.created},{r.work*1000d/Stopwatch.Frequency:F5},{r.bytes},{r.frame:F4},{r.frameBytes}"));
                }
                File.WriteAllText(Path.Combine(folder,"device.txt"),$"{SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}, {Screen.width}x{Screen.height}, {SystemInfo.processorType}");
                fx.ShowRockets(rockets);
                fx.Flash(Vector2.one,Vector2.right,Gun.Launcher);
                var effects = fx.GetComponentsInChildren<Transform>(true);
                var trails = fx.GetComponentsInChildren<TrailRenderer>(true);
                var audio = fx.GetComponent<AudioSource>();
                if (trails.Length == 0 || !audio) throw new Exception("Missing live trail or audio source at exit");
                play.leave();
                yield return new WaitUntil(() => FindFirstObjectByType<ArenaLobby>());
                yield return null;
                if (fx || audio || trails.Any(t=>t) || effects.Any(t=>t))
                    throw new Exception("Effects, trails or audio survived leaving the scene");
                File.WriteAllText(Path.Combine(folder,"clean"),"Returned to lobby; effects, trails and audio destroyed");
            }
            finally { gc.Dispose(); rockets.Dispose(); }
            Debug.Log("GRAPHICS PASS");
            Application.Quit();
        }

        IEnumerator RecordRangeCombat(ArenaPlay play, ProfilerRecorder gc)
        {
            var samples = new List<(int frame,int muzzle,int tracer,int rocket,int blast,float ms,long bytes)>(1200);
            int muzzle=0,tracer=0,rocket=0,blast=0;
            var effects=play.View.effects;
            effects.instanceCreated = kind =>
            {
                switch (kind)
                {
                    case "muzzle": muzzle++; break;
                    case "tracer": tracer++; break;
                    case "rocket": rocket++; break;
                    case "explosion": blast++; break;
                }
            };
            var prediction=play.map.match.predictionManager;
            ulong begin=prediction.localTick;
            play.inputOverride = () =>
            {
                ulong elapsed=prediction.localTick-begin;
                var gun=elapsed%60<30 ? Gun.Rifle : Gun.Launcher;
                var aim=new Vector2(0,.45f)-ArenaMap.Shoulder(play.map.motors[0].currentState.position,gun);
                return new FighterInput {gun=gun,aim=aim.normalized,fire=elapsed<180};
            };
            while (prediction.localTick-begin < 210)
            {
                yield return null;
                samples.Add((Time.frameCount,muzzle,tracer,rocket,blast,Time.unscaledDeltaTime*1000f,
                    gc.Valid && gc.Count>0 ? gc.LastValue : -1));
                muzzle=tracer=rocket=blast=0;
            }
            play.inputOverride = () => default;
            if (!samples.Any(s=>s.muzzle>0) || !samples.Any(s=>s.tracer>0) ||
                !samples.Any(s=>s.rocket>0) || !samples.Any(s=>s.blast>0)) throw new Exception("Incomplete range crossfire");
            using var output=File.CreateText(Path.Combine(folder,"combat.csv"));
            output.WriteLine("frame,muzzle,tracer,rocket,explosion,frame_ms,frame_gc_bytes");
            foreach (var s in samples) output.WriteLine(FormattableString.Invariant(
                $"{s.frame},{s.muzzle},{s.tracer},{s.rocket},{s.blast},{s.ms:F4},{s.bytes}"));
        }
    }
}
#endif
