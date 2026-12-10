using System;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    [DefaultExecutionOrder(-1100)]
    public sealed class ArenaPlay : MonoBehaviour, IRoomView
    {
        public ArenaMap map;
        public ArenaRoomView viewPrefab;
        public ArenaRoomView View { get; private set; }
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
        ShotFeedback feedback;
        public int ConfirmedHits => feedback?.ConfirmedHits ?? 0;

        public void Bind(int slot)
        {
            View = Instantiate(viewPrefab, map.transform);
            LocalSlot = slot;
            map.motors[slot].readInput = ReadCommand;
            feedback = new ShotFeedback(View, fighters, hud, slot, map.match.Confirmed.effectSerial,
                                        PresentConfirmed);
            map.motors[slot].LocalShot.AddListener(feedback.Flash);
            var frame = Frame;
            for (int i = 0; i < 2; i++)
            {
                fighters[i] = Instantiate(View.fighterPrefab, View.transform);
                displayed[i] = frame.Get(i);
                fighters[i].dummy = map.match.practice && i == 1;
                fighters[i].Tint(i == slot || frame.mode == ArenaMode.Coop ? new Color(.1f, .82f, .79f) : new Color(.98f, .34f, .15f));
                fighters[i].Apply(displayed[i]);
                if (fighters[i].dummy)
                    fighters[i].animator.transform.localRotation = Quaternion.Euler(0, -70, 0);
            }
            View.vista.gameObject.SetActive(true);
            hud.Bind(View.vista, slot, map.match.practice);
            if(frame.mode == ArenaMode.Coop) View.BindWave(map, map.match.Confirmed);
            initialized = true;
        }

        void PresentConfirmed(CombatEffect cue)
        {
#if UNITY_EDITOR || ARENA_DEV
            map.motors[LocalSlot].samples.Presented(map.motors[LocalSlot], cue);
#endif
            ConfirmedEffect?.Invoke(cue);
        }

        void Update()
        {
            if (!initialized)
                return;
            View.vista.orthographicSize = Mathf.Max(3.5f, 9.2f / View.vista.aspect);
            playerInput.CaptureFrame();
            if (playerInput.LeavePressed)
                leave?.Invoke();
        }

        FighterInput ReadCommand() => playerInput.ReadCommand(map, LocalSlot, View.vista, isActiveAndEnabled, inputOverride);

        void LateUpdate()
        {
            if (!initialized)
                return;
            var confirmed = map.match.Confirmed;
            if (confirmed.effects.isDisposed)
                return;
            feedback.Show(confirmed);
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
            if (confirmed.mode == ArenaMode.Coop) View.ShowWave(confirmed);
            View.effects.ShowRockets(map.match.viewState.rockets);
        }

        void OnGUI()
        {
            if (initialized)
                hud.Draw(Frame, displayed, map.rules.health, playerInput.SelectedGun, playerInput.CursorPosition);
        }

        public void Hide()
        {
            enabled = false;
            if (View) { View.gameObject.SetActive(false); Destroy(View.gameObject); }
            Destroy(this);
        }

        void OnDisable()
        {
            if (initialized && map && map.motors[LocalSlot])
            {
                map.motors[LocalSlot].readInput = null;
                map.motors[LocalSlot].LocalShot.RemoveListener(feedback.Flash);
            }
        }

        void OnDestroy() => hud.Dispose();
    }
}
