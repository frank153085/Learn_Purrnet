#if ARENA_SMOKE
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    public sealed class ArenaInputLatency : MonoBehaviour
    {
        struct Stamp { public int sequence, life; public long time; }
        readonly Stamp[] ring=new Stamp[256];
        readonly List<(int room,int gen,int slot,int seq,ulong tick,double ms,string basis)> rows=new(4096);
        string folder, id;
        ArenaLobby lobby;
        ArenaPredictedMotor motor;
        int last;
        bool active, saved;
        double nextPoll;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            string folder=ArenaBenchRun.Get("-arena-ack");
            if(folder==null)return;
            var probe=new GameObject("Arena input latency").AddComponent<ArenaInputLatency>();
            probe.folder=folder; probe.id=ArenaBenchRun.Get("-arena-wave") ?? ArenaBenchRun.Get("-arena-mixed");
            probe.lobby=FindFirstObjectByType<ArenaLobby>();
            ArenaBenchRun.Fingerprint(folder,"client-"+probe.id+"-build.txt");
        }
        FighterInput Sent(FighterInput command)
        {
            if(active && command.sequence>0)
                ring[(uint)command.sequence%ring.Length]=new Stamp {sequence=command.sequence,life=command.life,time=Stopwatch.GetTimestamp()};
            return command;
        }
        void LateUpdate()
        {
            if(saved)return;
            if(Time.unscaledTimeAsDouble>=nextPoll)
            {
                nextPoll=Time.unscaledTimeAsDouble+.25;
                if(File.Exists(Path.Combine(folder,"done"))){Save(); return;}
                active=File.Exists(Path.Combine(folder,"sample"));
            }
            var play=lobby.Shooter();
            if(!play)return;
            var local=play.map.motors[play.LocalSlot];
            if(local!=motor)
            {
                if(motor) motor.testWireInput=null;
                motor=local; motor.testWireInput=Sent;
                Array.Clear(ring,0,ring.Length); last=0;
            }
            if(!active || !motor.TryGetLatestVerifiedState(out ulong tick,out var motion) || motion.sequence<=last)return;
            last=motion.sequence;
            var sent=ring[(uint)last%ring.Length];
            if(sent.sequence!=last || sent.life!=motion.life)return;
            var member=lobby.Membership;
            rows.Add((member.room,member.generation,play.LocalSlot,last,tick,(Stopwatch.GetTimestamp()-sent.time)*1000d/Stopwatch.Frequency,"input_sequence"));
        }
        public void ConfirmTurn(int revision, long issued)
        {
            if (!active || saved) return;
            var member = lobby.Membership;
            rows.Add((member.room, member.generation, member.slot, revision, 0,
                (Stopwatch.GetTimestamp() - issued) * 1000d / Stopwatch.Frequency, "turn_revision"));
        }
        public void Save()
        {
            if(saved)return;
            using var w=File.CreateText(Path.Combine(folder,"ack-"+id+".csv"));
            w.WriteLine("room,generation,slot,sequence,verified_tick,latency_ms,basis");
            foreach(var r in rows)w.WriteLine(FormattableString.Invariant($"{r.room},{r.gen},{r.slot},{r.seq},{r.tick},{r.ms:F3},{r.basis}"));
            saved=true;
        }
        void OnApplicationQuit()=>Save();
    }
}
#endif
