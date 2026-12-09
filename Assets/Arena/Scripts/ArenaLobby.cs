using System;
using System.Linq;
using PurrNet;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    public sealed class ArenaLobby : MonoBehaviour
    {
        public NetworkManager net;
        public UDPTransport transport;
        public Camera lobbyCamera;
        public ArenaPlay Play { get; private set; }
        public LobbyReply Membership { get; private set; }
        public RoomFrame Latest { get; private set; }
        public bool serverMode { get; private set; }
        string address = "127.0.0.1", number = "", notice = "";
        RoomListing[] rooms = Array.Empty<RoomListing>();
        bool connected, ready;
        Vector2 scroll;
        GUIStyle label, heading;
        Font font;
        public event Action<BattleCue> CueReceived;
        void Awake()
        {
            var args = Environment.GetCommandLineArgs();
            serverMode =
                args.Contains("-arena-server") || string.Equals(System.IO.Path.GetFileNameWithoutExtension(args[0]),
                                                                "ArenaServer", StringComparison.OrdinalIgnoreCase);
#if UNITY_SERVER
            serverMode = true;
#endif
            int port = Array.IndexOf(args, "-arena-port");
            if (port >= 0 && port + 1 < args.Length && ushort.TryParse(args[port + 1], out ushort value))
                transport.serverPort = value;
            net.Subscribe<LobbyReply>(Reply, false);
            net.Subscribe<RoomFrame>(Snapshot, false);
            net.Subscribe<BattleCue>(ReceiveCue, false);
        }
        void Start()
        {
            if (!serverMode)
                return;
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 60;
            net.StartServer();
            Debug.Log($"Arena server starting on UDP {transport.serverPort}");
        }
        public void Connect(string ip)
        {
            transport.address = ip.Trim();
            net.StartClient();
        }
        public void Request(RoomAction action, int room = 0)
        {
            net.SendToServer(new RoomRequest { action = action, room = room });
            if (action == RoomAction.Ready)
                ready = true;
        }
        void Update()
        {
            if (serverMode)
                return;
            if (connected != net.isClient)
            {
                connected = net.isClient;
                if (connected)
                    Request(RoomAction.List);
                else
                {
                    ResetView();
                    Membership = default;
                    rooms = Array.Empty<RoomListing>();
                    notice = "连接已断开";
                }
            }
        }
        void ResetView()
        {
            if (Play)
            {
                Play.map.vista.gameObject.SetActive(false);
                Play.enabled = false;
                Play = null;
            }
            lobbyCamera.gameObject.SetActive(true);
            ready = false;
            Latest = default;
        }
        void Reply(PlayerID sender, LobbyReply reply, bool server)
        {
            if (reply.room != Membership.room)
                ResetView();
            Membership = reply;
            rooms = reply.list ?? Array.Empty<RoomListing>();
            if (reply.notice != null)
                notice = reply.notice;
        }
        void Snapshot(PlayerID sender, RoomFrame frame, bool server)
        {
            if (frame.room != Membership.room || frame.tick < Latest.tick)
                return;
            Latest = frame;
            if (Play)
            {
                Play.Snapshot(frame);
                return;
            }
            if (frame.phase == Phase.Waiting ||
                !net.sceneModule.TryGetSceneState(new SceneID(Membership.scene), out var state))
                return;
            var map =
                state.scene.GetRootGameObjects().Select(g => g.GetComponent<ArenaMap>()).FirstOrDefault(m => m);
            if (!map)
                return;
            lobbyCamera.gameObject.SetActive(false);
            Play = map.gameObject.AddComponent<ArenaPlay>();
            Play.map = map;
            Play.send = f => net.SendToServer(f);
            Play.rollbackTick = () => net.tickModule.rollbackTick;
            Play.leave = () => Request(RoomAction.Leave, Membership.room);
            Play.Bind(Membership.slot, frame);
        }
        void ReceiveCue(PlayerID sender, BattleCue cue, bool server)
        {
            if (cue.room != Membership.room)
                return;
            CueReceived?.Invoke(cue);
            if (Play)
                Play.Show(cue);
        }
        void OnDestroy()
        {
            net.Unsubscribe<LobbyReply>(Reply, false);
            net.Unsubscribe<RoomFrame>(Snapshot, false);
            net.Unsubscribe<BattleCue>(ReceiveCue, false);
            if (font)
                Destroy(font);
        }
        void OnGUI()
        {
            if (serverMode || Play)
                return;
            if (label == null)
            {
                font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "SimHei", "Arial" }, 16);
                label = new GUIStyle(GUI.skin.label) { font = font, fontSize = 15 };
                heading = new GUIStyle(label) { fontSize = 23, fontStyle = FontStyle.Bold };
            }
            var old = GUI.skin.font;
            GUI.skin.font = font;
            float width = Mathf.Min(Screen.width - 24, 450);
            GUILayout.BeginArea(new Rect((Screen.width - width) / 2, Mathf.Max(8, Screen.height * .12f), width,
                                         Screen.height * .8f),
                                GUI.skin.box);
            GUILayout.Space(12);
            GUILayout.Label("横版射击  /  1v1 对战", heading);
            GUILayout.Space(10);
            if (!connected)
            {
                GUILayout.Label("战斗服 IP", label);
                address = GUILayout.TextField(address, 64);
                GUI.enabled = net.clientState == ConnectionState.Disconnected;
                if (GUILayout.Button("连接战斗服", GUILayout.Height(32)))
                    Connect(address);
                if (GUILayout.Button("进入离线双武器靶场", GUILayout.Height(30)))
                    SceneManager.LoadScene("WeaponRange");
                GUI.enabled = true;
                GUILayout.Label(net.clientState.ToString(), label);
            }
            else if (Membership.room == 0)
            {
                if (GUILayout.Button("创建两人房间", GUILayout.Height(34)))
                    Request(RoomAction.Create);
                GUILayout.BeginHorizontal();
                number = GUILayout.TextField(number, 8);
                if (GUILayout.Button("按房号加入", GUILayout.Width(110)) && int.TryParse(number, out int id))
                    Request(RoomAction.Join, id);
                GUILayout.EndHorizontal();
                scroll = GUILayout.BeginScrollView(scroll);
                foreach (var room in rooms)
                {
                    GUI.enabled = room.phase == Phase.Waiting && room.players < 2;
                    if (GUILayout.Button($"房间 {room.room}     {room.players}/2    {room.phase}"))
                        Request(RoomAction.Join, room.room);
                }
                GUI.enabled = true;
                GUILayout.EndScrollView();
                if (GUILayout.Button("断开连接"))
                    net.StopClient();
            }
            else
            {
                GUILayout.Label($"房间 {Membership.room}    等待双方准备", label);
                GUI.enabled = !ready;
                if (GUILayout.Button(ready ? "已准备" : "准备", GUILayout.Height(32)))
                    Request(RoomAction.Ready, Membership.room);
                GUI.enabled = true;
                if (GUILayout.Button("离开房间"))
                    Request(RoomAction.Leave, Membership.room);
            }
            if (!string.IsNullOrEmpty(notice))
                GUILayout.Label(notice, label);
            GUILayout.EndArea();
            GUI.skin.font = old;
        }
    }
}
