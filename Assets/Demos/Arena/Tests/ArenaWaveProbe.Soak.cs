#if ARENA_SMOKE
using System.Collections;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    public sealed partial class ArenaWaveProbe
    {
        IEnumerator Soak()
        {
            fight = true;
            for(int cycle=0; ;cycle++)
            {
                for(int round=1;round<=2;round++)
                {
                    yield return new WaitUntil(()=>lobby.Membership.generation==round && lobby.ShooterFrame().phase==Phase.Results);
                    Check(lobby.ShooterFrame().gateOpen && lobby.ShooterFrame().remaining==0,"incomplete co-op cycle");
                    Mark($"clear-{cycle}-{round}-{id}");
                    yield return new WaitUntil(()=>Has($"clear-{cycle}-{round}-{1-id}"));
                    if(round==1 && id==0) lobby.Request(RoomAction.Restart,room);
                }
                lobby.Request(RoomAction.Leave,room);
                yield return new WaitUntil(()=>lobby.Membership.room==0);
                Mark($"left-{cycle}-{id}");
                yield return new WaitUntil(()=>Has("empty-"+cycle));
                if(Has("soak-done")) break;
                if(id==0) lobby.Request(RoomAction.Create,0,ShooterGame.Coop);
                else
                {
                    int number=0;
                    yield return new WaitUntil(()=>ArenaSessionProbe.TryReadRoom(PathFor("cycle-room-"+cycle),out number));
                    lobby.Request(RoomAction.Join,number);
                }
                yield return new WaitUntil(()=>lobby.Membership.room!=0);
                room=lobby.Membership.room;
                if(id==0)Mark("cycle-room-"+cycle,room.ToString());
                lobby.Request(RoomAction.Ready,room);
                yield return new WaitUntil(()=>Live);
            }
            Mark("passed"+id);
        }
    }
}
#endif
