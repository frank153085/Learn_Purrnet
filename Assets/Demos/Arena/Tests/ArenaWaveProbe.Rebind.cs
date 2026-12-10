#if ARENA_SMOKE
using System.Collections;
using System.Linq;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    public sealed partial class ArenaWaveProbe
    {
        IEnumerator CheckRebind()
        {
            Mark("age-events"+id);
            var old = lobby.Shooter();
            yield return new WaitUntil(() => old.map.match.Confirmed.effects.Count == 32 &&
                old.map.match.Confirmed.effects.All(e => e.kind == Cue.Rifle));
            int serial = old.map.match.Confirmed.effectSerial;
            var original = old.View;
            old.Hide();
            yield return new WaitUntil(() => lobby.Shooter() && lobby.Shooter() != old);
            var play = lobby.Shooter();
            int replayed = 0;
            play.ConfirmedEffect += _ => replayed++;
            yield return null;
            yield return null;
            var enemies = play.View.GetComponentsInChildren<Animator>().Where(anim =>
                !anim.GetComponentInParent<ArenaFighterView>()).ToArray();
            Check(!original && play.map.match.Confirmed.effectSerial == serial && replayed == 0 &&
                play.ConfirmedHits == 0 && !play.View.gate.gameObject.activeSelf &&
                !play.View.effects.GetComponent<AudioSource>().isPlaying &&
                play.View.effects.transform.childCount == 0, "rebound view replayed historical effects");
            Check(enemies.Length == 3 && enemies.All(actor => actor.GetCurrentAnimatorStateInfo(0).IsName("Death") &&
                actor.GetCurrentAnimatorStateInfo(0).normalizedTime >= .99f), "rebound enemies lost their death pose");
            Mark("rebound"+id, $"serial={serial} deaths={enemies.Length} old-effects={replayed}");
        }
    }
}
#endif
