using System;

namespace LearnPurrnet.Arena
{
    sealed class ShotFeedback
    {
        readonly ArenaRoomView view;
        readonly ArenaFighterView[] fighters;
        readonly ArenaHud hud;
        readonly Action<CombatEffect> observed;
        readonly int slot;
        int lastFlash, lastEffect;
        public int ConfirmedHits { get; private set; }

        public ShotFeedback(ArenaRoomView view, ArenaFighterView[] fighters, ArenaHud hud, int slot,
                            int lastEffect, Action<CombatEffect> observed)
        {
            this.view = view;
            this.fighters = fighters;
            this.hud = hud;
            this.slot = slot;
            this.lastEffect = lastEffect;
            this.observed = observed;
        }
        public void Show(MatchState confirmed)
        {
            for (int i = 0; i < confirmed.effects.Count; i++)
            {
                var effect = confirmed.effects[i];
                if (effect.serial <= lastEffect)
                    continue;
                lastEffect = effect.serial;
                Present(effect);
            }
        }
        public void Flash(CombatEffect cue)
        {
            if (cue.slot == slot && cue.sequence <= lastFlash)
                return;
            if (cue.slot == slot)
                lastFlash = cue.sequence;
            var gun = cue.kind == Cue.Rifle ? Gun.Rifle : Gun.Launcher;
            if (cue.slot < fighters.Length) fighters[cue.slot].Kick(gun);
            view.effects.Flash(cue.start, cue.end, gun);
#if ARENA_SMOKE
            if (cue.slot == slot) view.gameObject.SendMessage("ObserveLocalFlash", cue.sequence, UnityEngine.SendMessageOptions.DontRequireReceiver);
#endif
        }

        void Present(CombatEffect cue)
        {
            observed(cue);
            if (cue.kind == Cue.Hit || cue.kind == Cue.Kill)
            {
                if (cue.id < fighters.Length) fighters[cue.id].React(cue.kind == Cue.Kill);
                else view.React(cue.id - fighters.Length, cue.kind == Cue.Kill);
                if (cue.kind == Cue.Hit && cue.slot == slot)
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
            view.effects.Present(cue);
        }

    }
}
