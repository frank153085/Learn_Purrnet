using UnityEngine;

namespace LearnPurrnet.Arena
{
    [CreateAssetMenu(menuName = "Arena/Match rules")]
    public sealed class ArenaRules : ScriptableObject
    {
        public int health = 100, winningScore = 5, rocketsPerLife = 2;
        public float roundSeconds = 180, respawnSeconds = 3, protectionSeconds = 1;
        public float runSpeed = 5.3f, jumpSpeed = 10, gravity = 24;
        public float rifleInterval = .15f, rocketInterval = .7f, rocketSpeed = 8, blastRadius = 2.5f;
        public int rifleDamage = 20, rocketDamage = 80;
        public const float Step = 1f / 30f;
        public bool IsFinished(float remaining, int first, int second, out int winner)
        {
            winner = first == second ? -1 : first > second ? 0 : 1;
            return remaining <= 0 || Mathf.Max(first, second) >= winningScore;
        }
    }
}
