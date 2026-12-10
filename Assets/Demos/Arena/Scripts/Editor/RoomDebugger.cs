using System.Linq;
using PurrNet;
using UnityEditor;
using UnityEngine;

namespace LearnPurrnet.Arena.Editor
{
    public sealed class RoomDebugger : EditorWindow
    {
        ArenaLobby lobby;
        ArenaServer server;
        RoomDebugInfo info;
        int selected;
        double refresh;
        string result;
        [MenuItem("Arena/Room Debugger")]
        static void Open() => GetWindow<RoomDebugger>("Arena Rooms");
        void OnDisable() => Bind(null);
        void Bind(ArenaLobby next)
        {
            if (lobby) lobby.net.Unsubscribe<RoomDebugInfo>(Receive, false);
            lobby = next;
            server = lobby ? lobby.GetComponent<ArenaServer>() : null;
            if (lobby) lobby.net.Subscribe<RoomDebugInfo>(Receive, false);
            selected = 0;
            info = default;
            result = "";
        }
        void Receive(PlayerID sender, RoomDebugInfo reply, bool asServer)
        {
            if (reply.room != selected && reply.room != 0) return;
            info = reply;
            if (!string.IsNullOrEmpty(reply.result)) result = reply.result;
            Repaint();
        }
        void Send(DebugAction action)
        {
            if (lobby.net.isServer)
                Receive(default, server.InspectLocal(selected, info.generation, info.revision, action), false);
            else
                lobby.net.SendToServer(new RoomDebugRequest { action = action, room = selected,
                    generation = lobby.Membership.generation, revision = info.revision });
        }
        void OnInspectorUpdate()
        {
            if (!Application.isPlaying) { if (lobby) Bind(null); Repaint(); return; }
            if (!lobby) Bind(FindFirstObjectByType<ArenaLobby>());
            if (!lobby || EditorApplication.timeSinceStartup < refresh) return;
            refresh = EditorApplication.timeSinceStartup + .3;
            if (!lobby.net.isServer) selected = lobby.Membership.room;
            if (selected != 0 && (lobby.net.isServer || lobby.net.isClient)) Send(DebugAction.Inspect);
            Repaint();
        }
        void OnGUI()
        {
            if (!lobby) { EditorGUILayout.HelpBox("在 Play Mode 打开 ArenaLobby。", MessageType.Info); return; }
            if (lobby.net.isServer)
            {
                var ids = server.DebugRoomNumbers();
                int index = System.Array.IndexOf(ids, selected);
                if (ids.Length == 0) { GUILayout.Label("等待建房"); return; }
                int next = EditorGUILayout.Popup("房间", Mathf.Max(0, index), ids.Select(i => i.ToString()).ToArray());
                if (index != next) { selected = ids[next]; result = ""; Send(DebugAction.Inspect); }
            }
            if (info.room == 0 || info.room != selected) { GUILayout.Label("等待开发服房间数据"); return; }
            GUILayout.Label($"房间 {info.room}    代次 {info.generation}    {info.stage}");
            EditorGUILayout.SelectableLabel(info.map, GUILayout.Height(18));
            GUILayout.Label(info.seats);
            GUILayout.Label($"网络 tick {info.networkTick}    玩法 tick {info.gameTick}");
            GUILayout.Label(info.details, EditorStyles.wordWrappedLabel);
            if (info.supported && info.mayControl)
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button(info.paused ? "恢复" : "暂停")) Send(info.paused ? DebugAction.Resume : DebugAction.Pause);
                using (new EditorGUI.DisabledScope(!info.paused))
                    if (GUILayout.Button("单步")) Send(DebugAction.Step);
                EditorGUILayout.EndHorizontal();
                using (new EditorGUI.DisabledScope(info.recording))
                    if (GUILayout.Button("开始记录")) Send(DebugAction.Record);
                using (new EditorGUI.DisabledScope(!info.recording))
                    if (GUILayout.Button("导出最近记录")) Send(DebugAction.Export);
                if (GUILayout.Button("重放最近一次导出")) Send(DebugAction.Replay);
            }
            if (!string.IsNullOrEmpty(result)) EditorGUILayout.SelectableLabel(result, EditorStyles.wordWrappedLabel, GUILayout.MinHeight(55));
        }
    }
}
