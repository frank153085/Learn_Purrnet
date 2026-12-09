using System;
using System.Collections;
using PurrNet;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    [DefaultExecutionOrder(-1100)]
    public sealed class ArenaPlay : MonoBehaviour
    {
        public ArenaMap map;
        public NetworkManager rangeHost;
        public int LocalSlot { get; private set; }
        public MatchView Frame => map.match.ConfirmedView();
        public ArenaFighterView[] fighters { get; } = new ArenaFighterView[2];
        public Action leave;
        public Func<FighterInput> inputOverride;
        public event Action<CombatEffect> ConfirmedEffect;
        readonly FighterState[] displayed = new FighterState[2];
        readonly ArenaPlayerInput playerInput = new ArenaPlayerInput();
        readonly ArenaHud hud = new ArenaHud();
        bool initialized;
        int sequence, lastFlash, lastEffect;
        public int ConfirmedHits { get; private set; }

        IEnumerator Start()
        {
            if (!rangeHost)
                yield break;
            rangeHost.StartHost();
            yield return new WaitUntil(() => rangeHost.isLocalPlayerReady && map.match.predictionManager &&
                                             map.motors[0].predictionManager);
            map.motors[0].owner = rangeHost.localPlayer;
            Bind(0);
        }

        public void Bind(int slot)
        {
            LocalSlot = slot;
            map.motors[slot].readInput = ReadCommand;
            map.motors[slot].LocalShot.AddListener(Flash);
            lastEffect = map.match.Confirmed.effectSerial;
            var frame = Frame;
            for (int i = 0; i < 2; i++)
            {
                fighters[i] = Instantiate(map.fighterPrefab, map.transform);
                displayed[i] = frame.Get(i);
                fighters[i].dummy = map.match.practice && i == 1;
                fighters[i].Tint(i == slot ? new Color(.1f, .82f, .79f) : new Color(.98f, .34f, .15f));
                fighters[i].Apply(displayed[i]);
                if (fighters[i].dummy)
                    fighters[i].animator.transform.localRotation = Quaternion.Euler(0, -70, 0);
            }
            map.vista.gameObject.SetActive(true);
            hud.Bind(map.vista, slot, map.match.practice);
            initialized = true;
        }

        void Flash(CombatEffect cue)
        {
            if (!initialized || (cue.slot == LocalSlot && cue.sequence <= lastFlash))
                return;
            if (cue.slot == LocalSlot)
                lastFlash = cue.sequence;
            var gun = cue.kind == Cue.Rifle ? Gun.Rifle : Gun.Launcher;
            fighters[cue.slot].Kick(gun);
            map.effects.Flash(cue.start, cue.end, gun);
        }

        void Present(CombatEffect cue)
        {
            ConfirmedEffect?.Invoke(cue);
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
            if (cue.kind == Cue.Rifle || cue.kind == Cue.Launch)
            {
                var flash = cue;
                if (cue.kind == Cue.Rifle)
                    flash.end = (cue.end - cue.start).normalized;
                Flash(flash);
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
                if (rangeHost)
                {
                    rangeHost.StopClient();
                    rangeHost.StopServer();
                    UnityEngine.SceneManagement.SceneManager.LoadScene("ArenaLobby");
                }
                else
                    leave?.Invoke();
            }
        }

        FighterInput ReadCommand()
        {
            var state = map.match.currentState;
            var fighter = state.Get(LocalSlot);
            if (!isActiveAndEnabled || state.phase != Phase.Playing || fighter.health <= 0)
            {
                playerInput.ClearPresses();
                return default;
            }
            var input = inputOverride != null ? inputOverride() :
                playerInput.Read(map.vista, fighter.WithMotion(map.motors[LocalSlot].currentState));
            playerInput.ClearPresses();
            input.sequence = ++sequence;
            return input;
        }

        void LateUpdate()
        {
            if (!initialized)
                return;
            var confirmed = map.match.Confirmed;
            if (confirmed.effects.isDisposed)
                return;
            for (int i = 0; i < confirmed.effects.Count; i++)
            {
                var effect = confirmed.effects[i];
                if (effect.serial <= lastEffect)
                    continue;
                lastEffect = effect.serial;
                Present(effect);
            }
            for (int i = 0; i < fighters.Length; i++)
            {
                var vitals = confirmed.Get(i);
                var motion = map.motors[i].viewState;
                if (motion.life != vitals.life)
                    motion = map.motors[i].ConfirmedMotion;
                if (displayed[i].motion.life != motion.life && motion.life > 0)
                    fighters[i].Revive();
                displayed[i] = vitals.WithMotion(motion);
                fighters[i].Apply(displayed[i]);
            }
            map.effects.ShowRockets(map.match.viewState.rockets);
        }

        void OnGUI()
        {
            if (initialized)
                hud.Draw(Frame, displayed, map.rules.health, playerInput.SelectedGun, playerInput.CursorPosition);
        }

        void OnDisable()
        {
            if (initialized && map && map.motors[LocalSlot])
            {
                map.motors[LocalSlot].readInput = null;
                map.motors[LocalSlot].LocalShot.RemoveListener(Flash);
            }
        }

        void OnDestroy() => hud.Dispose();
    }
}
