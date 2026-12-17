using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace SailingGame.CameraControl
{
    /// <summary>One frame of camera input, already turned into gestures.</summary>
    public struct CameraInputFrame
    {
        /// <summary>A short right click: switch the aiming view on / off.</summary>
        public bool click;
        /// <summary>Right button held past a click: 0..1 towards a hold; negative = not holding.</summary>
        public float holdProgress;
        /// <summary>The right button has just been held long enough (once per press).</summary>
        public bool holdDone;
        /// <summary>The wheel button is held: the mouse looks round.</summary>
        public bool look;
        /// <summary>Mouse movement while looking, pixels.</summary>
        public Vector2 lookDelta;
        /// <summary>Wheel turned without Shift: +1 = away from you (closer), -1 = towards you, 0 = none.</summary>
        public float zoom;
        /// <summary>Wheel turned with Shift: +1 / -1 / 0.</summary>
        public float shift;
        /// <summary>Cursor position, pixels from the bottom-left (where it stood when looking began, while looking).</summary>
        public Vector2 cursor;
        /// <summary>GunLaying (M10.8): Tab — pick the enemy under the cursor / drop the pick / pick the nearest.</summary>
        public bool tab;
        /// <summary>The pad's ○ (#155): the nearest enemy, then the next one out, then none.</summary>
        public bool nextTarget;
        /// <summary>The pad's ✕ tapped (#155): the camera's distance to its next step (near, middle, far, round).</summary>
        public bool zoomStep;
        /// <summary>The pad's ✕ held (#155, user 2026-12-14): straight onto the deck, or off it.</summary>
        public bool deck;
    }

    /// <summary>One frame of input for the free flight (FlyMode).</summary>
    public struct FlyInputFrame
    {
        /// <summary>Right or wheel button held: the mouse looks round.</summary>
        public bool look;
        /// <summary>Mouse movement while looking, pixels.</summary>
        public Vector2 lookDelta;
        /// <summary>x: A / D (right +), y: Q / E (up +), z: W / S (forward +).</summary>
        public Vector3 move;
        public bool fast, slow;
        /// <summary>Wheel notches: + = faster.</summary>
        public float speedSteps;
    }

    /// <summary>
    /// The only place the camera reads the mouse and keyboard and touches the cursor.
    /// Right button: a short press = click; held = a hold that completes after <see cref="holdTime"/>
    /// (pressed between the two and let go = nothing). Wheel button held: look round — the cursor is hidden and
    /// locked, and comes back where it was when the button is let go. Wheel: distance; Shift + wheel: side shift.
    /// </summary>
    [Serializable]
    public class CameraInput
    {
        [Tooltip("A right press shorter than this is a click, s")]
        public float clickTime = 0.25f;
        [Tooltip("A right press this long is a hold (take / switch / drop the target), s")]
        public float holdTime = 1.5f;

        float rmbDownTime = -1f;
        float crossDownTime = -1f;   // the pad's ✕ went down (a tap steps the distance, a hold goes to the deck)
        const float PadDeckHold = 0.4f;
        bool holdFired, looking;
        // GunLaying (M10.8): a short wheel-button press that hardly moved the mouse is a click (the deck view)
        const float WheelClickSlop = 4f;   // px of mouse movement while held
        float mmbDownTime = -1f, mmbMoved;
        Vector2 savedCursor;

        /// <summary>The wheel button is held this frame.</summary>
        public bool Looking => looking;

        // The pad's right stick at full tilt turns the camera as a mouse moved this many px a second (#155); a const: a
        // new serialized field would keep its first value in the scene's built data
        const float PadLookSpeed = 900f;

        public CameraInputFrame Read()
        {
            var f = new CameraInputFrame { holdProgress = -1f };
            var mouse = Mouse.current;
            if (mouse == null) { ReadPad(ref f); return f; }
            float now = Time.unscaledTime;
            f.cursor = mouse.position.ReadValue();

            // GunLaying (on trial, M10.8): the right button locks the aim point (GunLaying reads it), the deck view is a
            // wheel-button click, the pick is Tab, the distance Ctrl + wheel (the bare wheel sets the aim's height)
            bool laying = SailingGame.Combat.GunLaying.KeysOn;
            if (!laying) ReadRightButton(mouse.rightButton, now, ref f);
            else { rmbDownTime = -1f; f.tab = TabPressed(); }
            ReadLook(mouse, now, laying, ref f);

            // Scroll units differ between setups (±1 or ±120 per notch): only the direction matters.
            // macOS and many mouse / touchpad drivers turn Shift + wheel into a horizontal scroll: take either axis then.
            Vector2 sv = mouse.scroll.ReadValue();
            var kb = Keyboard.current;
            bool shiftHeld = kb != null && kb.shiftKey.isPressed;
            float scroll = shiftHeld && Mathf.Abs(sv.y) < 0.01f ? sv.x : sv.y;
            if (Mathf.Abs(scroll) > 0.01f && !SailingGame.UI.CheckListPanel.Blocks(f.cursor) && !SailingGame.UI.StatsWindow.IsOpen &&
                !SailingGame.UI.WeatherOverlay.Blocks(f.cursor) && !SailingGame.UI.BattleSummaryWindow.IsOpen &&
                !SailingGame.UI.BattleMinimap.Blocks(f.cursor) && !SailingGame.UI.ReplayPlayer.Blocks(f.cursor))   // over the check list the wheel scrolls it; over the minimap it zooms the map; over the weather window or the battle summary nothing
            {
                if (shiftHeld) f.shift = Mathf.Sign(scroll);
                else if (!laying || (kb != null && kb.ctrlKey.isPressed)) f.zoom = Mathf.Sign(scroll);
            }
            ReadPad(ref f);
            return f;
        }

        /// <summary>
        /// The pad (#155, M10.9), unless a window has it: the right stick looks round (as the wheel button held and the
        /// mouse moved), ✕ — the distance's next step, R3 — the deck view and back, ○ — the next enemy.
        /// </summary>
        void ReadPad(ref CameraInputFrame f)
        {
            var pad = SailingGame.Core.PadInput.Pad;
            if (pad == null || SailingGame.UI.PadNav.Active || SailingGame.UI.WeatherOverlay.Typing) return;
            // with GunLaying the right stick aims and R3 pins (M10.9): the camera looks only with L2 held
            bool aims = SailingGame.Combat.GunLaying.KeysOn;
            Vector2 s = !aims || SailingGame.Core.PadInput.LookHeld ? SailingGame.Core.PadInput.Stick(pad.rightStick) : Vector2.zero;
            if (s != Vector2.zero && !looking)
            {
                f.look = true;
                f.lookDelta = s * PadLookSpeed * Time.unscaledDeltaTime;
            }
            // ✕: a tap — the next distance (on its release), held PadDeckHold — the deck and back, at once
            var cross = pad.buttonSouth;
            if (SailingGame.Core.PadInput.Down(cross)) crossDownTime = Time.unscaledTime;
            if (crossDownTime >= 0f && cross.isPressed && Time.unscaledTime - crossDownTime >= PadDeckHold) { f.deck = true; crossDownTime = -1f; }
            else if (crossDownTime >= 0f && !cross.isPressed) { f.zoomStep = true; crossDownTime = -1f; }
            if (!aims && SailingGame.Core.PadInput.Down(pad.rightStickButton)) f.click = true;
            if (SailingGame.Core.PadInput.Down(pad.buttonEast)) f.nextTarget = true;
        }

        void ReadRightButton(ButtonControl rmb, float now, ref CameraInputFrame f)
        {
            if (rmb.wasPressedThisFrame) { rmbDownTime = now; holdFired = false; }
            if (rmbDownTime < 0f) return;
            float held = now - rmbDownTime;
            if (rmb.isPressed)
            {
                if (!holdFired && held >= holdTime) { holdFired = true; f.holdDone = true; }
                if (!holdFired && held > clickTime)
                    f.holdProgress = Mathf.InverseLerp(clickTime, Mathf.Max(holdTime, clickTime + 0.01f), held);
                return;
            }
            // Let go
            if (held <= clickTime) f.click = true;
            rmbDownTime = -1f;
        }

        static bool TabPressed()
        {
            var kb = Keyboard.current;
            return kb != null && kb.tabKey.wasPressedThisFrame && !SailingGame.UI.WeatherOverlay.Typing &&
                   !SailingGame.UI.ShipSelectWindow.IsOpen && !SailingGame.UI.StatsWindow.IsOpen && !SailingGame.UI.GameMenu.IsOpen;
        }

        void ReadLook(Mouse mouse, float now, bool clickToo, ref CameraInputFrame f)
        {
            bool held = mouse.middleButton.isPressed;
            if (mouse.middleButton.wasPressedThisFrame) { mmbDownTime = now; mmbMoved = 0f; }
            else if (held && mmbDownTime >= 0f) mmbMoved += mouse.delta.ReadValue().magnitude;
            if (!held && mmbDownTime >= 0f)
            {
                // Let go: a click if short and still (the cursor comes back where it was, as after a look)
                if (clickToo && now - mmbDownTime <= clickTime && mmbMoved < WheelClickSlop) f.click = true;
                mmbDownTime = -1f;
            }
            if (held && !looking)
            {
                looking = true;
                savedCursor = mouse.position.ReadValue();
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
            else if (!held && looking)
            {
                Release();
            }
            f.look = looking;
            // The frame the cursor gets locked it jumps to the centre: that jump is not a look
            if (looking && !mouse.middleButton.wasPressedThisFrame) f.lookDelta = mouse.delta.ReadValue();
            if (looking) f.cursor = savedCursor;
        }

        /// <summary>V was pressed: the free flight on / off (not while a text field takes the keys or a window is open).</summary>
        public bool FlyToggle()
        {
            var kb = Keyboard.current;
            bool pressed = (kb != null && kb.vKey.wasPressedThisFrame) ||
                           (SailingGame.Core.PadInput.CreateHeld && !SailingGame.UI.PadNav.Active);   // the pad: Create held (#155)
            return pressed && !SailingGame.UI.WeatherOverlay.Typing &&
                   !SailingGame.UI.ShipSelectWindow.IsOpen && !SailingGame.UI.StatsWindow.IsOpen && !SailingGame.UI.GameMenu.IsOpen;
        }

        /// <summary>Input of the free flight; the ship's own keys are off meanwhile (PlayerShipInput).</summary>
        public FlyInputFrame ReadFly()
        {
            var f = new FlyInputFrame();
            var mouse = Mouse.current;
            var kb = Keyboard.current;
            bool windows = SailingGame.UI.GameMenu.IsOpen || SailingGame.UI.ShipSelectWindow.IsOpen || SailingGame.UI.StatsWindow.IsOpen;
            if (mouse != null)
            {
                bool held = !windows && (mouse.rightButton.isPressed || mouse.middleButton.isPressed);
                bool pressedNow = mouse.rightButton.wasPressedThisFrame || mouse.middleButton.wasPressedThisFrame;
                if (held && !looking)
                {
                    looking = true;
                    savedCursor = mouse.position.ReadValue();
                    Cursor.lockState = CursorLockMode.Locked;
                    Cursor.visible = false;
                }
                else if (!held && looking) Release();
                f.look = looking;
                if (looking && !pressedNow) f.lookDelta = mouse.delta.ReadValue();
                Vector2 cursor = mouse.position.ReadValue();
                float sv = mouse.scroll.ReadValue().y;
                if (!windows && Mathf.Abs(sv) > 0.01f && !SailingGame.UI.CheckListPanel.Blocks(cursor) && !SailingGame.UI.WeatherOverlay.Blocks(cursor) &&
                    !SailingGame.UI.BattleMinimap.Blocks(cursor) && !SailingGame.UI.ReplayPlayer.Blocks(cursor))
                    f.speedSteps = Mathf.Sign(sv);
            }
            if (kb != null && !windows && !SailingGame.UI.WeatherOverlay.Typing)
            {
                f.move = new Vector3(Axis(kb.dKey, kb.aKey), Axis(kb.eKey, kb.qKey), Axis(kb.wKey, kb.sKey));
                f.fast = kb.shiftKey.isPressed;
                f.slow = kb.ctrlKey.isPressed;
            }
            // the pad (#155): the left stick flies, the right one looks, L2 / R2 down / up, D-pad ↑ / ↓ the speed, L1 ×¼, R1 ×4
            var pad = SailingGame.Core.PadInput.Pad;
            if (pad != null && !windows && !SailingGame.UI.PadNav.Active)
            {
                Vector2 m = SailingGame.Core.PadInput.Stick(pad.leftStick);
                float up = pad.rightTrigger.ReadValue() - pad.leftTrigger.ReadValue();
                if (m != Vector2.zero || Mathf.Abs(up) > 0.1f) f.move = new Vector3(m.x, up, m.y);
                Vector2 s = SailingGame.Core.PadInput.Stick(pad.rightStick);
                if (s != Vector2.zero && !looking) { f.look = true; f.lookDelta = s * PadLookSpeed * Time.unscaledDeltaTime; }
                if (SailingGame.Core.PadInput.Down(pad.dpad.up)) f.speedSteps = 1f;
                if (SailingGame.Core.PadInput.Down(pad.dpad.down)) f.speedSteps = -1f;
                f.fast |= pad.rightShoulder.isPressed;
                f.slow |= pad.leftShoulder.isPressed;
            }
            return f;
        }

        static float Axis(KeyControl plus, KeyControl minus) => (plus.isPressed ? 1f : 0f) - (minus.isPressed ? 1f : 0f);

        /// <summary>Forgets a right press begun before the flight (so leaving the flight is not a click).</summary>
        public void ResetButtons()
        {
            rmbDownTime = -1f;
            mmbDownTime = -1f;
            holdFired = false;
        }

        /// <summary>Stops looking: the cursor shows again where it was. Also call it when the camera is disabled.</summary>
        public void Release()
        {
            if (!looking) return;
            looking = false;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            Mouse.current?.WarpCursorPosition(savedCursor);
        }
    }
}
