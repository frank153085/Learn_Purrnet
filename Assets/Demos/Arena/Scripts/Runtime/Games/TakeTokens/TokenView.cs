using System;
using PurrNet;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Tokens
{
    public sealed class TokenView : MonoBehaviour, IRoomView
    {
        NetworkManager network;
        RoomMembership member;
        Action leave;
        public TokenState State { get; private set; }
        public bool Synchronized { get; private set; }
        Font font;
        Camera backdrop;

        public static IRoomView Bind(Scene scene, RoomMembership member, Action leave, NetworkManager network)
        {
            var table = TokenTable.Find(scene);
            if (!table) return null;
            var view = table.gameObject.AddComponent<TokenView>();
            view.member = member;
            view.network = network;
            view.leave = leave;
            view.backdrop = table.gameObject.AddComponent<Camera>();
            view.backdrop.clearFlags = CameraClearFlags.SolidColor;
            view.backdrop.backgroundColor = new Color(.08f, .15f, .18f);
            view.backdrop.cullingMask = 0;
            view.font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "SimHei", "Arial" }, 18);
            network.Subscribe<TokenState>(view.Receive, false);
            network.SendToServer(new TokenRequest { room = member.room, generation = member.generation, read = true });
            return view;
        }
        void Receive(PlayerID sender, TokenState state, bool server)
        {
            if (state.room != member.room || state.generation != member.generation || state.revision < State.revision) return;
            State = state;
            Synchronized = true;
        }
        public void Take(int count) => network.SendToServer(new TokenRequest
        {
            room = member.room, generation = member.generation, revision = State.revision, take = count
        });
        void OnGUI()
        {
            var oldFont = GUI.skin.font;
            GUI.skin.font = font;
            float width = Mathf.Min(400, Screen.width - 24);
            GUILayout.BeginArea(new Rect((Screen.width - width) / 2, Screen.height * .22f, width, 260), GUI.skin.box);
            GUILayout.Label($"三人取筹码　房间 {member.room}　席位 {member.slot + 1}");
            if (Synchronized)
            {
                GUILayout.Label($"桌上剩余 {State.remaining} 枚。每次取 1 或 2 枚，取走最后一枚获胜。");
                GUILayout.Label(State.winner >= 0 ? $"席位 {State.winner + 1} 获胜" : $"轮到席位 {State.turn + 1}");
                for (int n = 1; n <= 2; n++)
                {
                    GUI.enabled = State.winner < 0 && member.slot == State.turn && n <= State.remaining;
                    if (GUILayout.Button($"取 {n} 枚", GUILayout.Height(32))) Take(n);
                }
                GUI.enabled = true;
            }
            if (GUILayout.Button("离开房间")) leave();
            GUILayout.EndArea();
            GUI.skin.font = oldFont;
        }
        public void Hide() { enabled = false; Destroy(this); }
        void OnDisable()
        {
            if (network) network.Unsubscribe<TokenState>(Receive, false);
            if (backdrop) Destroy(backdrop);
            if (font) Destroy(font);
        }
    }
}
