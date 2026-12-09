using UnityEngine;

namespace LearnPurrnet.Arena
{
    static class SideScrollerMovement
    {
        // Called from the motor's prediction tick on every peer.
        public static void Move(ArenaMap map, ref FighterMotion s, FighterInput input, float dt)
        {
            const float radius = .32f, height = 1.92f;
            var p = s.position;
            if (input.jump && s.grounded)
                s.verticalSpeed = map.rules.jumpSpeed;
            s.verticalSpeed -= map.rules.gravity * dt;
            float x = Mathf.Clamp(p.x + Mathf.Clamp(input.move, -1, 1) * map.rules.runSpeed * dt, -ArenaMap.Limit, ArenaMap.Limit);
            if (map.exit && !map.match.currentState.gateOpen)
                x = Mathf.Min(x, map.exit.bounds.min.x - radius);
            foreach (var box in map.cover)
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
            foreach (var box in map.cover)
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
