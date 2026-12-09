using System;
using System.Collections.Generic;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    // Coordinates the local range or network match and presents the predicted and confirmed states.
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
        readonly ArenaPlayerInput playerInput = new ArenaPlayerInput();
        readonly ArenaHud hud = new ArenaHud();
        ArenaBattle localBattle;
        FighterState predicted;
        bool initialized;
        float accumulator, nextFlash;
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
            hud.Bind(map.vista, slot, practice);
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
                    hud.MarkHit();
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
            playerInput.CaptureFrame();
            if (playerInput.LeavePressed)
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
                    playerInput.ClearPresses();
                    continue;
                }
                var input = inputOverride != null ? inputOverride() : playerInput.Read(map.vista, predicted);
                playerInput.ClearPresses();
                input.sequence = ++sequence;
                input.room = Frame.room;
                input.shotTick = rollbackTick?.Invoke() ?? 0;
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

        void OnGUI()
        {
            if (initialized)
                hud.Draw(Frame, displayed, map.rules.health, playerInput.SelectedGun, playerInput.CursorPosition);
        }

        void OnDestroy()
        {
            localBattle?.Dispose();
            hud.Dispose();
        }
    }
}
