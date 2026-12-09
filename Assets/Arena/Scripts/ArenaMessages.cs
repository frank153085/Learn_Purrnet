using PurrNet.Packing;

namespace LearnPurrnet.Arena
{
    public enum ArenaMode : byte { Duel, Coop }

    public enum RoomAction : byte
    {
        List,
        Create,
        Join,
        Ready,
        Leave,
        Restart
    }
    internal static class RoomNotice
    {
        internal const string RestartFailed = "restart-failed";
        internal const string AlreadyInRoom = "already-in-room";
        internal const string MapUnavailable = "map-unavailable";
        internal const string RoomUnavailable = "room-unavailable";
        internal const string LoadTimeout = "load-timeout";

        public static string Display(string code) => code switch
        {
            RestartFailed => "重开失败，保留当前对局",
            AlreadyInRoom => "请先离开当前房间",
            MapUnavailable => "地图加载失败",
            RoomUnavailable => "该房间不可加入",
            LoadTimeout => "新地图加载超时",
            _ => code
        };
    }

    public struct RoomRequest : IPackedAuto
    {
        public RoomAction action;
        public int room, generation;
        public ArenaMode mode;
    }
    public struct LobbyReply : IPackedAuto
    {
        public int room, slot, generation;
        public ArenaMode mode;
        public bool canRestart;
        public ushort scene;
        public string notice;
        public RoomListing[] list;
    }
    public struct RoomListing : IPackedAuto
    {
        public int room, players;
        public Phase phase;
        public ArenaMode mode;
    }
}
