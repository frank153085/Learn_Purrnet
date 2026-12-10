using UnityEngine;
using System;

namespace LearnPurrnet.Arena
{
    internal sealed class ArenaPlayerInput
    {
        public Gun SelectedGun { get; private set; }
        public Vector2 CursorPosition { get; private set; }
        public bool LeavePressed { get; private set; }
        float horizontal;
        bool focused, jumpPressed, firePressed, fireHeld;

        public void CaptureFrame()
        {
            focused = Application.isFocused;
            CursorPosition = Input.mousePosition;
            LeavePressed = Input.GetKeyDown(KeyCode.Escape);
            horizontal = focused ? Input.GetAxisRaw("Horizontal") : 0;
            fireHeld = focused && Input.GetMouseButton(0);
            if (focused && Input.GetKeyDown(KeyCode.Alpha1))
                SelectedGun = Gun.Rifle;
            if (focused && Input.GetKeyDown(KeyCode.Alpha2))
                SelectedGun = Gun.Launcher;

            // A render frame can end before the next combat tick consumes these presses.
            jumpPressed |= focused && Input.GetKeyDown(KeyCode.Space);
            firePressed |= focused && Input.GetMouseButtonDown(0);
        }

        public FighterInput Read(Camera camera, FighterState fighter)
        {
            Vector2 cursor = camera.ScreenToWorldPoint(CursorPosition);
            Vector2 direction = cursor - ArenaMap.Shoulder(fighter.position, SelectedGun);
            return new FighterInput
            {
                move = horizontal,
                aim = direction.sqrMagnitude > .001f ? direction.normalized : fighter.aim,
                gun = SelectedGun,
                jump = jumpPressed,
                fire = focused && (firePressed || fireHeld)
            };
        }

        public void ClearPresses()
        {
            jumpPressed = false;
            firePressed = false;
        }
        int sequence;
        public FighterInput ReadCommand(ArenaMap map, int slot, Camera camera, bool active, Func<FighterInput> overrideInput)
        {
            var state = map.match.currentState;
            var fighter = state.Get(slot);
            if (!active || state.phase != Phase.Playing || fighter.health <= 0)
            {
                ClearPresses();
                return default;
            }
            var input = overrideInput != null ? overrideInput() :
                Read(camera, fighter.WithMotion(map.motors[slot].currentState));
            ClearPresses();
            input.sequence = ++sequence;
            return input;
        }

    }
}
