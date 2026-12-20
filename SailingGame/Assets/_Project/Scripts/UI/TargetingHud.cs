using SailingGame.Combat;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// What the picking shows, all in grey.
    /// While the right button is held: a solid ring round the cursor fills clockwise from the top (it empties when the
    /// hold will drop the pick), and a frame grows out of the enemy's hull (mostly upwards), brightening, a little
    /// past her size. When the pick takes, the frame snaps in to her size — locked. Dropping the pick: her frame
    /// shrinks back into her hull and fades.
    /// </summary>
    [RequireComponent(typeof(TargetSelector))]
    public class TargetingHud : MonoBehaviour
    {
        public Color color = new Color(0.82f, 0.82f, 0.82f, 0.9f);

        [Header("Cursor ring")]
        [Tooltip("Radius, px")]
        public float ringRadius = 14f;
        [Tooltip("Line thickness, px")]
        public float ringWidth = 2.5f;
        [Tooltip("The unfilled part of the ring, as part of the colour's opacity")]
        [Range(0f, 1f)] public float ringTrack = 0.2f;

        [Header("Frame")]
        [Tooltip("The frame stands this far outside the enemy's box, px")]
        public float framePad = 10f;
        [Tooltip("Growing, the frame overshoots its size by this much (1.08 = 8%) before it snaps in")]
        public float overshoot = 1.08f;
        [Tooltip("Seconds the snap-in takes once the pick takes")]
        public float snapTime = 0.15f;
        [Tooltip("The frame grows out of this point of the enemy's box, up from its bottom (0..1): the lower third " +
                 "is the hull, so it opens mostly upwards")]
        [Range(0f, 1f)] public float growFrom = 0.2f;
        [Tooltip("Opacity of the frame as it starts to grow")]
        [Range(0f, 1f)] public float startAlpha = 0.15f;

        const int RingSegments = 64;

        TargetSelector selector;
        ShipTeam locked;
        float sinceLock = 99f;

        void Awake()
        {
            selector = GetComponent<TargetSelector>();
            // the AI ships are copies of the player's and carry this too: nothing to show, an OnGUI each (#250)
            if (GetComponent<PlayerShipInput>() == null) enabled = false;
        }

        void Update()
        {
            var current = selector.Current;
            if (current != locked)
            {
                locked = current;
                sinceLock = 0f;
            }
            sinceLock += Time.unscaledDeltaTime;
        }

        void OnGUI()
        {
            using var hud = SailingGame.UI.HudBatch.Scope();
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.TargetingHud");   // #250: IMGUI is drawn inside the render pipeline
            if (Event.current.type != EventType.Repaint) return;
            var cam = Camera.main;
            if (cam == null) return;

            float p = selector.HoldProgress;
            bool holding = p >= 0f && selector.HoldAction != TargetAction.None;
            bool dropping = holding && selector.HoldAction == TargetAction.Release;

            // The picked enemy's frame: snapping in just after the pick; while a hold drops her, the hold frame
            // takes its place
            if (locked != null && !dropping && selector.TryGetScreenRect(locked, cam, out Rect box))
            {
                float snap = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(sinceLock / Mathf.Max(snapTime, 0.01f)));
                Frame(box, Mathf.Lerp(overshoot, 1f, snap), 1f);
            }
            if (!holding) return;

            CursorRing(selector.HoldCursor, dropping ? 1f - p : p);
            if (selector.HoldShip != null && selector.TryGetScreenRect(selector.HoldShip, cam, out Rect r))
            {
                if (dropping) Frame(r, Mathf.Lerp(1f, 0.05f, p * p), 1f - p);
                else
                {
                    float grow = 1f - (1f - p) * (1f - p) * (1f - p);   // fast out of the centre, slowing towards her size
                    Frame(r, Mathf.Lerp(0.05f, overshoot, grow), Mathf.Lerp(startAlpha, 1f, p));
                }
            }
        }

        /// <summary>A solid ring at a screen point (pixels from the bottom-left), filled clockwise from the top.</summary>
        void CursorRing(Vector2 at, float fill)
        {
            var tex = Texture2D.whiteTexture;
            var old = GUI.color;
            float y = Screen.height - at.y;
            int on = Mathf.RoundToInt(Mathf.Clamp01(fill) * RingSegments);
            Color track = new Color(color.r, color.g, color.b, color.a * ringTrack);
            for (int i = 0; i < RingSegments; i++)
            {
                // Clockwise on the screen from 12 o'clock (GUI y grows downwards)
                float a = i / (float)RingSegments * Mathf.PI * 2f - Mathf.PI * 0.5f;
                GUI.color = i < on ? color : track;
                SailingGame.UI.HudBatch.Texture(new Rect(at.x + Mathf.Cos(a) * ringRadius - ringWidth * 0.5f,
                                         y + Mathf.Sin(a) * ringRadius - ringWidth * 0.5f, ringWidth, ringWidth), tex);
            }
            GUI.color = old;
        }

        /// <summary>
        /// Corner brackets round a ship's screen box, scaled about her hull (<see cref="growFrom"/> of the box's
        /// height up from its bottom), so the frame opens mostly upwards from the hull to the masts.
        /// </summary>
        void Frame(Rect box, float scale, float alpha)
        {
            if (alpha <= 0.01f) return;
            // GUI space: y grows downwards
            float left = box.xMin - framePad, right = box.xMax + framePad;
            float top = Screen.height - box.yMax - framePad, bottom = Screen.height - box.yMin + framePad;
            float px = (left + right) * 0.5f, py = Mathf.Lerp(bottom, top, growFrom);
            Rect r = Rect.MinMaxRect(px + (left - px) * scale, py + (top - py) * scale,
                                     px + (right - px) * scale, py + (bottom - py) * scale);
            float arm = Mathf.Clamp(Mathf.Min(r.width, r.height) * 0.18f, 4f, 26f), w = 2f;
            var tex = Texture2D.whiteTexture;
            var old = GUI.color;
            GUI.color = new Color(color.r, color.g, color.b, color.a * Mathf.Clamp01(alpha));
            SailingGame.UI.HudBatch.Texture(new Rect(r.xMin, r.yMin, arm, w), tex); SailingGame.UI.HudBatch.Texture(new Rect(r.xMin, r.yMin, w, arm), tex);
            SailingGame.UI.HudBatch.Texture(new Rect(r.xMax - arm, r.yMin, arm, w), tex); SailingGame.UI.HudBatch.Texture(new Rect(r.xMax - w, r.yMin, w, arm), tex);
            SailingGame.UI.HudBatch.Texture(new Rect(r.xMin, r.yMax - w, arm, w), tex); SailingGame.UI.HudBatch.Texture(new Rect(r.xMin, r.yMax - arm, w, arm), tex);
            SailingGame.UI.HudBatch.Texture(new Rect(r.xMax - arm, r.yMax - w, arm, w), tex); SailingGame.UI.HudBatch.Texture(new Rect(r.xMax - w, r.yMax - arm, w, arm), tex);
            GUI.color = old;
        }
    }
}
