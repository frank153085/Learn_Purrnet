using UnityEngine;

namespace LearnPurrnet.Arena
{
    public sealed class ArenaMap : MonoBehaviour
    {
        public ArenaRules rules;
        public BoxCollider[] cover;
        public Transform[] patrols;
        public BoxCollider exit;
        public Transform[] spawns;
        public ArenaPredictedMotor[] motors;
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

        // Called from the motor's prediction tick on every peer.
        public void Move(ref FighterMotion s, FighterInput input, float dt)
        {
            const float radius = .32f, height = 1.92f;
            var p = s.position;
            if (input.jump && s.grounded)
                s.verticalSpeed = rules.jumpSpeed;
            s.verticalSpeed -= rules.gravity * dt;
            float x = Mathf.Clamp(p.x + Mathf.Clamp(input.move, -1, 1) * rules.runSpeed * dt, -Limit, Limit);
            if (exit && !match.currentState.gateOpen)
                x = Mathf.Min(x, exit.bounds.min.x - radius);
            foreach (var box in cover)
            {
                var b = box.bounds;
                if (p.y >= b.max.y - .001f || p.y + height <= b.min.y)
                    continue;
                if (x > p.x && p.x + radius <= b.min.x + .001f)
                    x = Mathf.Min(x, b.min.x - radius);
                if (x < p.x && p.x - radius >= b.max.x - .001f)
                    x = Mathf.Max(x, b.max.x + radius);
            }
            float y = p.y + s.verticalSpeed * dt;
            float floor = 0;
            foreach (var box in cover)
            {
                var b = box.bounds;
                if (x + radius <= b.min.x + .001f || x - radius >= b.max.x - .001f)
                    continue;
                if (p.y >= b.max.y - .001f)
                    floor = Mathf.Max(floor, b.max.y);
                if (s.verticalSpeed > 0 && p.y + height <= b.min.y && y + height > b.min.y)
                {
                    y = b.min.y - height;
                    s.verticalSpeed = 0;
                }
            }
            s.grounded = y <= floor && s.verticalSpeed <= 0;
            if (s.grounded)
            {
                y = floor;
                s.verticalSpeed = 0;
            }
            s.moving = Mathf.Abs(x - p.x) > .0001f;
            s.position = new Vector2(x, y);
            s.aim = input.aim.sqrMagnitude > .01f ? input.aim.normalized : s.aim;
            s.gun = input.gun;
        }
    }
}
