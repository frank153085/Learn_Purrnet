#if ARENA_SMOKE
using System.Collections;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    public sealed partial class ArenaWaveProbe
    {
        // Replayable link profile aligned to a confirmed game condition on the second co-op client.
        IEnumerator DisruptFinalKill()
        {
            var original = lobby.transport.networkSimulation;
            var profile = original;
            foreach (int latency in new[] { 40, 160, 80 })
            {
                profile.minLatency = profile.maxLatency = latency;
                lobby.transport.networkSimulation = profile;
                yield return new WaitForSecondsRealtime(.35f);
            }
            yield return new WaitUntil(() => bound && bound.map.match.Confirmed.LivingEnemies == 1);
            profile.packetLossChance = 100;
            lobby.transport.networkSimulation = profile;
            yield return new WaitForSecondsRealtime(.25f);
            Mark("blackout");
            yield return new WaitForSecondsRealtime(.85f);
            Check(!bound.map.match.Confirmed.gateOpen, "gate snapshot arrived during link interruption");
            lobby.transport.networkSimulation = original;
            yield return new WaitUntil(() => bound.map.match.Confirmed.gateOpen);
            Check(bound.map.match.Confirmed.LivingEnemies == 0, "gate and enemy snapshots diverged after outage");
            Mark("link-restored", "latency_ms=40,160,80; stages_ms=350; loss=100%; interruption_ms=1100; baseline_loss=2%");
        }
    }
}
#endif
