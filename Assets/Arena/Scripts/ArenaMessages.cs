using PurrNet.Packing;
using PurrNet.Prediction;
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
    public enum RoomAction : byte
    {
        List,
        Create,
        Join,
        Ready,
        Leave
    }
    public enum Cue : byte
    {
        Rifle,
        Launch,
        Explosion,
        Hit,
        Kill
    }
    public struct RoomRequest : IPackedAuto
    {
        public RoomAction action;
        public int room;
    }
    public struct LobbyReply : IPackedAuto
    {
        public int room, slot;
        public ushort scene;
        public string notice;
        public RoomListing[] list;
    }
    public struct RoomListing : IPackedAuto
    {
        public int room, players;
        public Phase phase;
    }
    public struct FighterInput : IPackedAuto, IPredictedData
    {
        public int room, sequence, life;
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
        public int life;
        public void Dispose() { }
    }
    public struct FighterState : IPackedAuto
    {
        public FighterMotion motion;
        public float respawn, protection;
        public int health, score, ammo, ack;
        public Vector2 position => motion.position;
        public Vector2 aim => motion.aim;
        public Gun gun => motion.gun;
        public bool moving => motion.moving;
        public bool grounded => motion.grounded;
    }
    public struct RoomFrame : IPackedAuto
    {
        public int room, tick, winner;
        public Phase phase;
        public float clock;
        public FighterState first, second;
        public FighterState Get(int slot) => slot == 0 ? first : second;
    }
    public struct BattleCue : IPackedAuto
    {
        public int room, slot, id, sequence;
        public Cue kind;
        public Vector2 start, end;
        public bool contact;
    }
}
