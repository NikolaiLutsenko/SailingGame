using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// What a broadside did, shown over the ship it hit once its last ball is done (hit or in the sea): guns dismounted
    /// and men killed as icons with a number, hull HP lost, masts brought down. Gone after a few seconds. Also one log
    /// line per broadside and ship hit (or "no hits"). Made by itself at start, nothing to put in a scene.
    /// </summary>
    public class VolleyReport : MonoBehaviour
    {
        [Tooltip("Seconds a report stays over the ship (fades out over the last second)")]
        public float showTime = 3f;
        [Tooltip("Height of a line, as a share of the screen height")]
        public float lineHeight = 0.026f;

        class Tally
        {
            public ShipDamage ship;
            public string shooter;
            public int hits, crew, guns, masts;
            public float hp;
        }

        class Popup
        {
            public ShipDamage ship;
            public Tally t;
            public float shown;
            public List<(Texture2D icon, GUIContent text)> parts;   // made once: the broadside is over (#250)
            public float[] textW;   // #250: each part's text width at font size textFont, measured once and not twice a frame
            public int textFont;
        }

        readonly Dictionary<int, List<Tally>> open = new Dictionary<int, List<Tally>>();
        readonly Dictionary<int, string> shooters = new Dictionary<int, string>();
        readonly List<Popup> popups = new List<Popup>();
        readonly Dictionary<ShipDamage, float> topHeight = new Dictionary<ShipDamage, float>();
        GUIStyle style;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<VolleyReport>() != null) return;
            var go = new GameObject("Volley Report");
            DontDestroyOnLoad(go);
            go.AddComponent<VolleyReport>();
        }

        void OnEnable()
        {
            ShipDamage.HitDone += OnHitDone;
            CannonballSystem.VolleyLanded += OnVolleyLanded;
        }

        void OnDisable()
        {
            ShipDamage.HitDone -= OnHitDone;
            CannonballSystem.VolleyLanded -= OnVolleyLanded;
        }

        void OnHitDone(ShipDamage ship, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts)
        {
            if (h.volley == 0) return;
            if (!open.TryGetValue(h.volley, out var list)) open[h.volley] = list = new List<Tally>();
            Tally t = null;
            foreach (var x in list) if (x.ship == ship) { t = x; break; }
            if (t == null)
            {
                t = new Tally { ship = ship, shooter = (h.owner as Component) != null ? ((Component)h.owner).name : "?" };
                list.Add(t);
            }
            t.hits++;
            t.crew += crew;
            t.hp += hp;
            t.guns += guns;
            t.masts += masts;
        }

        void OnVolleyLanded(int volley)
        {
            if (!open.TryGetValue(volley, out var list))
            {
                Debug.Log($"[Volley] #{volley}: no hits");
                return;
            }
            open.Remove(volley);
            foreach (var t in list)
            {
                if (t.ship == null) continue;
                Debug.Log($"[Volley] #{volley} {t.shooter} → {t.ship.name}: {t.hits} hits, -{t.guns} guns, -{t.crew} crew, " +
                          $"-{t.hp:F0} HP{(t.masts > 0 ? $", -{t.masts} masts" : "")} (now crew {t.ship.Crew}, HP {t.ship.HullHP:F0})");
                // One report per ship: a new broadside replaces the one still shown
                popups.RemoveAll(p => p.ship == t.ship);
                popups.Add(new Popup { ship = t.ship, t = t, shown = Time.time });
            }
        }

        /// <summary>Height of the ship's highest point above her origin, m (her masts; measured once).</summary>
        float Top(ShipDamage ship)
        {
            if (topHeight.TryGetValue(ship, out float h)) return h;
            float top = 10f;
            foreach (var r in ship.GetComponentsInChildren<Renderer>())
                if (!(r is ParticleSystemRenderer)) top = Mathf.Max(top, r.bounds.max.y - ship.transform.position.y);
            topHeight[ship] = top = Mathf.Min(top, 80f);
            return top;
        }

        static List<(Texture2D icon, GUIContent text)> Parts(Tally t)
        {
            var parts = new List<(Texture2D icon, GUIContent text)>();
            if (t.guns > 0) parts.Add((HudIcons.Gun, new GUIContent($"-{t.guns}")));
            if (t.crew > 0) parts.Add((HudIcons.Crew, new GUIContent($"-{t.crew}")));
            if (t.hp >= 0.5f) parts.Add((null, new GUIContent($"-{t.hp:F0} HP")));
            if (t.masts > 0) parts.Add((null, new GUIContent($"-{t.masts} {(t.masts == 1 ? "mast" : "masts")}")));
            if (parts.Count == 0) parts.Add((null, new GUIContent($"{t.hits} {(t.hits == 1 ? "hit" : "hits")}, no harm")));
            return parts;
        }

        void Awake() => SailingGame.Core.GuiPainter.Add(this, () => popups.Count > 0, DrawGui);

        void DrawGui()   // OnGUI, only while there is something to draw (#250)
        {
            using var hud = SailingGame.UI.HudBatch.Scope();
            using var guiPerf = SailingGame.Core.PerfTimer.Measure("GUI.VolleyReport");   // #250: IMGUI is drawn inside the render pipeline
            if (popups.Count == 0) return;
            if (Event.current.type != EventType.Repaint) return;   // #250: nothing here takes input
            var cam = Camera.main;
            if (cam == null) return;
            float lh = Screen.height * lineHeight;
            style ??= new GUIStyle(GUI.skin.label)
            {
                fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Overflow,
                padding = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0),
            };
            style.fontSize = Mathf.RoundToInt(lh * 0.75f);
            Color keep = GUI.color;
            for (int i = popups.Count - 1; i >= 0; i--)
            {
                var p = popups[i];
                float age = Time.time - p.shown;
                if (p.ship == null || age > showTime) { popups.RemoveAt(i); continue; }
                Vector3 world = p.ship.transform.position + Vector3.up * (Top(p.ship) + 4f);
                Vector3 sp = cam.WorldToScreenPoint(world);
                if (sp.z <= 0f) continue;
                float alpha = Mathf.Clamp01(showTime - age);
                float rise = age * lh * 0.5f;
                bool ours = p.ship.GetComponent<PlayerShipInput>() != null;
                Color tint = ours ? new Color(1f, 0.55f, 0.45f) : new Color(1f, 0.95f, 0.75f);

                // Lay out: [gun] -4   [man] -83   -120 HP   [-1 mast]
                var parts = p.parts ??= Parts(p.t);
                if (p.textW == null || p.textFont != style.fontSize)
                {
                    p.textW ??= new float[parts.Count];
                    p.textFont = style.fontSize;
                    for (int k = 0; k < parts.Count; k++) p.textW[k] = style.CalcSize(parts[k].text).x;
                }
                float width = 0f;
                for (int k = 0; k < parts.Count; k++)
                {
                    var part = parts[k];
                    if (part.icon != null) width += lh * part.icon.width / (float)part.icon.height * 0.9f + 4f;
                    width += p.textW[k] + lh * 0.6f;
                }
                float x = sp.x - width * 0.5f, y = Screen.height - sp.y - lh - rise;
                // Backing
                GUI.color = new Color(0f, 0f, 0f, 0.45f * alpha);
                SailingGame.UI.HudBatch.Texture(new Rect(x - 6f, y - 2f, width + 8f, lh + 4f), HudIcons.White);
                for (int k = 0; k < parts.Count; k++)
                {
                    var part = parts[k];
                    if (part.icon != null)
                    {
                        float w = lh * part.icon.width / (float)part.icon.height * 0.9f;
                        GUI.color = new Color(tint.r, tint.g, tint.b, alpha);
                        HudBatch.Fit(new Rect(x, y + lh * 0.05f, w, lh * 0.9f), part.icon);
                        x += w + 4f;
                    }
                    float tw = p.textW[k];
                    GUI.color = new Color(0f, 0f, 0f, alpha);
                    SailingGame.UI.HudBatch.Label(new Rect(x + 1f, y + 1f, tw + 4f, lh), part.text, style);
                    GUI.color = new Color(tint.r, tint.g, tint.b, alpha);
                    SailingGame.UI.HudBatch.Label(new Rect(x, y, tw + 4f, lh), part.text, style);
                    x += tw + lh * 0.6f;
                }
            }
            GUI.color = keep;
        }
    }
}
