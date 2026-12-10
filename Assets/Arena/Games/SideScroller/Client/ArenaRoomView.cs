using System.Collections.Generic;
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

        sealed class EnemyView
        {
            public GameObject root;
            public Animator animator;
            public bool dead;
        }
        readonly List<EnemyView> enemies = new();
        static readonly int Moving = Animator.StringToHash("Moving");
        static readonly int Death = Animator.StringToHash("Death");
        static readonly int Idle = Animator.StringToHash("Idle");

        public void BindWave(ArenaMap map, MatchState confirmed)
        {
            gate.position = new Vector3(map.exit.bounds.min.x, 0, 0);
            ShowWave(confirmed);
        }

        public void ShowWave(MatchState state)
        {
            gate.gameObject.SetActive(!state.gateOpen);
            if (state.enemies.isDisposed) return;
            for (int i=enemies.Count-1; i>=state.enemies.Count; i--)
            {
                Destroy(enemies[i].root);
                enemies.RemoveAt(i);
            }
            for (int i=0; i<state.enemies.Count; i++)
            {
                var enemy = state.enemies[i];
                if (i == enemies.Count)
                {
                    var root = Instantiate(enemyPrefab, transform);
                    enemies.Add(new EnemyView { root = root, animator = root.GetComponentInChildren<Animator>() });
                }
                var view = enemies[i];
                view.root.transform.SetPositionAndRotation(enemy.position, Quaternion.Euler(0, enemy.aim.x >= 0 ? 90 : -90, 0));
                bool dead = enemy.health <= 0;
                if (view.dead != dead)
                {
                    view.dead = dead;
                    view.animator.Play(dead ? Death : Idle, 0, dead ? 1f : 0f);
                    view.animator.Update(0);
                }
                view.animator.SetBool(Moving, !dead && enemy.target < 0);
            }
        }

        public void React(int index, bool killed)
        {
            if (index < 0 || index >= enemies.Count) return;
            var view = enemies[index];
            if (view.dead) return;
            view.dead = killed;
            view.animator.Play(killed ? "Death" : "HitReact", 0, 0);
        }
    }
}
