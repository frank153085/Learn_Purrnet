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
        int last, issued, verified, matched, flashes, hits;
        ArenaPlay bound;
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
            {
                ref var stamp = ref ring[(uint)command.sequence%ring.Length];
                if (stamp.sequence != command.sequence || stamp.life != command.life)
                {
                    issued++;
                    stamp = new Stamp {sequence=command.sequence,life=command.life,time=Stopwatch.GetTimestamp()};
                }
            }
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
                if(motor) { motor.testWireInput=null; motor.LocalShot.RemoveListener(LocalFlash); }
                if(bound) bound.ConfirmedEffect -= Confirmed;
                bound = play;
                bound.ConfirmedEffect += Confirmed;
                local.LocalShot.AddListener(LocalFlash);
                motor=local; motor.testWireInput=Sent;
                Array.Clear(ring,0,ring.Length); last=0;
            }
            if(!active || !motor.TryGetLatestVerifiedState(out ulong tick,out var motion) || motion.sequence<=last)return;
            verified++;
            last=motion.sequence;
            var sent=ring[(uint)last%ring.Length];
            if(sent.sequence!=last || sent.life!=motion.life)return;
            matched++;
            var member=lobby.Membership;
            rows.Add((member.room,member.generation,play.LocalSlot,last,tick,(Stopwatch.GetTimestamp()-sent.time)*1000d/Stopwatch.Frequency,"input_sequence"));
        }
        void LocalFlash(CombatEffect effect)
        {
            if (active && !saved && bound && effect.slot == bound.LocalSlot)
                RecordShot(effect, "local_muzzle", ref flashes);
        }
        void Confirmed(CombatEffect effect)
        {
            if (active && !saved && bound && effect.slot == bound.LocalSlot && effect.kind == Cue.Hit)
                RecordShot(effect, "authoritative_hit", ref hits);
        }
        void RecordShot(CombatEffect effect, string basis, ref int counter)
        {
            var sent = ring[(uint)effect.sequence % ring.Length];
            if (effect.sequence <= 0 || sent.sequence != effect.sequence) return;
            counter++;
            var m = lobby.Membership;
            rows.Add((m.room,m.generation,m.slot,effect.sequence,motor.lastVerifiedTick ?? 0,
                (Stopwatch.GetTimestamp()-sent.time)*1000d/Stopwatch.Frequency,basis));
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
            File.WriteAllLines(Path.Combine(folder,"coverage-"+id+".csv"), new[] {
                "unique_inputs,observed_confirmations,matched_confirmations,local_muzzles,authoritative_hits",
                $"{issued},{verified},{matched},{flashes},{hits}" });
            saved=true;
        }
        void OnApplicationQuit()=>Save();
    }
}
#endif
