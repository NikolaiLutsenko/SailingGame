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
        bool holdFired, looking;
        // GunLaying (M10.8): a short wheel-button press that hardly moved the mouse is a click (the deck view)
        const float WheelClickSlop = 4f;   // px of mouse movement while held
        float mmbDownTime = -1f, mmbMoved;
        Vector2 savedCursor;

        /// <summary>The wheel button is held this frame.</summary>
        public bool Looking => looking;

        public CameraInputFrame Read()
        {
            var f = new CameraInputFrame { holdProgress = -1f };
            var mouse = Mouse.current;
            if (mouse == null) return f;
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
            if (Mathf.Abs(scroll) > 0.01f && !SailingGame.UI.BattleLogPanel.Blocks(f.cursor) && !SailingGame.UI.StatsWindow.IsOpen &&
                !SailingGame.UI.WeatherOverlay.Blocks(f.cursor) && !SailingGame.UI.BattleSummaryWindow.IsOpen &&
                !SailingGame.UI.BattleMinimap.Blocks(f.cursor))   // over the log the wheel scrolls it; over the minimap it zooms the map; over the weather window or the battle summary nothing
            {
                if (shiftHeld) f.shift = Mathf.Sign(scroll);
                else if (!laying || (kb != null && kb.ctrlKey.isPressed)) f.zoom = Mathf.Sign(scroll);
            }
            return f;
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
            return kb != null && kb.vKey.wasPressedThisFrame && !SailingGame.UI.WeatherOverlay.Typing &&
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
                if (!windows && Mathf.Abs(sv) > 0.01f && !SailingGame.UI.BattleLogPanel.Blocks(cursor) && !SailingGame.UI.WeatherOverlay.Blocks(cursor) &&
                    !SailingGame.UI.BattleMinimap.Blocks(cursor))
                    f.speedSteps = Mathf.Sign(sv);
            }
            if (kb != null && !windows && !SailingGame.UI.WeatherOverlay.Typing)
            {
                f.move = new Vector3(Axis(kb.dKey, kb.aKey), Axis(kb.eKey, kb.qKey), Axis(kb.wKey, kb.sKey));
                f.fast = kb.shiftKey.isPressed;
                f.slow = kb.ctrlKey.isPressed;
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
