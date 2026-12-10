using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    sealed class WeaponSimulation
    {
        readonly ArenaMap map;
        ArenaRules Rules => map.rules;
        PhysicsScene PhysicsWorld => map.gameObject.scene.GetPhysicsScene();
        readonly ShotTargets targets;
        readonly BattleFrame frame;
        public WeaponSimulation(ArenaMap map, BattleFrame frame)
        {
            this.map = map;
            this.frame = frame;
            targets = new ShotTargets(map, frame);
        }

        public void FirePlayers(ref MatchState state)
        {
            // Both players commit against the same tick before either shot deals damage.
            bool first = CommitShot(state, ref state.first, 0);
            bool second = !map.match.practice && CommitShot(state, ref state.second, 1);
            if (first) ResolveShot(ref state, 0);
            if (second) ResolveShot(ref state, 1);
        }

        bool CommitShot(in MatchState state, ref FighterVitals shooter, int slot)
        {
            var input = frame.input[slot];
            var motion = frame.motion[slot];
            if (!input.fire || input.room != state.room || input.generation != state.generation || input.life != shooter.life || motion.life != shooter.life || shooter.health <= 0 ||
                input.sequence <= shooter.lastShot || shooter.cooldown > 0)
                return false;
            bool rifle = motion.gun == Gun.Rifle;
            if (!rifle && !map.match.practice && shooter.ammo <= 0)
                return false;

            shooter.lastShot = input.sequence;
            shooter.cooldown = rifle ? Rules.rifleInterval : Rules.rocketInterval;
            shooter.protection = 0;
            if (!rifle && !map.match.practice) shooter.ammo--;
            return true;
        }

        void ResolveShot(ref MatchState state, int slot)
        {
            var motor = map.motors[slot];
            var input = frame.input[slot];
            var motion = frame.motion[slot];
            bool rifle = motion.gun == Gun.Rifle;
            var aim = motion.aim;
            var tip = ArenaMap.Muzzle(motion.position, aim, motion.gun);
            var shoulder = ArenaMap.Shoulder(motion.position, motion.gun);
            bool blocked = PhysicsWorld.Raycast(shoulder, aim, out var hit, Vector2.Distance(shoulder, tip), ArenaMap.WorldMask);
            var shot = new CombatEffect { kind = rifle ? Cue.Rifle : Cue.Launch, slot = slot, sequence = input.sequence,
                                          start = blocked ? shoulder : tip, end = aim };
            if (!frame.replay && motor.isOwner)
                motor.LocalShot.Invoke(shot);

            if (!rifle)
            {
                CombatEvents.Emit(ref state, shot);
                var rocket = new RocketState { owner = slot, sequence = input.sequence, position = shot.start, direction = aim };
                if (blocked)
                    Explode(ref state, rocket, hit.point, true);
                else
                    state.rockets.Add(rocket);
                return;
            }

            bool wall = blocked || PhysicsWorld.Raycast(tip, aim, out hit, 26, ArenaMap.WorldMask);
            float distance = 0;
            int victim = blocked ? -1 : targets.FirstTarget(state, slot, new Ray(tip,aim), wall ? hit.distance : 26, 0, out distance);
            bool enemy = victim >= 0;
            shot.contact = enemy || wall;
            shot.end = enemy ? tip + aim * distance : wall ? (Vector2)hit.point : tip + aim * 26;
            CombatEvents.Emit(ref state, shot);
            if (enemy)
                DamageRules.Apply(map, ref state, slot, victim, Rules.rifleDamage, input.sequence);
        }

        public void Fly(ref MatchState state, int index, float delta)
        {
            var rocket = state.rockets[index];
            float travel = Rules.rocketSpeed * delta;
            var ray = new Ray(rocket.position, rocket.direction);
            const float radius = .085f;
            bool wall = PhysicsWorld.SphereCast(ray.origin, radius, ray.direction, out var hit, travel, ArenaMap.WorldMask);
            if (targets.FirstTarget(state, rocket.owner, ray, wall ? hit.distance : travel, radius, out float distance) >= 0)
            {
                state.rockets.RemoveAt(index);
                Explode(ref state, rocket, ray.GetPoint(distance), true);
                return;
            }
            if (wall)
            {
                state.rockets.RemoveAt(index);
                Explode(ref state, rocket, hit.point + hit.normal * .02f, true);
                return;
            }
            rocket.position += rocket.direction * travel;
            rocket.age += delta;
            if (rocket.age >= 3 || Mathf.Abs(rocket.position.x) > 10 || rocket.position.y > 8)
            {
                state.rockets.RemoveAt(index);
                Explode(ref state, rocket, rocket.position, false);
                return;
            }
            state.rockets[index] = rocket;
        }

        void Explode(ref MatchState state, RocketState rocket, Vector2 point, bool contact)
        {
            CombatEvents.Emit(ref state, new CombatEffect { kind = Cue.Explosion, slot = rocket.owner, sequence = rocket.sequence,
                                               start = rocket.position, end = point, contact = contact });
            if (!contact)
                return;
            if (state.mode == ArenaMode.Coop)
            {
                for (int i=0; i<state.enemies.Count; i++)
                    BlastDamage(ref state,rocket.sequence,rocket.owner,DamageRules.FirstEnemy+i,ArenaPredictedMotor.HurtBounds(state.enemies[i].position),point);
            }
            else
                BlastDamage(ref state,rocket.sequence,rocket.owner,1-rocket.owner,targets.HurtBounds(1-rocket.owner),point);
        }

        void BlastDamage(ref MatchState state,int sequence,int shooter,int target,Bounds bounds,Vector2 point)
        {
            Vector2 delta=(Vector2)bounds.ClosestPoint(point)-point;
            float distance=delta.magnitude;
            if(distance>Rules.blastRadius || PhysicsWorld.Raycast(point,delta.normalized,out _,distance,ArenaMap.WorldMask)) return;
            DamageRules.Apply(map, ref state,shooter,target,Mathf.CeilToInt(Mathf.Lerp(Rules.rocketDamage,10,distance/Rules.blastRadius)), sequence);
        }
    }
}
