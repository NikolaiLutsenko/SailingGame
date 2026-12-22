using System;
using System.Collections;
using System.Collections.Generic;
using SailingGame.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>A frame of the game for the check list's chat: the cropped picture with its marks, and where it was seen from.</summary>
    public sealed class Snapshot
    {
        public Texture2D image;
        public Vector3 position, rotation;
        public float fov;           // 0: no camera
        public RectInt crop;        // px of the frame, y down
        public Vector2Int frame;
    }

    /// <summary>
    /// Takes a frame for the check list's chat (MECHANICS.md M11.10, #298) and opens it over the game to circle things by
    /// hand and crop. The game waits under its own hold (GameTime), so an active pause stays as it was; the game's devices
    /// are off meanwhile, the editor itself lives on IMGUI events.
    /// </summary>
    public class SnapshotEditor : MonoBehaviour
    {
        /// <summary>From the click on "Знімок" until the editor closes: the check list hides, the game takes no input.</summary>
        public static bool Busy { get; private set; }

        const int MinCrop = 16;     // px: a smaller drag is a slip of the hand
        static readonly object Key = new object();
        static readonly Color32 Ink = new Color32(255, 40, 40, 255);

        readonly List<InputDevice> silenced = new List<InputDevice>();
        readonly List<List<Vector2>> strokes = new List<List<Vector2>>();   // px of the frame, y down
        Snapshot shot;
        Action<Snapshot> done;
        Color32[] clean;
        bool open, cropping, dirty;
        Vector2 cropFrom;
        RectInt cropBefore;
        GUIStyle button;

        void Awake() => GuiPainter.Add(this, () => open, DrawGui);

        void OnDisable()
        {
            Close(false);
            StopAllCoroutines();
            GiveBack();
            Busy = false;
        }

        /// <summary>Takes the frame and opens it; <paramref name="ready"/> gets the picture unless the user cancels.</summary>
        public void Take(Action<Snapshot> ready)
        {
            if (Busy) return;
            Busy = true;
            done = ready;
            GameTime.Hold(Key);
            foreach (var device in InputSystem.devices)
                if (device.enabled && (device is Pointer || device is Keyboard || device is Gamepad)) silenced.Add(device);
            foreach (var device in silenced) InputSystem.DisableDevice(device, keepSendingEvents: true);
            StartCoroutine(Grab());
        }

        IEnumerator Grab()
        {
            yield return null;   // a whole frame without the check list
            yield return new WaitForEndOfFrame();
            try
            {
                var raw = ScreenCapture.CaptureScreenshotAsTexture();
                clean = raw.GetPixels32();
                int w = raw.width, h = raw.height;
                Destroy(raw);
                for (int i = 0; i < clean.Length; i++) clean[i].a = 255;
                shot = new Snapshot { image = new Texture2D(w, h, TextureFormat.RGBA32, false), frame = new Vector2Int(w, h), crop = new RectInt(0, 0, w, h) };
                var cam = Camera.main;
                if (cam != null)
                {
                    shot.position = cam.transform.position;
                    shot.rotation = cam.transform.eulerAngles;
                    shot.fov = cam.fieldOfView;
                }
                Redraw();
                open = true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Snapshot] frame not taken: {e.Message}");
                Close(false);
            }
        }

        void Close(bool keep)
        {
            if (!Busy) return;
            StopAllCoroutines();
            var result = shot;
            var ready = done;
            if (result != null)
            {
                var full = result.image;
                result.image = keep ? Cropped(full, result.crop) : null;
                Destroy(full);
            }
            shot = null;
            done = null;
            clean = null;
            strokes.Clear();
            open = cropping = dirty = false;
            if (keep && result != null) ready?.Invoke(result);
            if (isActiveAndEnabled) StartCoroutine(Leave());
        }

        // The key that closed the editor may still wait in the devices' queue: given back at once, they would hand Esc to
        // the game, and its menu opened too (user 2026-12-22, #298)
        IEnumerator Leave()
        {
            yield return null;
            yield return null;
            GiveBack();
            yield return null;
            yield return null;
            Busy = false;
        }

        void GiveBack()
        {
            foreach (var device in silenced) if (device.added) InputSystem.EnableDevice(device);
            silenced.Clear();
            GameTime.Release(Key);
        }

        static Texture2D Cropped(Texture2D full, RectInt crop)
        {
            var part = new Texture2D(crop.width, crop.height, TextureFormat.RGBA32, false);
            part.SetPixels(full.GetPixels(crop.x, full.height - crop.yMax, crop.width, crop.height));
            part.Apply(false);
            return part;
        }

        // ------------------------------------------------------------------ ink

        void Redraw()
        {
            shot.image.SetPixels32(clean);
            foreach (var stroke in strokes)
                for (int i = 0; i < stroke.Count; i++) Line(stroke[Mathf.Max(i - 1, 0)], stroke[i]);
            dirty = true;
        }

        void Line(Vector2 from, Vector2 to)
        {
            var pixels = shot.image.GetRawTextureData<Color32>();
            int w = shot.frame.x, h = shot.frame.y;
            float r = Mathf.Max(2f, h / 1080f * 3f);
            int steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(from, to) / (r * 0.5f)));
            for (int s = 0; s <= steps; s++)
            {
                Vector2 c = Vector2.Lerp(from, to, s / (float)steps);
                c.y = h - 1 - c.y;   // texture rows go up
                int x1 = Mathf.Min(w - 1, Mathf.FloorToInt(c.x + r)), y1 = Mathf.Min(h - 1, Mathf.FloorToInt(c.y + r));
                for (int y = Mathf.Max(0, Mathf.CeilToInt(c.y - r)); y <= y1; y++)
                    for (int x = Mathf.Max(0, Mathf.CeilToInt(c.x - r)); x <= x1; x++)
                        if ((x - c.x) * (x - c.x) + (y - c.y) * (y - c.y) <= r * r) pixels[y * w + x] = Ink;
            }
            dirty = true;
        }

        void Undo()
        {
            if (strokes.Count == 0) return;
            strokes.RemoveAt(strokes.Count - 1);
            Redraw();
        }

        // ------------------------------------------------------------------ the window

        void DrawGui()
        {
            if (!open) return;
            GUI.depth = -190;   // over every window but the run's countdown (RunTimer)
            var e = Event.current;
            float k = Mathf.Max(Screen.height / 1080f, 0.75f), bar = 48f * k;
            button ??= new GUIStyle(GUI.skin.button);
            button.fontSize = Mathf.RoundToInt(15f * k);

            // The bar stands over the picture, not on it: nothing in the frame is out of reach
            float scale = Mathf.Min(Screen.width / (float)shot.frame.x, (Screen.height - bar) / shot.frame.y);
            var view = new Rect(0f, bar, shot.frame.x * scale, shot.frame.y * scale);
            view.x = (Screen.width - view.width) * 0.5f;

            Color keep = GUI.color;
            if (e.type == EventType.Repaint)
            {
                if (dirty) { shot.image.Apply(false); dirty = false; }
                GUI.color = new Color(0.05f, 0.06f, 0.08f, 1f);
                GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), HudIcons.White);
                GUI.color = Color.white;
                GUI.DrawTexture(view, shot.image, ScaleMode.StretchToFill, false);
                DrawCrop(view, scale);
                GUI.color = keep;
            }

            float x = 12f * k;
            bool Button(string label, float width, bool on = true, bool picked = false)
            {
                var r = new Rect(x, 6f * k, width * k, bar - 12f * k);
                x += r.width + 8f * k;
                Color back = GUI.backgroundColor;
                bool was = GUI.enabled;
                if (picked) GUI.backgroundColor = Color.cyan;
                GUI.enabled = was && on;
                bool hit = GUI.Button(r, label, button);
                GUI.enabled = was;
                GUI.backgroundColor = back;
                return hit;
            }
            bool whole = shot.crop.width == shot.frame.x && shot.crop.height == shot.frame.y;
            if (Button("Обвести", 110f, true, !cropping)) cropping = false;
            if (Button("Кадрувати", 110f, true, cropping)) cropping = true;
            x += 16f * k;
            if (Button("Скасувати штрих (Ctrl+Z)", 220f, strokes.Count > 0)) Undo();
            if (Button("Увесь кадр", 120f, !whole)) shot.crop = new RectInt(0, 0, shot.frame.x, shot.frame.y);
            x = Screen.width - 268f * k;
            if (Button("Готово", 110f)) { Close(true); return; }
            if (Button("Відміна (Esc)", 130f)) { Close(false); return; }

            // On the key's release: closed on the press, the devices would come back with Esc still down (see Leave)
            if (e.type == EventType.KeyUp && e.keyCode == KeyCode.Escape) { e.Use(); Close(false); return; }
            if (e.type == EventType.KeyDown && e.control && e.keyCode == KeyCode.Z) Undo();
            Drag(view, scale, e);
            if (e.isMouse || e.isKey || e.type == EventType.ScrollWheel) e.Use();   // nothing goes to the windows under it
        }

        void Drag(Rect view, float scale, Event e)
        {
            int id = GUIUtility.GetControlID(FocusType.Passive);
            Vector2 at = (e.mousePosition - view.position) / scale;
            at.x = Mathf.Clamp(at.x, 0f, shot.frame.x);
            at.y = Mathf.Clamp(at.y, 0f, shot.frame.y);
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown when e.button == 0 && view.Contains(e.mousePosition):
                    GUIUtility.hotControl = id;
                    if (cropping) { cropFrom = at; cropBefore = shot.crop; }
                    else { strokes.Add(new List<Vector2> { at }); Line(at, at); }
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == id:
                    if (cropping) shot.crop = Between(cropFrom, at);
                    else
                    {
                        var stroke = strokes[strokes.Count - 1];
                        Line(stroke[stroke.Count - 1], at);
                        stroke.Add(at);
                    }
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == id && e.button == 0:
                    GUIUtility.hotControl = 0;
                    if (cropping && (shot.crop.width < MinCrop || shot.crop.height < MinCrop)) shot.crop = cropBefore;
                    break;
            }
        }

        static RectInt Between(Vector2 a, Vector2 b)
        {
            var min = Vector2Int.RoundToInt(Vector2.Min(a, b));
            var max = Vector2Int.RoundToInt(Vector2.Max(a, b));
            return new RectInt(min, max - min);
        }

        void DrawCrop(Rect view, float scale)
        {
            var c = new Rect(view.x + shot.crop.x * scale, view.y + shot.crop.y * scale, shot.crop.width * scale, shot.crop.height * scale);
            GUI.color = new Color(0f, 0f, 0f, 0.65f);
            Box(view.xMin, view.yMin, view.xMax, c.yMin);
            Box(view.xMin, c.yMax, view.xMax, view.yMax);
            Box(view.xMin, c.yMin, c.xMin, c.yMax);
            Box(c.xMax, c.yMin, view.xMax, c.yMax);
            if (!cropping) return;
            GUI.color = Color.cyan;
            Box(c.xMin, c.yMin, c.xMax, c.yMin + 2f);
            Box(c.xMin, c.yMax - 2f, c.xMax, c.yMax);
            Box(c.xMin, c.yMin, c.xMin + 2f, c.yMax);
            Box(c.xMax - 2f, c.yMin, c.xMax, c.yMax);
        }

        static void Box(float x0, float y0, float x1, float y1)
        {
            if (x1 > x0 && y1 > y0) GUI.DrawTexture(Rect.MinMaxRect(x0, y0, x1, y1), HudIcons.White);
        }
    }
}
