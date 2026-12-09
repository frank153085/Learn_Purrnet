using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    public sealed class ArenaEffects : MonoBehaviour
    {
        public ParticleSystem muzzleFlash, sparks, explosion;
        public LineRenderer tracer;
        public GameObject rocketPrefab;
        public AudioClip metalImpact, rifleSound, launchSound, blastSound;
        public ArenaRules rules;
        readonly Dictionary<int, GameObject> rockets = new Dictionary<int, GameObject>();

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
            fx.Play(true);
            Destroy(fx.gameObject, 2f);
        }
        public void Present(BattleCue cue)
        {
            switch (cue.kind)
            {
            case Cue.Rifle:
                var line = Instantiate(tracer, transform);
                line.SetPosition(0, cue.start);
                line.SetPosition(1, cue.end);
                Destroy(line.gameObject, .055f);
                if (cue.contact)
                {
                    Burst(sparks, cue.end, (cue.start - cue.end).normalized);
                    GetComponent<AudioSource>().PlayOneShot(metalImpact, .5f);
                }
                break;
            case Cue.Launch:
                var rocket = Instantiate(rocketPrefab, cue.start, Quaternion.LookRotation(cue.end), transform);
                rockets.Add(cue.id, rocket);
                break;
            case Cue.Explosion:
                if (rockets.TryGetValue(cue.id, out var existing))
                {
                    Destroy(existing);
                    rockets.Remove(cue.id);
                }
                Burst(explosion, cue.end, Vector2.up);
                GetComponent<AudioSource>().PlayOneShot(blastSound, .75f);
                break;
            }
        }
        void Update()
        {
            foreach (var rocket in rockets.Values)
                rocket.transform.position += rocket.transform.forward * (rules.rocketSpeed * Time.deltaTime);
        }
        public void Clear()
        {
            foreach (var rocket in rockets.Values)
                Destroy(rocket);
            rockets.Clear();
        }
    }
}
