#if ARENA_SMOKE
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    public sealed class ArenaAgedEventFixture : MonoBehaviour
    {
        string folder;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            string path = ArenaBenchRun.Get("-arena-view-recovery");
            if (path != null) new GameObject("Age confirmed cues").AddComponent<ArenaAgedEventFixture>().folder = path;
        }
        IEnumerator Start()
        {
            yield return new WaitUntil(() => File.Exists(Path.Combine(folder,"age-events0")) &&
                File.Exists(Path.Combine(folder,"age-events1")));
            int room = int.Parse(File.ReadAllText(Path.Combine(folder,"room0")));
            var match = FindObjectsByType<ArenaPredictedMatch>(FindObjectsSortMode.None).Single(m => m.currentState.room==room);
            for (int i=0;i<32;i++)
                CombatEvents.Emit(ref match.currentState,new CombatEffect { kind=Cue.Rifle, slot=0, start=Vector2.zero,
                    end=Vector2.right, sequence=1000000+i });
        }
    }
}
#endif
