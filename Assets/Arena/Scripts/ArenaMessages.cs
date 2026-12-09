using PurrNet.Packing;

namespace LearnPurrnet.Arena
{
    public enum RoomAction : byte
    {
        List,
        Create,
        Join,
        Ready,
        Leave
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
}
