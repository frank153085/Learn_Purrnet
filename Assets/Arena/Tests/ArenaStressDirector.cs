#if ARENA_DEV || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PurrNet;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    // Opt-in process-local fixtures. Every added actor uses the normal prediction/physics paths.
    public sealed class ArenaStressDirector : MonoBehaviour
    {
        ArenaServer server;
        NetworkManager net;
        string folder, profile;
        int heavyRoom, enemies, rockets, serial, wave;
        bool switching, stopReinforcements;
        ulong primed;
        readonly List<ArenaPredictedMatch> worlds=new();
        readonly Dictionary<int,int> expected=new();
        StreamWriter log;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            string profile=ArenaBenchRun.Profile;
            if (!ArenaBenchRun.Has("-arena-server") || (profile!="Heavy" && profile!="Storm")) return;
            FindFirstObjectByType<ArenaServer>().gameObject.AddComponent<ArenaStressDirector>();
        }
        void Start()
        {
            server=GetComponent<ArenaServer>(); net=GetComponent<NetworkManager>();
            folder=ArenaBenchRun.Get("-arena-metrics"); profile=ArenaBenchRun.Profile;
            enemies=ArenaBenchRun.Number("-arena-enemies",3); rockets=ArenaBenchRun.Number("-arena-rockets",4);
            log=File.CreateText(Path.Combine(folder,"stress.csv"));
            log.WriteLine("tick,iteration,room,generation,living,in_flight,event");
            net.onPreTick+=Prepare;
        }
        void Prepare(bool asServer)
        {
            if(!asServer)return;
            if(profile=="Heavy" && heavyRoom==0)
            {
                string file=Path.Combine(folder,"room7");
                if(!File.Exists(file) || !int.TryParse(File.ReadAllText(file),out heavyRoom))return;
            }
            // The room roster changes only on scene load/unload. Recollect once per second or when invalidated.
            if(worlds.Count==0 || worlds.Exists(m=>!m) || net.tickModule.localTick%30==0)
            {
                worlds.Clear();
                worlds.AddRange(FindObjectsByType<ArenaPredictedMatch>(FindObjectsSortMode.None));
            }
            if(profile=="Heavy")
            {
                if (!stopReinforcements && net.tickModule.localTick % 15 == 0)
                    stopReinforcements = File.Exists(Path.Combine(folder,"done"));
                if (stopReinforcements) return;
                foreach(var m in worlds)
                {
                    if(!m.predictionManager || m.currentState.room!=heavyRoom || m.currentState.phase!=Phase.Playing) continue;
                    Fill(m,true);
                }
                return;
            }
            if(wave>=3)return;
            if(switching)
            {
                int ready=0;
                if (!stopReinforcements && net.tickModule.localTick % 15 == 0)
                    stopReinforcements = File.Exists(Path.Combine(folder,"done"));
                if (stopReinforcements) return;
                foreach(var m in worlds)
                    if(m.predictionManager && expected.TryGetValue(m.currentState.room,out int g) &&
                        m.currentState.generation==g && m.currentState.phase==Phase.Playing) ready++;
                if(ready!=8)return;
                switching=false; primed=0; wave++;
                if(wave==3) File.WriteAllText(Path.Combine(folder,"storm-complete"),"3");
                return;
            }
            var live = worlds.Where(m=>m.predictionManager && m.currentState.phase==Phase.Playing &&
                server.FindRound(m.currentState.room)?.generation==m.currentState.generation).ToArray();
            if(live.Length!=8 || !File.Exists(Path.Combine(folder,"sample"))) return;
            if (primed == 0) primed = net.tickModule.localTick;
            foreach(var m in live) Fill(m,false);
            if(net.tickModule.localTick < primed + 9) return;
            expected.Clear();
            foreach(var m in live)
            {
                var s=m.currentState;
                if(!s.rockets.Any(r=>r.age>0)) throw new InvalidOperationException("No rocket advanced before restart");
                var round=server.FindRound(s.room);
                expected.Add(s.room,s.generation+1);
                Row(s,"Restart");
                if(!server.TryRestart(round.seats[0].Value,s.room,s.generation))
                    throw new InvalidOperationException("Storm restart rejected for room "+s.room);
            }
            log.Flush();
            switching=true;
        }
        void Fill(ArenaPredictedMatch m,bool heavy)
        {
            ref var s=ref m.currentState;
            // With continuous reinforcements the heavy room fights for the duration of the sample.
            if(heavy && s.enemies.Count>=3)
            {
                while(s.enemies.Count<enemies) s.enemies.Add(s.enemies[s.enemies.Count%3]);
                var map=m.GetComponent<ArenaMap>();
                for(int i=0;i<s.enemies.Count;i++)
                {
                    var e=s.enemies[i];
                    if(e.health>0)continue;
                    e.position=map.patrols[i%map.patrols.Length].position; e.health=map.rules.enemyHealth;
                    e.cooldown=map.rules.enemyInterval; e.target=-1;
                    s.enemies[i]=e;
                }
            }
            while(s.rockets.Count<rockets)
            {
                s.rockets.Add(new RocketState {owner=serial%2,sequence=-(++serial),
                    position=new Vector2(-7f,4.0f+(serial%9)*.07f), direction=Vector2.right});
            }
            if(heavy && net.tickModule.localTick%30==0){Row(s,"Heavy"); log.Flush();}
        }
        void Row(MatchState s,string action) => log.WriteLine($"{net.tickModule.localTick},{wave},{s.room},{s.generation},{s.LivingEnemies},{s.rockets.Count},{action}");
        void OnDestroy(){if(net)net.onPreTick-=Prepare; log?.Dispose();}
    }
}
#endif
