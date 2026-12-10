using PurrNet;
using PurrNet.Transports;
using UnityEngine;

namespace LearnPurrnet
{
    [RequireComponent(typeof(NetworkManager))]
    public sealed class DemoHud : MonoBehaviour
    {
        [SerializeField] private Camera arenaCamera;

        private NetworkManager manager;
        private Font font;
        private GUIStyle status;
        private GUIStyle hint;
        private GUIStyle marker;
        private static readonly Color Panel = new Color(0.05f, 0.11f, 0.14f, 0.94f);
        private static readonly Color Mint = new Color(0.48f, 0.95f, 0.78f);

        private void Awake()
        {
            manager = GetComponent<NetworkManager>();
            font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "SimHei", "Noto Sans CJK SC", "Arial" }, 16);
        }

        private void LateUpdate()
        {
            // 横向缩小 Game 窗口时，场地边缘仍然可见。
            arenaCamera.orthographicSize = Mathf.Max(6.1f, 9.3f / arenaCamera.aspect);
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint)
                return;

            if (status == null)
            {
                status = MakeStyle(17, Color.white, TextAnchor.MiddleLeft);
                hint = MakeStyle(14, new Color(0.78f, 0.85f, 0.87f), TextAnchor.MiddleLeft);
                marker = MakeStyle(15, Mint, TextAnchor.MiddleCenter);
            }

            string role = Application.isEditor ? "主机" : "客户端";
            bool connected = manager.clientState == ConnectionState.Connected;
            string controls = connected ? "WASD / 方向键移动" : "请先在 Unity 中按 Play，再启动客户端";
            DrawPanel(new Rect(12, 12, 285, 66));
            GUI.Label(new Rect(24, 17, 265, 25), $"{role} · {ConnectionLabel()}    在线 {manager.playerCount} 人", status);
            GUI.Label(new Rect(24, 46, 265, 21), controls, hint);

            var player = DemoPlayer.Local;
            if (!player)
                return;

            var point = arenaCamera.WorldToScreenPoint(player.transform.position + Vector3.up * 2.15f);
            var badge = new Rect(point.x - 16, Screen.height - point.y - 21, 32, 21);
            DrawPanel(badge);
            GUI.Label(badge, "我", marker);
        }

        private string ConnectionLabel()
        {
            switch (manager.clientState)
            {
                case ConnectionState.Connected: return "已连接";
                case ConnectionState.Connecting: return "连接中";
                case ConnectionState.Disconnecting: return "断开中";
                default: return "未连接";
            }
        }

        private GUIStyle MakeStyle(int size, Color color, TextAnchor alignment)
        {
            var style = new GUIStyle(GUI.skin.label) { font = font, fontSize = size, alignment = alignment };
            style.normal.textColor = color;
            style.padding = new RectOffset();
            return style;
        }

        private static void DrawPanel(Rect rect)
        {
            var previous = GUI.color;
            GUI.color = Panel;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }
    }
}
