using UnityEngine;

namespace LearnPurrnet.Arena
{
    public sealed class ArenaRoomView : MonoBehaviour
    {
        public Camera vista;
        public ArenaEffects effects;
        public ArenaFighterView fighterPrefab;
        public GameObject enemyPrefab;
        public Transform gate;
        Animator[] enemies;
        static readonly int Moving = Animator.StringToHash("Moving");

        public void BindWave(ArenaMap map)
        {
            gate.gameObject.SetActive(true);
            gate.position = new Vector3(map.exit.bounds.min.x, 0, 0);
            enemies = new Animator[map.patrols.Length];
            for (int i = 0; i < enemies.Length; i++)
            {
                var actor = Instantiate(enemyPrefab, map.patrols[i].position, Quaternion.identity, transform);
                enemies[i] = actor.GetComponentInChildren<Animator>();
            }
        }

        public void ShowWave(MatchState state)
        {
            if (enemies == null)
                return;
            gate.gameObject.SetActive(!state.gateOpen);
            for (int i = 0; i < enemies.Length && i < state.enemies.Count; i++)
            {
                var e = state.enemies[i];
                var actor = enemies[i];
                actor.transform.position = e.position;
                actor.transform.rotation = Quaternion.Euler(0, e.aim.x >= 0 ? 90 : -90, 0);
                actor.SetBool(Moving, e.health > 0 && e.target < 0);
            }
        }

        public void React(int index, bool killed)
        {
            if (enemies != null && index >= 0 && index < enemies.Length)
                enemies[index].Play(killed ? "Death" : "HitReact", 0, 0);
        }
    }
}
