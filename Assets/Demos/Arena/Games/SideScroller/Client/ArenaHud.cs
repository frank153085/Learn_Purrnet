using System;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    internal sealed class ArenaHud : IDisposable
    {
        static readonly Color PanelColor = new Color(.06f, .11f, .14f, .92f);
        static readonly Color OwnColor = new Color(.27f, .89f, .79f);
        static readonly Color EnemyColor = new Color(.98f, .42f, .24f);
        GUIStyle title, small, centered;
        Font font;
        Camera camera;
        int localSlot;
        bool practice;
        float markerUntil;

        public void Bind(Camera camera, int localSlot, bool practice)
        {
            this.camera = camera;
            this.localSlot = localSlot;
            this.practice = practice;
        }

        public void MarkHit() => markerUntil = Time.unscaledTime + .19f;

        public void Draw(MatchView frame, FighterState[] displayed, int maxHealth, Gun gun, Vector2 cursor)
        {
            if (title == null)
            {
                font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "SimHei", "Arial" }, 16);
                title = new GUIStyle(GUI.skin.label) { font = font, fontSize = 17, fontStyle = FontStyle.Bold };
                small = new GUIStyle(title) { fontSize = 13, fontStyle = FontStyle.Normal };
                centered = new GUIStyle(title) { alignment = TextAnchor.MiddleCenter };
            }
            var own = frame.Get(localSlot);
            RectFill(new Rect(14, 12, practice ? 285 : 338, 57), PanelColor);
            RectFill(new Rect(14, 12, 4, 57), OwnColor);
            string heading = practice ? "双武器靶场"
                : frame.mode == ArenaMode.Coop ? (frame.gateOpen ? "出口已开 · 两人抵达右侧出口" : $"双人合作 · 剩余敌兵 {frame.remaining}/3")
                : $"房间 {frame.room}     {own.score}  :  {frame.Get(1 - localSlot).score}     {Mathf.CeilToInt(frame.clock)} 秒";
            GUI.Label(new Rect(27, 16, 320, 25), heading, title);
            string weapon = gun == Gun.Rifle ? "自动步枪" : "火箭筒";
            string ammo = practice || gun == Gun.Rifle ? "∞" : own.ammo.ToString();
            GUI.Label(new Rect(27, 42, 300, 22), $"{weapon}  ·  {ammo}      生命 {own.health} / {maxHealth}", small);
            RectFill(new Rect(14, Screen.height - 38, 500, 26), PanelColor);
            GUI.Label(new Rect(24, Screen.height - 36, 490, 22),
                      "A/D 移动   空格 跳跃   鼠标 瞄准 / 开火   1/2 切枪   Esc 大厅", small);

            for (int i = 0; i < displayed.Length; i++)
            {
                var at = camera.WorldToScreenPoint((Vector3)displayed[i].position + Vector3.up * 2.28f);
                var bar = new Rect(at.x - 31, Screen.height - at.y, 62, 5);
                RectFill(bar, PanelColor);
                bar.width *= frame.Get(i).health / (float)maxHealth;
                RectFill(bar, i == localSlot || frame.mode == ArenaMode.Coop ? OwnColor : EnemyColor);
            }
            if (!practice && (frame.phase != Phase.Playing || own.health <= 0))
                DrawMatchStatus(frame, own);
            DrawCrosshair(cursor);
        }

        void DrawMatchStatus(MatchView frame, FighterState own)
        {
            string status;
            switch (frame.phase)
            {
                case Phase.Waiting:
                    status = "等待双方准备";
                    break;
                case Phase.Countdown:
                    status = $"准备  {Mathf.CeilToInt(frame.clock)}";
                    break;
                case Phase.Results:
                    string outcome = frame.mode == ArenaMode.Coop ? "合作通关" : frame.winner < 0 ? "平局" : frame.winner == localSlot ? "胜利" : "落败";
                    status = outcome + "   ·   Esc 返回大厅";
                    break;
                default:
                    status = $"复活  {Mathf.CeilToInt(own.respawn)}";
                    break;
            }
            var label = new Rect(Screen.width / 2f - 125, 20, 250, 32);
            RectFill(label, PanelColor);
            GUI.Label(label, status, centered);
        }

        void DrawCrosshair(Vector2 cursor)
        {
            float x = cursor.x, y = Screen.height - cursor.y;
            bool hit = Time.unscaledTime < markerUntil;
            var color = hit ? new Color(1, .4f, .22f) : Color.white;
            RectFill(new Rect(x - 10, y, 6, 2), color);
            RectFill(new Rect(x + 5, y, 6, 2), color);
            RectFill(new Rect(x, y - 10, 2, 6), color);
            RectFill(new Rect(x, y + 5, 2, 6), color);
            if (hit)
                GUI.Label(new Rect(x + 12, y - 21, 68, 22), "命中", small);
        }

        static void RectFill(Rect rect, Color color)
        {
            var old = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = old;
        }

        public void Dispose()
        {
            if (font)
                UnityEngine.Object.Destroy(font);
        }
    }
}
