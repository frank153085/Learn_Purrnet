using System;
using System.Collections.Generic;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    // Client presentation and local input. Only ArenaBattle can change health or award a point.
    public sealed class ArenaPlay : MonoBehaviour
    {
        public ArenaMap map;
        public bool practice;
        public int LocalSlot { get; private set; }
        public RoomFrame Frame { get; private set; }
        public ArenaFighterView[] fighters { get; } = new ArenaFighterView[2];
        public Action<FighterInput> send;
        public Func<double> rollbackTick;
        public Action leave;
        public Func<FighterInput> inputOverride;
        readonly List<FighterInput> pending = new List<FighterInput>();
        readonly FighterState[] displayed = new FighterState[2];
        ArenaBattle localBattle;
        FighterState predicted;
        Gun selected;
        bool initialized, jump, clicked;
        float accumulator, nextFlash, markerUntil;
        int sequence;
        public int ConfirmedHits { get; private set; }

        void Start()
        {
            if (!practice)
                return;
            localBattle = new ArenaBattle(map, true);
            localBattle.OnCue += Show;
            Bind(0, localBattle.Frame(0, Phase.Playing, 0, -1));
        }

        public void Bind(int slot, RoomFrame frame)
        {
            LocalSlot = slot;
            Frame = frame;
            predicted = frame.Get(slot);
            for (int i = 0; i < 2; i++)
            {
                fighters[i] = Instantiate(map.fighterPrefab, map.transform);
                displayed[i] = frame.Get(i);
                fighters[i].dummy = practice && i == 1;
                fighters[i].Tint(i == slot ? new Color(.1f, .82f, .79f) : new Color(.98f, .34f, .15f));
                fighters[i].Apply(displayed[i]);
                if (fighters[i].dummy)
                    fighters[i].animator.transform.localRotation = Quaternion.Euler(0, -70, 0);
            }
            map.vista.gameObject.SetActive(true);
            initialized = true;
        }

        public void Snapshot(RoomFrame frame)
        {
            if (!initialized || frame.room != Frame.room || frame.tick < Frame.tick)
                return;
            var prior = Frame;
            Frame = frame;
            if (prior.phase != Phase.Results && frame.phase == Phase.Results)
                map.effects.Clear();
            predicted = frame.Get(LocalSlot);
            pending.RemoveAll(f => f.sequence <= predicted.ack);
            if (predicted.health > 0 && frame.phase == Phase.Playing)
                foreach (var input in pending)
                    map.Move(ref predicted, input, ArenaRules.Step);
            for (int i = 0; i < 2; i++)
                if (prior.Get(i).health == 0 && frame.Get(i).health > 0)
                    fighters[i].Revive();
        }

        public void Show(BattleCue cue)
        {
            if (!initialized)
                return;
            if (Frame.phase == Phase.Results && cue.kind == Cue.Launch)
                return;
            if (cue.kind == Cue.Hit || cue.kind == Cue.Kill)
            {
                fighters[cue.id].React(cue.kind == Cue.Kill);
                if (cue.kind == Cue.Hit && cue.slot == LocalSlot)
                {
                    markerUntil = Time.unscaledTime + .19f;
                    ConfirmedHits++;
                }
                return;
            }
            if (cue.slot != LocalSlot && (cue.kind == Cue.Rifle || cue.kind == Cue.Launch))
            {
                fighters[cue.slot].Kick(cue.kind == Cue.Rifle ? Gun.Rifle : Gun.Launcher);
                map.effects.Flash(cue.start, cue.kind == Cue.Launch ? cue.end : (cue.end - cue.start).normalized,
                                  cue.kind == Cue.Rifle ? Gun.Rifle : Gun.Launcher);
            }
            map.effects.Present(cue);
        }

        void Update()
        {
            if (!initialized)
                return;
            map.vista.orthographicSize = Mathf.Max(3.5f, 9.2f / map.vista.aspect);
            bool hasInput = Application.isFocused;
            if (hasInput && Input.GetKeyDown(KeyCode.Alpha1))
                selected = Gun.Rifle;
            if (hasInput && Input.GetKeyDown(KeyCode.Alpha2))
                selected = Gun.Launcher;
            jump |= hasInput && Input.GetKeyDown(KeyCode.Space);
            clicked |= hasInput && Input.GetMouseButtonDown(0);
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (practice)
                    UnityEngine.SceneManagement.SceneManager.LoadScene("ArenaLobby");
                else
                    leave?.Invoke();
                return;
            }

            accumulator = Mathf.Min(accumulator + Time.deltaTime, .18f);
            while (accumulator >= ArenaRules.Step)
            {
                accumulator -= ArenaRules.Step;
                if (Frame.phase != Phase.Playing)
                {
                    jump = false;
                    clicked = false;
                    continue;
                }
                var input = inputOverride != null ? inputOverride() : ReadInput(hasInput);
                input.sequence = ++sequence;
                input.room = Frame.room;
                input.shotTick = rollbackTick?.Invoke() ?? 0;
                jump = false;
                clicked = false;
                if (input.fire && predicted.health > 0 &&
                    (practice || input.gun == Gun.Rifle || predicted.ammo > 0) && Time.time >= nextFlash)
                {
                    fighters[LocalSlot].Kick(input.gun);
                    map.effects.Flash(ArenaMap.Muzzle(predicted.position, input.aim, input.gun), input.aim,
                                      input.gun);
                    nextFlash =
                        Time.time + (input.gun == Gun.Rifle ? map.rules.rifleInterval : map.rules.rocketInterval);
                }
                if (practice)
                {
                    localBattle.Step(input, default, sequence);
                    Snapshot(localBattle.Frame(0, Phase.Playing, 0, -1));
                }
                else
                {
                    if (predicted.health > 0)
                        map.Move(ref predicted, input, ArenaRules.Step);
                    pending.Add(input);
                    if (pending.Count > 90)
                        pending.RemoveAt(0);
                    send(input);
                }
            }
            for (int i = 0; i < 2; i++)
            {
                var state = i == LocalSlot ? predicted : Frame.Get(i);
                if (i != LocalSlot && displayed[i].health > 0 && state.health > 0)
                    state.position =
                        Vector2.Lerp(displayed[i].position, state.position, 1 - Mathf.Exp(-25 * Time.deltaTime));
                displayed[i] = state;
                fighters[i].Apply(state);
            }
        }

        FighterInput ReadInput(bool focused)
        {
            Vector2 cursor = map.vista.ScreenToWorldPoint(Input.mousePosition);
            Vector2 direction = cursor - ArenaMap.Shoulder(predicted.position, selected);
            return new FighterInput { move = focused ? Input.GetAxisRaw("Horizontal") : 0,
                                      aim = direction.sqrMagnitude > .001f ? direction.normalized : predicted.aim,
                                      gun = selected, jump = jump,
                                      fire = focused && (clicked || Input.GetMouseButton(0)) };
        }

        GUIStyle title, small;
        Font font;
        void OnGUI()
        {
            if (!initialized)
                return;
            if (title == null)
            {
                font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "SimHei", "Arial" }, 16);
                title = new GUIStyle(GUI.skin.label) { font = font, fontSize = 17, fontStyle = FontStyle.Bold };
                small = new GUIStyle(title) { fontSize = 13, fontStyle = FontStyle.Normal };
            }
            var own = Frame.Get(LocalSlot);
            var enemy = Frame.Get(1 - LocalSlot);
            var dark = new Color(.06f, .11f, .14f, .92f);
            var mint = new Color(.27f, .89f, .79f);
            RectFill(new Rect(14, 12, practice ? 285 : 338, 57), dark);
            RectFill(new Rect(14, 12, 4, 57), mint);
            string weapon = selected == Gun.Rifle ? "自动步枪" : "火箭筒";
            string ammo = practice || selected == Gun.Rifle ? "∞" : own.ammo.ToString();
            GUI.Label(
                new Rect(27, 16, 320, 25),
                practice
                    ? "双武器靶场"
                    : $"房间 {Frame.room}     {own.score}  :  {enemy.score}     {Mathf.CeilToInt(Frame.clock)} 秒",
                title);
            GUI.Label(new Rect(27, 42, 300, 22), $"{weapon}  ·  {ammo}      生命 {own.health} / {map.rules.health}",
                      small);
            RectFill(new Rect(14, Screen.height - 38, 500, 26), dark);
            GUI.Label(new Rect(24, Screen.height - 36, 490, 22),
                      "A/D 移动   空格 跳跃   鼠标 瞄准 / 开火   1/2 切枪   Esc 大厅", small);
            for (int i = 0; i < 2; i++)
            {
                var s = Frame.Get(i);
                var at = map.vista.WorldToScreenPoint((Vector3)displayed[i].position + Vector3.up * 2.28f);
                var bar = new Rect(at.x - 31, Screen.height - at.y, 62, 5);
                RectFill(bar, dark);
                bar.width *= s.health / (float)map.rules.health;
                RectFill(bar, i == LocalSlot ? mint : new Color(.98f, .42f, .24f));
            }
            if (!practice && (Frame.phase != Phase.Playing || own.health <= 0))
            {
                string status = Frame.phase == Phase.Waiting     ? "等待双方准备"
                                : Frame.phase == Phase.Countdown ? $"准备  {Mathf.CeilToInt(Frame.clock)}"
                                : Frame.phase == Phase.Results   ? (Frame.winner < 0            ? "平局"
                                                                    : Frame.winner == LocalSlot ? "胜利"
                                                                                                : "落败") +
                                                                       "   ·   Esc 返回大厅"
                                                                 : $"复活  {Mathf.CeilToInt(own.respawn)}";
                var label = new Rect(Screen.width / 2f - 125, 20, 250, 32);
                RectFill(label, dark);
                GUI.Label(label, status, new GUIStyle(title) { alignment = TextAnchor.MiddleCenter });
            }
            var m = Input.mousePosition;
            float x = m.x, y = Screen.height - m.y;
            var c = Time.unscaledTime < markerUntil ? new Color(1, .4f, .22f) : Color.white;
            RectFill(new Rect(x - 10, y, 6, 2), c);
            RectFill(new Rect(x + 5, y, 6, 2), c);
            RectFill(new Rect(x, y - 10, 2, 6), c);
            RectFill(new Rect(x, y + 5, 2, 6), c);
            if (Time.unscaledTime < markerUntil)
                GUI.Label(new Rect(x + 12, y - 21, 68, 22), "命中", small);
        }
        static void RectFill(Rect rect, Color c)
        {
            var old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = old;
        }
        void OnDestroy()
        {
            localBattle?.Dispose();
            if (font)
                Destroy(font);
        }
    }
}
