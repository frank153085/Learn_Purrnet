using System;
using PurrNet.Pooling;
using PurrNet.Prediction;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    [RequireComponent(typeof(ArenaMap))]
    public sealed class ArenaPredictedMatch : PredictedIdentity<MatchState>
    {
        ArenaMap arena;
        ArenaMap Map => arena ? arena : arena = GetComponent<ArenaMap>();
        ArenaRules Rules => Map.rules;
        PhysicsScene PhysicsWorld => gameObject.scene.GetPhysicsScene();
        public bool practice;

        protected override MatchState GetInitialState() => new MatchState
        {
            winner = -1, phase = practice ? Phase.Playing : Phase.Waiting,
            first = Spawn(default), second = Spawn(default),
            rockets = DisposableList<RocketState>.Create(4), effects = DisposableList<CombatEffect>.Create(16)
        };

        FighterVitals Spawn(FighterVitals previous) => new FighterVitals
        {
            life = previous.life + 1, score = previous.score, lastShot = previous.lastShot,
            health = Rules.health, ammo = Rules.rocketsPerLife, protection = practice ? 0 : Rules.protectionSeconds,
            born = predictionManager ? predictionManager.localTickInContext : 0
        };

        internal void Begin(int room)
        {
            currentState.room = room;
            currentState.phase = Phase.Countdown;
            currentState.clock = 3;
        }

        internal void Forfeit(int winner) => Finish(ref currentState, winner);

        static void Finish(ref MatchState state, int winner)
        {
            state.phase = Phase.Results;
            state.winner = winner;
            state.clock = 0;
            state.rockets.Clear();
        }

        // Both motors have already consumed the inputs for this prediction tick.
        protected override void LateSimulate(ref MatchState state, float delta)
        {
            if (state.phase == Phase.Countdown)
            {
                state.clock -= delta;
                if (state.clock <= 0)
                {
                    state.clock = Rules.roundSeconds;
                    state.phase = Phase.Playing;
                }
                return;
            }
            if (state.phase != Phase.Playing)
                return;

            Advance(ref state.first, delta);
            Advance(ref state.second, delta);
            Fire(ref state, ref state.first, ref state.second, 0);
            if (!practice)
                Fire(ref state, ref state.second, ref state.first, 1);
            for (int i = state.rockets.Count - 1; i >= 0; i--)
                Fly(ref state, i, delta);

            if (!practice)
            {
                state.clock -= delta;
                if (Rules.IsFinished(state.clock, state.first.score, state.second.score, out int winner))
                    Finish(ref state, winner);
            }
        }

        void Advance(ref FighterVitals fighter, float delta)
        {
            if (fighter.health <= 0)
            {
                fighter.respawn -= delta;
                if (fighter.respawn <= 0)
                    fighter = Spawn(fighter);
                return;
            }
            fighter.cooldown = Mathf.Max(0, fighter.cooldown - delta);
            fighter.protection = Mathf.Max(0, fighter.protection - delta);
        }

        void Fire(ref MatchState state, ref FighterVitals shooter, ref FighterVitals target, int slot)
        {
            var motor = Map.motors[slot];
            var input = motor.currentInput;
            var motion = motor.currentState;
            if (!input.fire || input.life != shooter.life || motion.life != shooter.life || shooter.health <= 0 ||
                input.sequence <= shooter.lastShot || shooter.cooldown > 0)
                return;
            bool rifle = motion.gun == Gun.Rifle;
            if (!rifle && !practice && shooter.ammo <= 0)
                return;

            shooter.lastShot = input.sequence;
            shooter.cooldown = rifle ? Rules.rifleInterval : Rules.rocketInterval;
            shooter.protection = 0;
            var aim = motion.aim;
            var tip = ArenaMap.Muzzle(motion.position, aim, motion.gun);
            var shoulder = ArenaMap.Shoulder(motion.position, motion.gun);
            bool blocked = PhysicsWorld.Raycast(shoulder, aim, out var hit, Vector2.Distance(shoulder, tip), ArenaMap.WorldMask);
            var shot = new CombatEffect { kind = rifle ? Cue.Rifle : Cue.Launch, slot = slot, sequence = input.sequence,
                                          start = blocked ? shoulder : tip, end = aim };
            if (motor.isOwner)
                motor.LocalShot.Invoke(shot);

            if (!rifle)
            {
                if (!practice)
                    shooter.ammo--;
                Emit(ref state, shot);
                var rocket = new RocketState { owner = slot, sequence = input.sequence, position = shot.start, direction = aim };
                if (blocked)
                    Explode(ref state, rocket, hit.point, true);
                else
                    state.rockets.Add(rocket);
                return;
            }

            bool wall = blocked || PhysicsWorld.Raycast(tip, aim, out hit, 26, ArenaMap.WorldMask);
            float distance = 0;
            bool enemy = !blocked && target.health > 0 &&
                         HitFighter(1 - slot, target, new Ray(tip, aim), wall ? hit.distance : 26, out distance);
            shot.contact = enemy || wall;
            shot.end = enemy ? tip + aim * distance : wall ? (Vector2)hit.point : tip + aim * 26;
            Emit(ref state, shot);
            if (enemy)
                Damage(ref state, ref shooter, ref target, slot, Rules.rifleDamage);
        }

        bool HitFighter(int slot, FighterVitals target, Ray ray, float limit, out float distance)
        {
            var motor = Map.motors[slot];
            var history = predictionManager.lagCompensation;
            var shooter = Map.motors[1 - slot];
            ulong now = predictionManager.localTickInContext;
            double viewed = shooter.lagCompensationTick - predictionManager.GetLagCompensationRelayOffset(shooter.owner, now);
            double tick = Math.Max(target.born, Math.Max(now - predictionManager.maxLagCompensationTicks, viewed));
            if (motor.hasHitHistory && history.TryResolve(tick, out _, out _))
            {
                bool hit = history.Raycast(tick, ray, out var result, limit, 1 << (ArenaMap.FighterLayer + slot));
                distance = hit ? result.distance : 0;
                return hit;
            }
            return HurtBounds(slot).IntersectRay(ray, out distance) && distance <= limit;
        }

        Bounds HurtBounds(int slot) => ArenaPredictedMotor.HurtBounds(Map.motors[slot].currentState.position);

        void Fly(ref MatchState state, int index, float delta)
        {
            var rocket = state.rockets[index];
            float travel = Rules.rocketSpeed * delta;
            var ray = new Ray(rocket.position, rocket.direction);
            const float radius = .085f;
            bool wall = PhysicsWorld.SphereCast(ray.origin, radius, ray.direction, out var hit, travel, ArenaMap.WorldMask);
            int victim = 1 - rocket.owner;
            var bounds = HurtBounds(victim);
            bounds.Expand(2 * radius);
            if (state.Get(victim).health > 0 && bounds.IntersectRay(ray, out float distance) &&
                distance <= (wall ? hit.distance : travel))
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
            Emit(ref state, new CombatEffect { kind = Cue.Explosion, slot = rocket.owner, sequence = rocket.sequence,
                                               start = rocket.position, end = point, contact = contact });
            if (!contact)
                return;
            int victim = 1 - rocket.owner;
            Vector2 nearest = HurtBounds(victim).ClosestPoint(point);
            Vector2 delta = nearest - point;
            float distance = delta.magnitude;
            if (distance > Rules.blastRadius || PhysicsWorld.Raycast(point, delta.normalized, out _, distance, ArenaMap.WorldMask))
                return;
            int amount = Mathf.CeilToInt(Mathf.Lerp(Rules.rocketDamage, 10, distance / Rules.blastRadius));
            if (rocket.owner == 0)
                Damage(ref state, ref state.first, ref state.second, 0, amount);
            else
                Damage(ref state, ref state.second, ref state.first, 1, amount);
        }

        void Damage(ref MatchState state, ref FighterVitals attacker, ref FighterVitals victim, int slot, int amount)
        {
            if (victim.health <= 0 || victim.protection > 0)
                return;
            victim.health = Mathf.Max(0, victim.health - amount);
            var cue = new CombatEffect { kind = Cue.Hit, slot = slot, id = 1 - slot, contact = true };
            Emit(ref state, cue);
            if (victim.health > 0)
                return;
            victim.respawn = Rules.respawnSeconds;
            attacker.score++;
            cue.kind = Cue.Kill;
            Emit(ref state, cue);
        }

        static void Emit(ref MatchState state, CombatEffect effect)
        {
            effect.serial = ++state.effectSerial;
            if (state.effects.Count >= 32)
                state.effects.RemoveAt(0);
            state.effects.Add(effect);
        }

        // Interpolation returns a borrowed view. PurrDiction owns and duplicates the lists in history.
        protected override MatchState Interpolate(MatchState from, MatchState to, float t) => to;

        internal MatchState Confirmed => isServer ? currentState :
            TryGetLatestVerifiedState(out _, out var state) ? state : default;

        public MatchView ConfirmedView()
        {
            var state = Confirmed;
            return new MatchView
            {
                room = state.room, phase = state.phase, clock = state.clock, winner = state.winner,
                first = state.first.WithMotion(Map.motors[0].ConfirmedMotion),
                second = state.second.WithMotion(Map.motors[1].ConfirmedMotion)
            };
        }
    }
}
