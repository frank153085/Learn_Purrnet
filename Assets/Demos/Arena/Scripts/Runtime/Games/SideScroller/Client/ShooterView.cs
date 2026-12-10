using System;
using System.Linq;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    public static class ShooterView
    {
        public static IRoomView Bind(Scene scene, RoomMembership member, Action leave)
        {
            var map = scene.GetRootGameObjects().Select(g => g.GetComponent<ArenaMap>()).FirstOrDefault(m => m);
            if (!map || !map.match.predictionManager || map.match.Confirmed.room != member.room ||
                map.match.Confirmed.generation != member.generation || map.match.Confirmed.phase == Phase.Waiting)
                return null;
            var assets = map.GetComponent<ShooterViewAssets>();
            var prefab = assets ? assets.prefab : null;
#if UNITY_EDITOR
            if (!prefab) prefab = ShooterViewAssets.EditorPrefab();
#endif
            if (!prefab) throw new InvalidOperationException("Missing shooter view on client map " + scene.name);
            var play = map.gameObject.AddComponent<ArenaPlay>();
            play.map = map;
            play.viewPrefab = prefab;
            play.leave = leave;
            play.Bind(member.slot);
            return play;
        }
    }
}
