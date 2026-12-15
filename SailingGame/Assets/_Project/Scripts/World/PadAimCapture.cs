using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace SailingGame.World
{
    /// <summary>
    /// -captureIslands -capturePadAim (#155): the pad's aim checked without a pad — a virtual gamepad is added and its
    /// right stick, R3, L2 and ✕ are driven; shots of the aim from the third person and from the deck go to
    /// Screenshots/padaim, then the game quits (IslandViewCapture).
    /// </summary>
    public static class PadAimCapture
    {
        static Gamepad pad;
        static GamepadState state;

        public static IEnumerator Run()
        {
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Screenshots", "padaim"));
            Directory.CreateDirectory(dir);
            pad = InputSystem.AddDevice<Gamepad>("CapturePad");
            state = new GamepadState();
            Debug.Log("[PadAim] virtual pad added");

            // wake the pad mode with a tap of the stick, then let it settle
            yield return Stick(new Vector2(0.5f, 0f), 0.05f);
            yield return Wait(1f);
            yield return Shot(dir, "1_third_start");
            yield return Stick(new Vector2(0f, 1f), 1.2f);     // away
            yield return Shot(dir, "2_third_away");
            yield return Stick(new Vector2(1f, 0f), 1.0f);     // right on the screen
            yield return Shot(dir, "3_third_right");
            yield return Press(GamepadButton.RightStick);      // R3: pinned
            yield return Wait(0.6f);
            yield return Shot(dir, "4_third_pinned");
            yield return Stick(new Vector2(-1f, -0.5f), 1.0f); // the crosshair moves, the pinned zone stays
            yield return Shot(dir, "5_third_moved_after_pin");
            yield return Press(GamepadButton.RightStick);      // R3 again: unpinned
            // L1 held: the wheel; the left stick to the other side — the aim goes over at once, L1 still held
            var side0 = SailingGame.Combat.GunLaying.FireSide;
            float lean = side0 == SailingGame.Combat.Broadside.Starboard ? -1f : 1f;
            state = state.WithButton(GamepadButton.LeftShoulder, true);
            Queue();
            yield return Wait(0.4f);
            state.leftStick = new Vector2(lean, 0f);
            Queue();
            yield return Wait(0.3f);
            Debug.Log($"[PadAim] wheel: L1 still held, {side0} → {SailingGame.Combat.GunLaying.FireSide}");
            yield return Shot(dir, "5b_wheel_open");
            state.leftStick = Vector2.zero;   // the stick let go first: the choice stays
            Queue();
            yield return Wait(0.2f);
            state = state.WithButton(GamepadButton.LeftShoulder, false);
            Queue();
            yield return null;
            state.leftStick = Vector2.zero;
            Queue();
            yield return Wait(0.8f);
            Debug.Log($"[PadAim] wheel: {side0} → {SailingGame.Combat.GunLaying.FireSide}");
            yield return Shot(dir, "5c_after_wheel_side");
            // ✕ held: straight onto the deck
            var view = Object.FindFirstObjectByType<SailingGame.CameraControl.ShipCamera>();
            state = state.WithButton(GamepadButton.South, true);
            Queue();
            yield return Wait(0.6f);
            state = state.WithButton(GamepadButton.South, false);
            Queue();
            yield return Wait(0.4f);
            Debug.Log($"[PadAim] view: {(view != null ? view.Mode.ToString() : "none")}");
            yield return Wait(1.5f);
            yield return Shot(dir, "6_deck_start");
            yield return Stick(new Vector2(0.8f, 0f), 1.0f);
            yield return Shot(dir, "7_deck_right");
            yield return Stick(new Vector2(0f, 0.8f), 1.0f);
            yield return Shot(dir, "8_deck_away");
            // L2 + right stick: the camera looks round, the point stays
            state.leftTrigger = 1f;
            yield return Stick(new Vector2(1f, 0f), 0.8f);
            state.leftTrigger = 0f;
            Queue();
            yield return Shot(dir, "9_deck_looked");
            Debug.Log("[PadAim] shots → " + dir);
            InputSystem.RemoveDevice(pad);
        }

        static void Queue() => InputSystem.QueueStateEvent(pad, state);

        static IEnumerator Stick(Vector2 v, float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until)
            {
                state.rightStick = v;
                Queue();
                yield return null;
            }
            state.rightStick = Vector2.zero;
            Queue();
            yield return null;
        }

        static IEnumerator Press(GamepadButton b)
        {
            state = state.WithButton(b, true);
            Queue();
            yield return null;
            yield return null;
            state = state.WithButton(b, false);
            Queue();
            yield return null;
        }

        static IEnumerator Wait(float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        static IEnumerator Shot(string dir, string name)
        {
            yield return new WaitForEndOfFrame();
            var tex = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes(Path.Combine(dir, name + ".png"), tex.EncodeToPNG());
            Object.Destroy(tex);
            Debug.Log("[PadAim] " + name);
        }
    }
}
