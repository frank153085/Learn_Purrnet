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
        IRoomView view;
        ILobbyContent content;
        public IRoomView ActiveView => view is UnityEngine.Object obj && !obj ? null : view;
        GameRegistry games;
        RoomClient client;
        readonly System.Collections.Generic.Dictionary<ushort, Func<Scene, RoomMembership, Action, IRoomView>> views = new();

        public RoomMembership Membership => client.Membership;
        public bool ReadyPending => client.ReadyPending;
        public bool serverMode { get; private set; }
        string address = "127.0.0.1", number = "", notice = "";
        bool connected, dialing;
        float noticeUntil;
        Vector2 scroll;
        GUIStyle label, heading;
        Font font;
        void Awake()
        {
            var server = GetComponent<ArenaServer>();
            serverMode = ArenaEndpoint.Configure(transport, server.Capacity);
            content = GetComponent<ILobbyContent>();
            games = content.Configure(ArenaEndpoint.Development, net, views);
            server.Games = games;
            client = new RoomClient(net);
            client.Changed += OnMembership;
            transport.onDisconnected += OnTransportDisconnected;
        }
        void Start()
        {
            if (serverMode) ArenaEndpoint.Start(net, transport);
        }
        public void Connect(string ip)
        {
            dialing = true;
            notice = "";
            transport.address = ip.Trim();
            net.StartClient();
        }
        void OnTransportDisconnected(Connection connection, DisconnectReason reason, bool asServer)
        {
            if (asServer || !dialing) return;
            dialing = false;
            notice = reason == DisconnectReason.ServerRequest
                ? "服务器拒绝连接，连接名额可能已满"
                : "连接失败，请检查服务器地址或稍后重试";
        }
        public void Request(RoomAction action, int room = 0, ushort game = 0)
        {
            client.Send(action, room, game);

        }
        public void OpenOffline()
        {
            if (!connected && !string.IsNullOrEmpty(content.OfflineLabel)) content.OpenOffline();
        }
        void Update()
        {
            if (serverMode)
                return;
#if UNITY_EDITOR || ARENA_DEV
            if (ActiveView != null && Membership.canRestart && Input.GetKeyDown(KeyCode.F5) &&
                (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)))
                Request(RoomAction.Restart, Membership.room);
#endif
            if (connected && Membership.room != 0 && Membership.stage == RoomStage.Running && Membership.scene != 0 && ActiveView == null)
                TryEnterMatch();
            if (connected != net.isClient)
            {
                connected = net.isClient;
                if (connected)
                {
                    dialing = false;
                    Request(RoomAction.List);
                }
                else
                {
                    ResetView();
                    client.Clear();
                    notice = "连接已断开";
                }
            }
        }
        void ResetView()
        {
            if (ActiveView != null)
            {
                view.Hide();
                view = null;
            }
            lobbyCamera.gameObject.SetActive(true);

        }
        void OnMembership(RoomMembership previous, RoomMembership reply)
        {
            if (reply.room != previous.room || reply.generation != previous.generation || reply.scene != previous.scene)
                ResetView();
            if (reply.notice != null)
            {
                notice = RoomNotice.Display(reply.notice);
                noticeUntil = Time.unscaledTime + 3;
            }
        }
        void TryEnterMatch()
        {
            if (!net.sceneModule.TryGetSceneState(new SceneID(Membership.scene), out var state) || !state.scene.isLoaded)
                return;
            if (views.TryGetValue(Membership.game, out var bind))
                view = bind(state.scene, Membership, () => Request(RoomAction.Leave, Membership.room));
            if (ActiveView != null) lobbyCamera.gameObject.SetActive(false);
        }
        void OnDestroy()
        {
            if (transport) transport.onDisconnected -= OnTransportDisconnected;
            client?.Dispose();
            if (font)
                Destroy(font);
        }
        void OnGUI()
        {
            if (serverMode)
                return;
            if (ActiveView != null)
            {
                if (label != null && Time.unscaledTime < noticeUntil)
                    GUI.Label(new Rect(20, Screen.height - 58, Screen.width - 40, 30), notice, label);
                return;
            }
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
            GUILayout.Label("多人游戏  /  联机大厅", heading);
            GUILayout.Space(10);
            if (!connected)
            {
                GUILayout.Label("战斗服 IP", label);
                address = GUILayout.TextField(address, 64);
                GUI.enabled = net.clientState == ConnectionState.Disconnected;
                if (GUILayout.Button("连接战斗服", GUILayout.Height(32)))
                    Connect(address);
                if (!string.IsNullOrEmpty(content.OfflineLabel) && GUILayout.Button(content.OfflineLabel, GUILayout.Height(30)))
                    OpenOffline();
                GUI.enabled = true;
                GUILayout.Label(net.clientState.ToString(), label);
            }
            else if (Membership.room == 0)
            {
                foreach (var game in games.Games)
                    if (GUILayout.Button("创建" + game.name, GUILayout.Height(34)))
                        Request(RoomAction.Create, 0, game.id);
                GUILayout.BeginHorizontal();
                number = GUILayout.TextField(number, 8);
                if (GUILayout.Button("按房号加入", GUILayout.Width(110)) && int.TryParse(number, out int id))
                    Request(RoomAction.Join, id);
                GUILayout.EndHorizontal();
                scroll = GUILayout.BeginScrollView(scroll);
                foreach (var room in client.Listings)
                {
                    if (!games.TryGet(room.game, out var game)) continue;
                    GUI.enabled = room.stage != RoomStage.Running && room.players < room.capacity;
                    if (GUILayout.Button($"{game.name}  {room.room}     {room.players}/{room.capacity}    {room.status}"))
                        Request(RoomAction.Join, room.room);
                }
                GUI.enabled = true;
                GUILayout.EndScrollView();
                if (GUILayout.Button("断开连接"))
                    net.StopClient();
            }
            else
            {
                GUILayout.Label($"房间 {Membership.room}    {Membership.players}/{Membership.capacity} 人　等待准备", label);
                GUI.enabled = !ReadyPending && !Membership.selfReady && Membership.stage != RoomStage.Running;
                if (GUILayout.Button(Membership.selfReady ? "已准备" : ReadyPending ? "准备中" : "准备", GUILayout.Height(32)))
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
