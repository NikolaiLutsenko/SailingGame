using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace SailingGame.Core
{
    /// <summary>
    /// A PS gamepad (DualSense / DualShock 4, any gamepad the Input System knows) next to the keyboard and mouse
    /// (#155, MECHANICS.md M10.9). The device in use switches by itself: a pad button or a stick past its dead zone —
    /// the pad (the cursor hidden); a key, a mouse button, the wheel or the mouse moved — the keyboard and mouse.
    /// Runs before every other script's Update, so all of them see the same device in a frame.
    /// A pad button a window has taken this frame (<see cref="Take"/>) is not seen again by the battle's keys.
    /// </summary>
    [DefaultExecutionOrder(-10000)]
    public class PadInput : MonoBehaviour
    {
        /// <summary>The pad is the device in use (its last input came after the keyboard's and mouse's).</summary>
        public static bool UsingPad { get; private set; }

        /// <summary>The current gamepad, or null (none plugged in).</summary>
        public static Gamepad Pad => Gamepad.current;

        /// <summary>The pad aims (#155, M10.9): it is the device in use and no window has it.</summary>
        public static bool AimPad => UsingPad && Pad != null && !SailingGame.UI.PadNav.Active;

        /// <summary>L2 held: the right stick looks round instead of moving the aim (#155).</summary>
        public static bool LookHeld => Pad != null && Pad.leftTrigger.ReadValue() > 0.3f;

        const float StickWake = 0.35f;     // a stick past this wakes the pad (drift stays under it)
        const float TriggerWake = 0.3f;
        const float MouseWake = 3f;        // px of mouse movement in a frame that count as the mouse in use

        static readonly HashSet<ButtonControl> taken = new HashSet<ButtonControl>();
        static int takenFrame = -1;
        static PadInput instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Make()
        {
            if (instance != null || Application.isBatchMode) return;
            var go = new GameObject("Pad Input");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<PadInput>();
            go.AddComponent<PadCursor>();
            PadHaptics.Make(go);   // vibration and the DualSense's R2 (#155)
        }

        void Update()
        {
            bool pad = PadActive(), keys = KeysActive();
            if (pad && !UsingPad) Switch(true);
            else if (keys && !pad && UsingPad) Switch(false);
            CreateButton();
            SailingGame.UI.PadNav.Tick();
        }

        /// <summary>Create (Share on a DualShock 4) let go before <see cref="CreateHoldTime"/>: the minimap on / off.</summary>
        public static bool CreateTapped { get; private set; }
        /// <summary>Create held <see cref="CreateHoldTime"/>: the free camera on / off (once a press).</summary>
        public static bool CreateHeld { get; private set; }
        const float CreateHoldTime = 0.8f;
        static float createDown = -1f;

        static void CreateButton()
        {
            CreateTapped = CreateHeld = false;
            var b = Pad?.selectButton;
            if (b == null) { createDown = -1f; return; }
            float now = Time.unscaledTime;
            if (b.wasPressedThisFrame) createDown = now;
            if (createDown < 0f) return;
            if (!b.isPressed)
            {
                CreateTapped = now - createDown < CreateHoldTime;
                createDown = -1f;
            }
            else if (now - createDown >= CreateHoldTime)
            {
                CreateHeld = true;
                createDown = -1f;   // once; the release does nothing
            }
        }

        static void Switch(bool toPad)
        {
            UsingPad = toPad;
            if (toPad) Cursor.visible = false;
            else if (Cursor.lockState != CursorLockMode.Locked) Cursor.visible = true;
            Debug.Log(toPad ? $"[Input] gamepad ({Pad?.displayName}) by {wokeBy}" : "[Input] keyboard and mouse");
        }

        static string wokeBy = "";   // what switched to the pad (the log: a drifting stick shows here)

        static bool PadActive()
        {
            var p = Pad;
            if (p == null) return false;
            Vector2 l = p.leftStick.ReadValue(), r = p.rightStick.ReadValue();
            if (l.sqrMagnitude > StickWake * StickWake) { wokeBy = $"left stick {l}"; return true; }
            if (r.sqrMagnitude > StickWake * StickWake) { wokeBy = $"right stick {r}"; return true; }
            float lt = p.leftTrigger.ReadValue(), rt = p.rightTrigger.ReadValue();
            if (lt > TriggerWake || rt > TriggerWake) { wokeBy = $"triggers {lt:F2} / {rt:F2}"; return true; }
            foreach (var b in Buttons(p)) if (b.wasPressedThisFrame) { wokeBy = b.name; return true; }
            return false;
        }

        static bool KeysActive()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.anyKey.wasPressedThisFrame) return true;
            var m = Mouse.current;
            if (m == null) return false;
            if (m.leftButton.wasPressedThisFrame || m.rightButton.wasPressedThisFrame || m.middleButton.wasPressedThisFrame) return true;
            if (m.scroll.ReadValue().sqrMagnitude > 0.01f) return true;
            // a locked cursor (the deck view) reports no movement of its own: its delta is the mouse's
            return m.delta.ReadValue().sqrMagnitude > MouseWake * MouseWake;
        }

        static IEnumerable<ButtonControl> Buttons(Gamepad p)
        {
            yield return p.buttonSouth; yield return p.buttonEast; yield return p.buttonWest; yield return p.buttonNorth;
            yield return p.leftShoulder; yield return p.rightShoulder;
            yield return p.startButton; yield return p.selectButton;
            yield return p.leftStickButton; yield return p.rightStickButton;
            yield return p.dpad.up; yield return p.dpad.down; yield return p.dpad.left; yield return p.dpad.right;
            if (p is UnityEngine.InputSystem.DualShock.DualShockGamepad ds && ds.touchpadButton != null) yield return ds.touchpadButton;
        }

        // ------------------------------------------------------------------ buttons

        /// <summary>The button went down this frame and nothing took it yet.</summary>
        public static bool Down(ButtonControl b)
        {
            if (b == null || !b.wasPressedThisFrame) return false;
            if (takenFrame != Time.frameCount) { taken.Clear(); takenFrame = Time.frameCount; }
            return !taken.Contains(b);
        }

        /// <summary>The button went down this frame: true once, then it is taken (nobody else sees it this frame).</summary>
        public static bool Take(ButtonControl b)
        {
            if (!Down(b)) return false;
            taken.Add(b);
            return true;
        }

        /// <summary>Held now.</summary>
        public static bool Held(ButtonControl b) => b != null && b.isPressed;

        /// <summary>The pad's touchpad click (DualSense / DualShock 4); null on other pads.</summary>
        public static ButtonControl Touchpad => Pad is UnityEngine.InputSystem.DualShock.DualShockGamepad ds ? ds.touchpadButton : null;

        /// <summary>
        /// Esc, or the pad's ○ / Options: closes the window on top. Taken, so one press closes one thing
        /// and the battle never sees it (○ also picks the enemy there).
        /// </summary>
        public static bool Cancel()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame) return true;
            var p = Pad;
            return p != null && (Take(p.buttonEast) || Take(p.startButton));
        }

        /// <summary>Esc, or the pad's Options: the game menu (in a battle ○ is the enemy pick, not the menu).</summary>
        public static bool Menu()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.escapeKey.wasPressedThisFrame) return true;
            var p = Pad;
            return p != null && Take(p.startButton);
        }

        /// <summary>A stick with a dead zone, rescaled so it starts from 0 at the zone's edge.</summary>
        public static Vector2 Stick(StickControl s, float dead = 0.2f)
        {
            if (s == null) return Vector2.zero;
            Vector2 v = s.ReadValue();
            float m = v.magnitude;
            if (m <= dead) return Vector2.zero;
            return v / m * Mathf.Clamp01((m - dead) / (1f - dead));
        }
    }

    /// <summary>With the pad in use the system cursor stays hidden, whatever else showed it this frame.</summary>
    [DefaultExecutionOrder(10000)]
    public class PadCursor : MonoBehaviour
    {
        void LateUpdate()
        {
            if (PadInput.UsingPad && Cursor.visible) Cursor.visible = false;
        }
    }
}
