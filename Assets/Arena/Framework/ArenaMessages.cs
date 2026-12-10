using PurrNet.Packing;

namespace LearnPurrnet.Arena
{
    public enum RoomStage : byte { Waiting, Loading, Running, Recycling }

    public enum RoomAction : byte
    {
        List,
        Create,
        Join,
        Ready,
        Leave,
        Restart
    }
    public static class RoomNotice
    {
        public const string RestartFailed = "restart-failed";
        public const string AlreadyInRoom = "already-in-room";
        public const string MapUnavailable = "map-unavailable";
        public const string RoomUnavailable = "room-unavailable";
        public const string LoadTimeout = "load-timeout";
        public const string InitialLoadTimeout = "initial-load-timeout";
        public const string RoomsFull = "rooms-full";
        public const string PlaySeatsFull = "play-seats-full";
        public const string LoadQueued = "scene-load-queued";
        public const string RoomFault = "room-fault";

        public static string Display(string code) => code switch
        {
            RestartFailed => "重开失败，保留当前对局",
            AlreadyInRoom => "请先离开当前房间",
            MapUnavailable => "地图加载失败",
            RoomUnavailable => "该房间不可加入",
            LoadTimeout => "重开加载超时，已保留当前对局",
            InitialLoadTimeout => "房间加载超时，已返回大厅",
            RoomsFull => "房间数已满，可以加入已有房间",
            PlaySeatsFull => "战斗席位已满，可以留在大厅等候",
            LoadQueued => "场景加载已排队，轮到本房时会自动开始",
            RoomFault => "本房发生错误，已返回大厅",
            _ => code
        };
    }

    public struct RoomRequest : IPackedAuto
    {
        public RoomAction action;
        public int room, generation;
        public ushort game;
    }
    public struct RoomMembership : IPackedAuto
    {
        public int room, slot, generation, players;
        public RoomStage stage;
        public string status;
        public int capacity;
        public ushort game;
        public bool canRestart, selfReady, readyReply;
        public ushort scene;
        public string notice;
    }
    public struct LobbyDirectorySnapshot : IPackedAuto
    {
        public RoomListing[] rooms;
    }
    public struct RoomListing : IPackedAuto
    {
        public int room, players;
        public RoomStage stage;
        public string status;
        public int capacity;
        public ushort game;
    }
}
