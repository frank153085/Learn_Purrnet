using System.Collections.Generic;
using UnityEngine;
using PurrNet.Pooling;

namespace LearnPurrnet.Arena
{
    public sealed class ArenaEffects : MonoBehaviour
    {
#if ARENA_SMOKE
        public System.Action<string> instanceCreated;
#endif
        public ParticleSystem muzzleFlash, sparks, explosion;
        public LineRenderer tracer;
        public GameObject rocketPrefab;
        public AudioClip metalImpact, rifleSound, launchSound, blastSound;
        readonly Dictionary<(int, int), GameObject> rockets = new Dictionary<(int, int), GameObject>();
        readonly List<(int, int)> missing = new List<(int, int)>();

        public void Flash(Vector2 position, Vector2 direction, Gun gun)
        {
            Burst(muzzleFlash, position, direction);
            GetComponent<AudioSource>().PlayOneShot(gun == Gun.Rifle ? rifleSound : launchSound, .62f);
        }
        void Burst(ParticleSystem prefab, Vector2 point, Vector2 direction)
        {
            var fx = Instantiate(
                prefab, point,
                Quaternion.LookRotation(direction.sqrMagnitude > .001f ? (Vector3)direction : Vector3.up),
                transform);
#if ARENA_SMOKE
            instanceCreated?.Invoke(prefab == muzzleFlash ? "muzzle" : prefab == explosion ? "explosion" : "sparks");
#endif
            fx.Play(true);
            Destroy(fx.gameObject, 2f);
        }
        public void Present(CombatEffect cue)
        {
            switch (cue.kind)
            {
            case Cue.Rifle:
                var line = Instantiate(tracer, transform);
#if ARENA_SMOKE
                instanceCreated?.Invoke("tracer");
#endif
                line.SetPosition(0, cue.start);
                line.SetPosition(1, cue.end);
                Destroy(line.gameObject, .055f);
                if (cue.contact)
                {
                    Burst(sparks, cue.end, (cue.start - cue.end).normalized);
                    GetComponent<AudioSource>().PlayOneShot(metalImpact, .5f);
                }
                break;
            case Cue.Explosion:
                Burst(explosion, cue.end, Vector2.up);
                GetComponent<AudioSource>().PlayOneShot(blastSound, .75f);
                break;
            }
        }
        public void ShowRockets(DisposableList<RocketState> active)
        {
            if (active.isDisposed)
                return;
            missing.Clear();
            foreach (var key in rockets.Keys)
                missing.Add(key);
            for (int i = 0; i < active.Count; i++)
            {
                var rocket = active[i];
                var key = (rocket.owner, rocket.sequence);
                missing.Remove(key);
                if (!rockets.TryGetValue(key, out var model))
                {
                    model = Instantiate(rocketPrefab, rocket.position, Quaternion.LookRotation(rocket.direction), transform);
#if ARENA_SMOKE
                    instanceCreated?.Invoke("rocket");
#endif
                    rockets.Add(key, model);
                }
                model.transform.position = rocket.position;
            }
            foreach (var key in missing)
            {
                Destroy(rockets[key]);
                rockets.Remove(key);
            }
        }
    }
}
