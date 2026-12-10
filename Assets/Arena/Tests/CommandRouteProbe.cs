#if ARENA_SMOKE
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LearnPurrnet.Arena.Tokens;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    public sealed class CommandRouteProbe : MonoBehaviour
    {
        string folder;
        int id;
        ArenaLobby lobby;
        string FileAt(string key) => Path.Combine(folder,key);
        void Mark(string key, string value = "ok") => File.WriteAllText(FileAt(key),value);
        bool All(string key) => Enumerable.Range(0,12).All(i => File.Exists(FileAt(key+i)));
        TokenView Table => lobby.ActiveView as TokenView;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            var folder = ArenaBenchRun.Get("-arena-route");
            if (folder == null) return;
            var probe = new GameObject("Command route check").AddComponent<CommandRouteProbe>();
            probe.folder = folder;
            probe.id = int.Parse(ArenaBenchRun.Get("-arena-route-seat") ?? "-1");
        }

        IEnumerator Start()
        {
            lobby = FindFirstObjectByType<ArenaLobby>();
            yield return null;
            if (id < 0) yield return CheckServer();
            else yield return CheckClient();
        }

        IEnumerator CheckServer()
        {
            var server = lobby.GetComponent<ArenaServer>();
            var counts = new Dictionary<(int room,int gen),int>();
            void Observe(int room,int gen,ushort game,string stage,long elapsed,int count)
            {
                if (stage != "TurnRequest") return;
                counts.TryGetValue((room,gen),out int n);
                counts[(room,gen)] = n+1;
            }
            RoomTiming.Sample += Observe;
            try
            {
                yield return new WaitUntil(() => All("left"));
                yield return new WaitUntil(() => server.RoomCount == 0);
                for(int group=0;group<4;group++)
                {
                    int room=int.Parse(File.ReadAllText(FileAt("room"+group)));
                    // Three initial state reads and one valid turn in each generation.
                    if (counts[(room,1)] != 4 || counts[(room,2)] != 4)
                        throw new Exception($"Unexpected dispatch count room={room}: {counts[(room,1)]}/{counts[(room,2)]}");
                }
                if (RoundContext.ActiveCommandHandlers != 0) throw new Exception("Leaked handlers");
                Mark("route-clean","4 rooms; 32 accepted; no foreign, stale or nonmember commands; handlers=0");
            }
            finally { RoomTiming.Sample -= Observe; }
        }

        IEnumerator CheckClient()
        {
            lobby.Connect("127.0.0.1");
            yield return new WaitUntil(() => lobby.net.isClient);
            int group=id/3;
            string key="room"+group;
            if(id%3==0) lobby.Request(RoomAction.Create,0,TokenTable.GameId);
            else
            {
                int join=0;
                yield return new WaitUntil(() => ArenaSessionProbe.TryReadRoom(FileAt(key),out join));
                lobby.Request(RoomAction.Join,join);
            }
            yield return new WaitUntil(() => lobby.Membership.room!=0);
            int room=lobby.Membership.room;
            if(id%3==0) Mark(key,room.ToString());
            lobby.Request(RoomAction.Ready,room);
            for(int generation=1;generation<=2;generation++)
            {
                yield return new WaitUntil(() => Table && Table.Synchronized && Table.State.generation==generation);
                Mark("bound"+generation+"-"+id);
                yield return new WaitUntil(() => All("bound"+generation+"-"));
                int foreign=int.Parse(File.ReadAllText(FileAt("room"+((group+1)%4))));
                lobby.net.SendToServer(new TokenRequest {room=foreign,generation=generation,read=true});
                lobby.net.SendToServer(new TokenRequest {room=room,generation=generation-1,read=true});
                if(lobby.Membership.slot==0) Table.Take(1);
                yield return new WaitUntil(() => Table.State.revision==1);
                if(Table.State.remaining!=8) throw new Exception("Incorrect turn");
                Mark("played"+generation+"-"+id);
                yield return new WaitUntil(() => All("played"+generation+"-"));
                if(generation==1 && id%3==0) lobby.Request(RoomAction.Restart,room);
            }
            lobby.Request(RoomAction.Leave,room);
            yield return new WaitUntil(() => lobby.Membership.room==0);
            lobby.net.SendToServer(new TokenRequest {room=room,generation=2,read=true});
            lobby.net.SendToServer(new RoomRequest {action=RoomAction.Ready,room=room,generation=2});
            yield return new WaitUntil(() => lobby.Membership.readyReply);
            Mark("left"+id);
            yield return new WaitUntil(() => File.Exists(FileAt("route-clean")));
            Mark("passed"+id);
        }
    }
}
#endif
