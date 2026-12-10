using PurrNet.Packing;
using PurrNet.Prediction;
using PurrNet.Pooling;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    public enum Gun : byte
    {
        Rifle,
        Launcher
    }
    public enum Phase : byte
    {
        Waiting,
        Countdown,
        Playing,
        Results
    }
    public enum Cue : byte
    {
        Rifle,
        Launch,
        Explosion,
        Hit,
        Kill
    }
    public struct FighterInput : IPackedAuto, IPredictedData
    {
        public int sequence, life, room, generation;
        public float move;
        public Vector2 aim;
        public bool jump, fire;
        public Gun gun;
        public void Dispose() { }
    }
    public struct FighterMotion : IPredictedData<FighterMotion>
    {
        public Vector2 position, aim;
        public float verticalSpeed;
        public bool grounded, moving, canMove;
        public Gun gun;
        public int life, sequence;
        public void Dispose() { }
    }
    // The HUD combines the confirmed match state with the two confirmed motor poses.
    public struct FighterState
    {
        public FighterMotion motion;
        public int health, score, ammo;
        public float respawn, protection;
        public Vector2 position => motion.position;
        public Vector2 aim => motion.aim;
        public Gun gun => motion.gun;
        public bool moving => motion.moving;
        public bool grounded => motion.grounded;
    }

    public struct MatchView
    {
        public int room, generation, winner, remaining;
        public ArenaMode mode;
        public bool gateOpen;
        public Phase phase;
        public float clock;
        public FighterState first, second;
        public FighterState Get(int slot) => slot == 0 ? first : second;
    }

    public struct FighterVitals : IPackedAuto
    {
        public int life, health, score, ammo, lastShot;
        public ulong born;
        public float respawn, protection, cooldown;
        public FighterState WithMotion(FighterMotion motion) => new FighterState
        {
            motion = motion, health = health, score = score, ammo = ammo, respawn = respawn, protection = protection
        };
    }

    public struct EnemyState : IPackedAuto
    {
        public Vector2 position, aim;
        public int health, target, direction;
        public float cooldown;
    }

    public struct RocketState : IPackedAuto
    {
        public int owner, sequence;
        public Vector2 position, direction;
        public float age;
    }

    public struct CombatEffect : IPackedAuto
    {
        public int serial, slot, id, sequence;
        public Cue kind;
        public Vector2 start, end;
        public bool contact;
    }

    public struct MatchState : IPredictedData<MatchState>, IDuplicate<MatchState>
    {
        public int room, generation, winner, effectSerial;
        public bool gateOpen, debugPaused, tracing;
        public int gameTick;
        public ArenaMode mode;
        public DisposableList<EnemyState> enemies;
        public int LivingEnemies
        {
            get
            {
                int count=0;
                for(int i=0;i<enemies.Count;i++) if(enemies[i].health>0)count++;
                return count;
            }
        }
        public Phase phase;
        public float clock;
        public FighterVitals first, second;
        public DisposableList<RocketState> rockets;
        // Recent effects survive skipped network frames. The view consumes each confirmed serial once.
        public DisposableList<CombatEffect> effects;

        public FighterVitals Get(int slot) => slot == 0 ? first : second;

        public ushort GameId => mode == ArenaMode.Coop ? ShooterGame.Coop : ShooterGame.Duel;
        public MatchState Duplicate()
        {
            long stamp = RoomTiming.Start();
            var copy = this;
            copy.enemies = enemies.Duplicate();
            copy.rockets = rockets.Duplicate();
            copy.effects = effects.Duplicate();
            RoomTiming.End(room, generation, GameId, "MatchHistoryCopy", stamp);
            return copy;
        }

        public void Dispose()
        {
            enemies.Dispose();
            rockets.Dispose();
            effects.Dispose();
        }
    }
}
