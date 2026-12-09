using System;
using System.Collections.Generic;
using PurrNet.Modules;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace LearnPurrnet.Arena
{
    // One instance owns every mutable combat object in a match. The range uses the same rules locally.
    public sealed class ArenaBattle : IDisposable
    {
        struct Missile
        {
            public int id, owner;
            public Vector2 position, direction;
            public float age;
        }
        readonly ArenaMap map;
        readonly ArenaRules rules;
        readonly PhysicsScene physics;
        readonly RollbackModule history;
        readonly bool practice;
        readonly ArenaPredictedMotor[] motors;
        readonly FighterState[] states = new FighterState[2];
        readonly BoxCollider[] hurt = new BoxCollider[2];
        readonly float[] cooldown = new float[2];
        readonly double[] born = new double[2];
        readonly List<Missile> missiles = new List<Missile>();
        int nextMissile, tick;
        public event Action<BattleCue> OnCue;
        public int ActiveMissiles => missiles.Count;
        public FighterState Get(int slot) => states[slot];

        public ArenaBattle(ArenaMap map, bool practice, RollbackModule history = null,
                           ArenaPredictedMotor[] motors = null)
        {
            this.map = map;
            this.practice = practice;
            this.history = history;
            this.motors = motors;
            rules = map.rules;
            physics = map.gameObject.scene.GetPhysicsScene();
            for (int i = 0; i < 2; i++)
            {
                var proxy = new GameObject("Fighter hitbox " + i);
                proxy.transform.SetParent(map.transform, false);
                proxy.layer = ArenaMap.FighterLayer + i;
                hurt[i] = proxy.AddComponent<BoxCollider>();
                hurt[i].size = new Vector3(.67f, 1.91f, .65f);
                hurt[i].center = Vector3.up * .955f;
                Spawn(i, 0);
                history?.Register(hurt[i], .3f);
            }
        }
        void Spawn(int slot, double now)
        {
            ref var s = ref states[slot];
            int score = s.score, ack = s.ack;
            var motion = map.SpawnMotion(slot, s.motion.life + 1);
            motion.canMove = motors == null || tick > 0;
            s = new FighterState { motion = motion,
                                   health = rules.health,
                                   score = score,
                                   ammo = rules.rocketsPerLife,
                                   ack = ack,
                                   protection = practice ? 0 : rules.protectionSeconds };
            if (motors != null)
                motors[slot].currentState = motion;
            born[slot] = now;
            cooldown[slot] = 0;
            hurt[slot].transform.position = s.position;
            hurt[slot].enabled = true;
        }
        public void Step(FighterInput first, FighterInput second, double serverTick)
        {
            tick++;
            Advance(0, first, serverTick);
            Advance(1, second, serverTick);
            Physics.SyncTransforms();
            if (physics != Physics.defaultPhysicsScene)
                physics.Simulate(ArenaRules.Step);
            Fire(0, first, serverTick);
            Fire(1, second, serverTick);
            for (int i = missiles.Count - 1; i >= 0; i--)
                UpdateMissile(i);
        }
        void Advance(int slot, FighterInput input, double now)
        {
            ref var s = ref states[slot];
            s.ack = Math.Max(s.ack, input.sequence);
            if (s.health <= 0)
            {
                s.respawn -= ArenaRules.Step;
                if (s.respawn <= 0)
                    Spawn(slot, now);
                return;
            }
            cooldown[slot] -= ArenaRules.Step;
            s.protection = Mathf.Max(0, s.protection - ArenaRules.Step);
            if (practice && slot == 1)
                return;
            if (motors == null)
                map.Move(ref s.motion, input, ArenaRules.Step);
            else
                s.motion = motors[slot].currentState;
            hurt[slot].transform.position = s.position;
        }
        void Fire(int slot, FighterInput input, double now)
        {
            ref var s = ref states[slot];
            if (!input.fire || s.health <= 0 || cooldown[slot] > 0 || (practice && slot == 1))
                return;
            if (s.gun == Gun.Launcher && s.ammo == 0 && !practice)
                return;
            s.protection = 0;
            var tip = ArenaMap.Muzzle(s.position, s.aim, s.gun);
            var shoulder = ArenaMap.Shoulder(s.position, s.gun);
            bool blocked =
                physics.Raycast(shoulder, s.aim, out var hit, Vector2.Distance(shoulder, tip), ArenaMap.WorldMask);
            if (s.gun == Gun.Rifle)
            {
                cooldown[slot] = rules.rifleInterval;
                int mask = ArenaMap.WorldMask | (1 << (ArenaMap.FighterLayer + 1 - slot));
                double viewed = motors == null ? now : motors[slot].OpponentHistoryTick(now);
                double rewind = Math.Max(born[1 - slot], Math.Max(now - .15 / ArenaRules.Step, Math.Min(now, viewed)));
                bool contact =
                    blocked || (history != null ? history.Raycast(rewind, new Ray(tip, s.aim), out hit, 26, mask)
                                                : physics.Raycast(tip, s.aim, out hit, 26, mask));
                Vector2 end = contact ? (Vector2)hit.point : tip + s.aim * 26;
                Emit(Cue.Rifle, slot, 0, blocked ? shoulder : tip, end, contact, input.sequence);
                if (contact && hit.collider == hurt[1 - slot])
                    Damage(slot, 1 - slot, rules.rifleDamage);
            }
            else
            {
                cooldown[slot] = rules.rocketInterval;
                if (!practice)
                    s.ammo--;
                var m = new Missile { id = ++nextMissile, owner = slot, position = blocked ? shoulder : tip,
                                      direction = s.aim };
                Emit(Cue.Launch, slot, m.id, m.position, m.direction, true, input.sequence);
                if (blocked)
                    Explode(m, hit.point);
                else
                    missiles.Add(m);
            }
        }
        void UpdateMissile(int index)
        {
            var m = missiles[index];
            float distance = rules.rocketSpeed * ArenaRules.Step;
            int mask = ArenaMap.WorldMask | (1 << (ArenaMap.FighterLayer + 1 - m.owner));
            if (physics.SphereCast(m.position, .085f, m.direction, out var hit, distance, mask))
            {
                missiles.RemoveAt(index);
                Explode(m, (Vector2)hit.point + (Vector2)hit.normal * .02f);
                return;
            }
            m.position += m.direction * distance;
            m.age += ArenaRules.Step;
            if (m.age >= 3 || Mathf.Abs(m.position.x) > 10 || m.position.y > 8)
            {
                missiles.RemoveAt(index);
                Emit(Cue.Explosion, m.owner, m.id, m.position, m.position, false);
            }
            else
                missiles[index] = m;
        }
        void Explode(Missile m, Vector2 point)
        {
            Emit(Cue.Explosion, m.owner, m.id, m.position, point, true);
            int other = 1 - m.owner;
            Vector2 nearest = hurt[other].ClosestPoint(point);
            Vector2 delta = nearest - point;
            if (delta.magnitude > rules.blastRadius ||
                physics.Raycast(point, delta.normalized, out _, delta.magnitude, ArenaMap.WorldMask))
                return;
            Damage(m.owner, other,
                   Mathf.CeilToInt(Mathf.Lerp(rules.rocketDamage, 10, delta.magnitude / rules.blastRadius)));
        }
        void Damage(int attacker, int victim, int damage)
        {
            ref var s = ref states[victim];
            if (s.health <= 0 || s.protection > 0)
                return;
            s.health = Mathf.Max(0, s.health - damage);
            Emit(Cue.Hit, attacker, victim, s.position, s.position, true);
            if (s.health != 0)
                return;
            s.motion.moving = false;
            s.motion.canMove = false;
            if (motors != null)
                motors[victim].currentState = s.motion;
            s.respawn = rules.respawnSeconds;
            states[attacker].score++;
            hurt[victim].enabled = false;
            Emit(Cue.Kill, attacker, victim, s.position, s.position, true);
        }
        void Emit(Cue kind, int slot, int id, Vector2 start, Vector2 end, bool contact,
                  int sequence = 0) => OnCue?.Invoke(new BattleCue { kind = kind, slot = slot, id = id,
                                                                     start = start, end = end, contact = contact,
                                                                     sequence = sequence });
        public RoomFrame Frame(int room, Phase phase, float clock,
                               int winner) => new RoomFrame { room = room,       tick = tick,     phase = phase,
                                                              clock = clock,     winner = winner, first = states[0],
                                                              second = states[1] };
        public void Dispose()
        {
            foreach (var box in hurt)
            {
                history?.Unregister(box);
                if (box)
                {
                    box.enabled = false;
                    Object.Destroy(box.gameObject);
                }
            }
            missiles.Clear();
        }
    }
}
