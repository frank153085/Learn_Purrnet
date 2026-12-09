using System;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    // Coordinates the local range or network match and presents the predicted and confirmed states.
    [DefaultExecutionOrder(-1100)]
    public sealed class ArenaPlay : MonoBehaviour
    {
        public ArenaMap map;
        public bool practice;
        public int LocalSlot { get; private set; }
        public RoomFrame Frame { get; private set; }
        public ArenaFighterView[] fighters { get; } = new ArenaFighterView[2];
        public Action leave;
        public Func<FighterInput> inputOverride;
        readonly FighterState[] displayed = new FighterState[2];
        readonly ArenaPlayerInput playerInput = new ArenaPlayerInput();
        readonly ArenaHud hud = new ArenaHud();
        ArenaBattle localBattle;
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
            if (!practice)
                map.motors[slot].readInput = ReadCommand;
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

            if (!practice)
                return;
            accumulator = Mathf.Min(accumulator + Time.deltaTime, .18f);
            while (accumulator >= ArenaRules.Step)
            {
                accumulator -= ArenaRules.Step;
                localBattle.Step(ReadCommand(), default, sequence);
                Snapshot(localBattle.Frame(0, Phase.Playing, 0, -1));
            }
        }

        FighterInput ReadCommand()
        {
            var state = Frame.Get(LocalSlot);
            if (!isActiveAndEnabled || Frame.phase != Phase.Playing || state.health <= 0)
            {
                playerInput.ClearPresses();
                return default;
            }
            if (!practice)
                state.motion = map.motors[LocalSlot].currentState;
            var input = inputOverride != null ? inputOverride() : playerInput.Read(map.vista, state);
            playerInput.ClearPresses();
            input.sequence = ++sequence;
            input.room = Frame.room;
            if (input.fire && (practice || input.gun == Gun.Rifle || state.ammo > 0) && Time.time >= nextFlash)
            {
                fighters[LocalSlot].Kick(input.gun);
                map.effects.Flash(ArenaMap.Muzzle(state.position, input.aim, input.gun), input.aim, input.gun);
                nextFlash = Time.time + (input.gun == Gun.Rifle ? map.rules.rifleInterval : map.rules.rocketInterval);
            }
            return input;
        }

        void LateUpdate()
        {
            if (!initialized)
                return;
            for (int i = 0; i < fighters.Length; i++)
            {
                var state = Frame.Get(i);
                if (!practice && state.health > 0)
                {
                    var view = map.motors[i].viewState;
                    if (view.life == state.motion.life)
                        state.motion = view;
                }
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
            if (!practice && initialized && map && map.motors[LocalSlot])
                map.motors[LocalSlot].readInput = null;
            localBattle?.Dispose();
            hud.Dispose();
        }
    }
}
