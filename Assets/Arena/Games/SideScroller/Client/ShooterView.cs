using System;
using System.Linq;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    public static class ShooterView
    {
        public static IRoomView Bind(Scene scene, RoomMembership member, ArenaRoomView prefab, Action leave)
        {
            var map = scene.GetRootGameObjects().Select(g => g.GetComponent<ArenaMap>()).FirstOrDefault(m => m);
            if (!map || !map.match.predictionManager || map.match.Confirmed.room != member.room ||
                map.match.Confirmed.generation != member.generation || map.match.Confirmed.phase == Phase.Waiting)
                return null;
            var play = map.gameObject.AddComponent<ArenaPlay>();
            play.map = map;
            play.viewPrefab = prefab;
            play.leave = leave;
            play.Bind(member.slot);
            return play;
        }
    }
}
