using UnityEngine;

namespace LearnPurrnet.Arena
{
    public sealed class ArenaMap : MonoBehaviour
    {
        public ArenaMode authoredMode;
        public ArenaRules rules;
        public BoxCollider[] cover;
        public Transform[] patrols;
        public BoxCollider exit;
        public Transform[] spawns;
        public ArenaPredictedMotor[] motors;
        internal RoundContext round;
        internal bool RoundStopped => round != null && (!round.Active || round.Failure != null);
        ArenaPredictedMatch cachedMatch;
        public ArenaPredictedMatch match => cachedMatch ? cachedMatch : cachedMatch = GetComponent<ArenaPredictedMatch>();
        public const int WorldLayer = 8, FighterLayer = 9;
        public const int WorldMask = 1 << WorldLayer;
        public const float Limit = 8.1f;

        public static Vector2 Shoulder(Vector2 feet, Gun gun) => feet + Vector2.up *
                                                                            (gun == Gun.Rifle ? 1.36f : 1.53f);
        public static Vector2 Muzzle(Vector2 feet, Vector2 aim,
                                     Gun gun) => Shoulder(feet, gun) + aim * (gun == Gun.Rifle ? 1.22f : .91f);

        public FighterMotion SpawnMotion(int slot, int life) => new FighterMotion
        {
            position = spawns[slot].position,
            aim = slot == 0 ? Vector2.right : Vector2.left,
            grounded = true,
            life = life
        };
    }
}
