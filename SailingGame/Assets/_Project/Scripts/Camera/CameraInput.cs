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

            ReadRightButton(mouse.rightButton, now, ref f);
            ReadLook(mouse, ref f);

            // Scroll units differ between setups (±1 or ±120 per notch): only the direction matters.
            // macOS and many mouse / touchpad drivers turn Shift + wheel into a horizontal scroll: take either axis then.
            Vector2 sv = mouse.scroll.ReadValue();
            var kb = Keyboard.current;
            bool shiftHeld = kb != null && kb.shiftKey.isPressed;
            float scroll = shiftHeld && Mathf.Abs(sv.y) < 0.01f ? sv.x : sv.y;
            if (Mathf.Abs(scroll) > 0.01f && !SailingGame.UI.BattleLogPanel.Blocks(f.cursor) && !SailingGame.UI.StatsWindow.IsOpen &&
                !SailingGame.UI.WeatherOverlay.Blocks(f.cursor) && !SailingGame.UI.BattleSummaryWindow.IsOpen)   // over the log the wheel scrolls it; over the weather window or the battle summary nothing
            {
                if (shiftHeld) f.shift = Mathf.Sign(scroll);
                else f.zoom = Mathf.Sign(scroll);
            }
            if (logInput) LogInput(mouse, kb, sv, f);
            return f;
        }

        [Tooltip("TEMPORARY diagnostics (2026-12-09): log the modifier keys, the wheel and its button to the console, " +
                 "to find why Shift + wheel does nothing on one machine")]
        public bool logInput = true;
        bool lastShift, lastCtrl, lastAlt, lastMiddle, loggedDevices;

        void LogInput(Mouse mouse, Keyboard kb, Vector2 sv, in CameraInputFrame f)
        {
            if (!loggedDevices)
            {
                loggedDevices = true;
                var sb = new System.Text.StringBuilder("[CameraInput] devices:");
                foreach (var d in InputSystem.devices) sb.Append($" {d.layout} '{d.displayName}' ({d.description.manufacturer} {d.description.product});");
                Debug.Log(sb.ToString());
            }
            bool shift = kb != null && kb.shiftKey.isPressed, ctrl = kb != null && kb.ctrlKey.isPressed,
                 alt = kb != null && kb.altKey.isPressed, middle = mouse.middleButton.isPressed;
            if (shift != lastShift || ctrl != lastCtrl || alt != lastAlt || middle != lastMiddle)
                Debug.Log($"[CameraInput] keys: shift {shift} (L {kb?.leftShiftKey.isPressed} R {kb?.rightShiftKey.isPressed}), " +
                          $"ctrl {ctrl}, alt {alt}, wheel button {middle}");
            lastShift = shift; lastCtrl = ctrl; lastAlt = alt; lastMiddle = middle;
            if (sv != Vector2.zero)
                Debug.Log($"[CameraInput] wheel raw ({sv.x:F2}, {sv.y:F2}), shift {shift}, ctrl {ctrl} → zoom {f.zoom}, side shift {f.shift}" +
                          (f.zoom == 0f && f.shift == 0f ? $" (blocked: log {SailingGame.UI.BattleLogPanel.Blocks(f.cursor)}, " +
                           $"stats {SailingGame.UI.StatsWindow.IsOpen}, weather {SailingGame.UI.WeatherOverlay.Blocks(f.cursor)}, " +
                           $"summary {SailingGame.UI.BattleSummaryWindow.IsOpen})" : ""));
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

        void ReadLook(Mouse mouse, ref CameraInputFrame f)
        {
            bool held = mouse.middleButton.isPressed;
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
