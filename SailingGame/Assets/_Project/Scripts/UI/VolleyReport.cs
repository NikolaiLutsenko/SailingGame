using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Ship;
using SailingGame.UI.Toolkit;
using UnityEngine;
using UnityEngine.UIElements;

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
            public List<(UiIcon? icon, string text)> parts;   // made once: the broadside is over (#250)
            public VisualElement root;   // #293: its elements of UI Toolkit, laid out for font size textFont
            public readonly List<Image> icons = new List<Image>();
            public readonly List<Label> texts = new List<Label>();
            public int textFont;
        }

        readonly Dictionary<int, List<Tally>> open = new Dictionary<int, List<Tally>>();
        readonly Dictionary<int, string> shooters = new Dictionary<int, string>();
        readonly List<Popup> popups = new List<Popup>();
        readonly Dictionary<ShipDamage, float> topHeight = new Dictionary<ShipDamage, float>();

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
            HudRoot.Late(Tick);
        }

        void OnDisable()
        {
            ShipDamage.HitDone -= OnHitDone;
            CannonballSystem.VolleyLanded -= OnVolleyLanded;
            HudRoot.Unlate(Tick);
            foreach (var p in popups) p.root?.RemoveFromHierarchy();
            popups.Clear();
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
                for (int k = popups.Count - 1; k >= 0; k--)
                    if (popups[k].ship == t.ship) { popups[k].root?.RemoveFromHierarchy(); popups.RemoveAt(k); }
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

        static List<(UiIcon? icon, string text)> Parts(Tally t)
        {
            var parts = new List<(UiIcon? icon, string text)>();
            if (t.guns > 0) parts.Add((UiIcon.Gun, $"-{t.guns}"));
            if (t.crew > 0) parts.Add((UiIcon.Crew, $"-{t.crew}"));
            if (t.hp >= 0.5f) parts.Add((null, $"-{t.hp:F0} HP"));
            if (t.masts > 0) parts.Add((null, $"-{t.masts} {(t.masts == 1 ? "mast" : "masts")}"));
            if (parts.Count == 0) parts.Add((null, $"{t.hits} {(t.hits == 1 ? "hit" : "hits")}, no harm"));
            return parts;
        }

        /// <summary>#293: each report a few elements of UI Toolkit, laid out once (again if the screen's height changes)
        /// and moved with its ship every frame.</summary>
        void Tick()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("HUD.VolleyReport");
            if (popups.Count == 0) return;
            var cam = Camera.main;
            float lh = Screen.height * lineHeight;
            int font = Mathf.RoundToInt(lh * 0.75f);
            for (int i = popups.Count - 1; i >= 0; i--)
            {
                var p = popups[i];
                float age = Time.time - p.shown;
                if (p.ship == null || age > showTime) { p.root?.RemoveFromHierarchy(); popups.RemoveAt(i); continue; }
                // #293: only over the ship in focus (yours or the picked enemy; the user 2026-12-21: no texts over the others)
                if (!p.ship.InFocus) { p.root?.Show(false); continue; }
                if (p.root == null || p.textFont != font) { if (!Lay(p, lh, font)) continue; }
                Vector3 world = p.ship.transform.position + Vector3.up * (Top(p.ship) + 4f);
                Vector3 sp = cam != null ? cam.WorldToScreenPoint(world) : Vector3.back;
                p.root.Show(sp.z > 0f);
                if (sp.z <= 0f) continue;
                float alpha = Mathf.Clamp01(showTime - age);
                float rise = age * lh * 0.5f;
                // moved, not laid out anew: the holder goes to the point, its row stands back by half its own width
                p.root.Move(Mathf.Round(sp.x), Mathf.Round(Screen.height - sp.y - lh - rise));
                if (p.root.style.opacity.value != alpha) p.root.style.opacity = alpha;
            }
        }

        /// <summary>Lays a report out: [gun] -4   [man] -83   -120 HP   [-1 mast], on a dark backing — a row of
        /// elements, as wide as its texts.</summary>
        bool Lay(Popup p, float lh, int font)
        {
            var layer = HudRoot.Layer(HudLayer.Popups);
            if (layer == null) return false;
            p.root?.RemoveFromHierarchy();
            p.icons.Clear(); p.texts.Clear();
            p.textFont = font;
            p.root = Ui.Box(layer, null, "Volley report");
            p.root.style.left = 0f; p.root.style.top = 0f;
            var row = Ui.Row(p.root);
            row.style.left = 0f; row.style.top = 0f;
            row.style.alignItems = Align.Center;
            row.style.height = lh + 4f;
            row.style.paddingLeft = 6f; row.style.paddingRight = 2f;   // after the last text its own margin, as the backing was
            row.style.translate = new Translate(Length.Percent(-50f), -2f);
            row.Fill(UiTheme.Hud);
            bool ours = p.ship.GetComponent<PlayerShipInput>() != null;
            Color tint = ours ? new Color(1f, 0.55f, 0.45f) : new Color(1f, 0.95f, 0.75f);
            var parts = p.parts ??= Parts(p.t);
            foreach (var part in parts)
            {
                if (part.icon.HasValue)
                {
                    float w = lh * (part.icon == UiIcon.Gun ? 2f : 1f) * 0.9f;
                    var icon = Ui.Picture(row, null, ScaleMode.ScaleToFit);
                    HudIcons.SetVector(icon, part.icon.Value, silhouette: true);
                    icon.style.position = Position.Relative;
                    icon.style.width = w; icon.style.height = lh * 0.9f;
                    icon.style.marginRight = 4f;
                    icon.Tint(tint);
                    p.icons.Add(icon);
                }
                var l = Ui.Text(row, font, true, TextAnchor.MiddleLeft).InRow();
                l.style.paddingLeft = 0f; l.style.paddingRight = 0f; l.style.paddingTop = 0f; l.style.paddingBottom = 0f;
                l.style.marginRight = lh * 0.6f;
                l.Set(part.text, tint);
                l.Shadow(1f, Color.black);
                p.texts.Add(l);
            }
            return true;
        }
    }
}
