using PurrNet.Packing;

namespace LearnPurrnet.Arena
{
    public enum DebugAction : byte { Inspect, Pause, Step, Resume, Record, Export, Replay }

    public struct RoomDebugRequest : IPackedAuto
    {
        public int room, generation, revision;
        public DebugAction action;
    }

    public struct RoomDebugInfo : IPackedAuto
    {
        public int room, generation, revision, gameTick;
        public ulong networkTick;
        public string map, stage, seats, details, result;
        public bool supported, paused, recording, mayControl;
    }

    // Games opt in to inspection. Only tick-driven games implement the control interface.
    public interface IGameInspection { string Describe(); }

    public interface IGameDebugControl : IGameInspection
    {
        bool Paused { get; }
        bool Recording { get; }
        int GameTick { get; }
        string Execute(DebugAction action);
    }
}
