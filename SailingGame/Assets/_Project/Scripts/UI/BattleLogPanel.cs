using System.Collections.Generic;
using SailingGame.AI;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The battle log, a fixed-size window in the lower-right corner. The whole battle is kept and scrolls (wheel or the
    /// bar), newest on top. Two tabs:
    /// - SHORT: every broadside — who fired, the shot (icon), side and guns; once its last ball is done what it did:
    ///   guns dismounted, men killed, holes below the waterline (icons), hull HP, masts; or a miss.
    /// - FULL: the same broadsides with the distance, where the balls struck (hull / below water / sails / spars / deck)
    ///   and, for the AI's, how many hits its model expected; and between them the AI's mind: its character for the
    ///   battle, what it knows from earlier battles, every decision and what it tried, how its accuracy model moved,
    ///   and every move scored (good / bad over the next 20 s, both ships).
    /// 40% see-through; solid while the mouse is over it (a click there does not fire the guns). Cleared when a battle
    /// begins. Made by itself at start.
    /// </summary>
    public class BattleLogPanel : MonoBehaviour
    {
        [Tooltip("Window size at 1080 p, pixels (scaled with the screen height)")]
        public Vector2 size = new Vector2(500f, 300f);
        [Tooltip("Opacity while the mouse is not over it (0.6 = 40% see-through)")]
        [Range(0f, 1f)] public float idleOpacity = 0.6f;
        [Tooltip("Entries kept (the oldest go past this)")]
        public int maxEntries = 2000;

        class Volley
        {
            public int id;
            public float t, dist, expected = -1f;
            public string shooter;
            public bool player;
            public AmmoKind ammo;
            public Broadside side;
            public int guns;
            public bool landed;
            public int hits, crew, gunsLost, masts, hull, below, sails, spars, deck;
            public float hp;
        }

        class Entry
        {
            public float t;
            public Volley volley;   // a broadside, or
            public string text;     // a line about the AI's mind / a move
            public Color color;
        }

        static Rect panel;
        readonly List<Entry> entries = new List<Entry>();
        readonly Dictionary<int, Volley> byVolley = new Dictionary<int, Volley>();
        float battleStart;
        bool full;
        Vector2 scroll;
        GUIStyle text, title, small, wrap, tab;

        static readonly Color Blue = new Color(0.65f, 0.85f, 1f), Red = new Color(1f, 0.6f, 0.5f), Dmg = new Color(1f, 0.92f, 0.7f),
                              Mind = new Color(0.85f, 0.8f, 1f), Good = new Color(0.55f, 1f, 0.55f), Bad = new Color(1f, 0.5f, 0.45f),
                              Dim = new Color(1f, 1f, 1f, 0.55f);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<BattleLogPanel>() != null) return;
            var go = new GameObject("Battle Log Panel");
            DontDestroyOnLoad(go);
            go.AddComponent<BattleLogPanel>();
        }

        /// <summary>True when the mouse (Input System position: origin at the bottom left) is over the panel.</summary>
        public static bool Blocks(Vector2 mouseScreen)
        {
            var gui = new Vector2(mouseScreen.x, Screen.height - mouseScreen.y);
            return panel.width > 0f && panel.Contains(gui);
        }

        void OnEnable()
        {
            ShipCannons.VolleyFired += OnFired;
            ShipDamage.HitDone += OnHit;
            CannonballSystem.VolleyLanded += OnLanded;
            BattleManager.Began += OnBegan;
            BattleRecorder.MoveScored += OnMove;
            Application.logMessageReceived += OnLog;
            battleStart = Time.time;
        }

        void OnDisable()
        {
            ShipCannons.VolleyFired -= OnFired;
            ShipDamage.HitDone -= OnHit;
            CannonballSystem.VolleyLanded -= OnLanded;
            BattleManager.Began -= OnBegan;
            BattleRecorder.MoveScored -= OnMove;
            Application.logMessageReceived -= OnLog;
            panel = default;
        }

        void OnBegan(BattleManager.BattleMode mode)
        {
            entries.Clear();
            byVolley.Clear();
            scroll = Vector2.zero;
            battleStart = Time.time;
        }

        void Add(Entry e)
        {
            entries.Insert(0, e);
            while (entries.Count > Mathf.Max(maxEntries, 10))
            {
                var old = entries[entries.Count - 1];
                if (old.volley != null) byVolley.Remove(old.volley.id);
                entries.RemoveAt(entries.Count - 1);
            }
        }

        // ------------------------------------------------------------------ broadsides

        void OnFired(ShipCannons who, Broadside side, int volley, int guns, AmmoType ammo)
        {
            if (volley == 0) return;
            var team = who.GetComponent<ShipTeam>();
            var v = new Volley
            {
                id = volley, t = Time.time - battleStart, shooter = who.name, player = who.GetComponent<PlayerShipInput>() != null,
                ammo = ammo != null ? ammo.kind : AmmoKind.Round, side = side, guns = guns, dist = NearestFoe(team, who.transform.position),
            };
            byVolley[volley] = v;
            Add(new Entry { t = v.t, volley = v });
        }

        static float NearestFoe(ShipTeam team, Vector3 from)
        {
            float best = -1f;
            foreach (var s in ShipTeam.All)
            {
                if (s == null || team == null || s.team == team.team || !s.isActiveAndEnabled) continue;
                float d = Vector3.Distance(s.transform.position, from);
                if (best < 0f || d < best) best = d;
            }
            return best;
        }

        void OnHit(ShipDamage ship, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts)
        {
            if (h.volley == 0 || !byVolley.TryGetValue(h.volley, out var v)) return;
            v.hits++;
            v.crew += crew;
            v.hp += hp;
            v.gunsLost += guns;
            v.masts += masts;
            switch (h.part)
            {
                case HitPart.Hull:
                    v.hull++;
                    // Below the waterline, from a shot that holes her (round, chain; not grape): water comes in
                    var hull = ship.GetComponent<ShipHull>();
                    if (hull != null && (h.ammo == null || h.ammo.holeScale > 0f) &&
                        ship.transform.InverseTransformPoint(h.point).y < hull.waterlineY) v.below++;
                    break;
                case HitPart.Sail: v.sails++; break;
                case HitPart.Deck: v.deck++; break;
                default: v.spars++; break;
            }
        }

        void OnLanded(int volley)
        {
            if (byVolley.TryGetValue(volley, out var v)) v.landed = true;
        }

        void LateUpdate()
        {
            // The AI's expectation for its broadside (its own handler may come after ours)
            for (int i = 0; i < entries.Count && i < 20; i++)
            {
                var v = entries[i].volley;
                if (v != null && !v.player && v.expected < 0f && ShipAI.ExpectedByVolley.TryGetValue(v.id, out float e)) v.expected = e;
            }
        }

        // ------------------------------------------------------------------ the AI's mind and the moves

        void OnMove(ShipTeam ship, bool player, string move, float dist, float score, string verdict)
        {
            string who = player ? "You" : ship != null ? ship.name : "?";
            Color c = verdict == "good" ? Good : verdict == "bad" ? Bad : Dim;
            Add(new Entry
            {
                t = Time.time - battleStart, color = c,
                text = $"{who}: {move} ({dist:F0} m) → {score * 100f:+0.0;-0.0}% {verdict.ToUpperInvariant()}",
            });
        }

        void OnLog(string message, string stack, LogType type)
        {
            if (!message.StartsWith("[AI] ")) return;
            int colon = message.IndexOf(": ", 5, System.StringComparison.Ordinal);
            if (colon < 0) return;
            string who = message.Substring(5, colon - 5), what = message.Substring(colon + 2);
            // Its mind, not its steering: character, knowledge, decisions (not every heading or sail), accuracy, shot worth
            bool mind = what.StartsWith("character") || what.StartsWith("knowledge") || what.StartsWith("accuracy") ||
                        what.StartsWith("shot worth") || what.StartsWith("load ") || what.StartsWith("target") ||
                        what.StartsWith("volley") || what.StartsWith("gunnery summary") || IsModeChange(what) ||
                        (what.StartsWith("decision") && !what.StartsWith("decision — heading") && !what.StartsWith("decision — sail"));
            if (!mind) return;
            Add(new Entry { t = Time.time - battleStart, color = Mind, text = $"{who}: {what}" });
        }

        /// <summary>"Approach → Broadside (…)": the AI changed what it is doing.</summary>
        static bool IsModeChange(string what)
        {
            int sp = what.IndexOf(' ');
            if (sp <= 0 || !what.Substring(sp).StartsWith(" → ")) return false;
            return System.Enum.TryParse<ShipAI.Mode>(what.Substring(0, sp), out _);
        }

        // ------------------------------------------------------------------ drawing

        void OnGUI()
        {
            float k = Screen.height / 1080f;
            float lh = Mathf.Round(20f * Mathf.Max(k, 0.75f));
            text ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip, padding = new RectOffset(0, 0, 0, 0) };
            title ??= new GUIStyle(text) { fontStyle = FontStyle.Bold };
            small ??= new GUIStyle(text);
            wrap ??= new GUIStyle(text) { wordWrap = true, alignment = TextAnchor.UpperLeft };
            tab ??= new GUIStyle(GUI.skin.button) { padding = new RectOffset(4, 4, 1, 1) };
            text.fontSize = title.fontSize = tab.fontSize = Mathf.RoundToInt(lh * 0.62f);
            small.fontSize = wrap.fontSize = Mathf.RoundToInt(lh * 0.56f);

            float w = size.x * k, h = size.y * k, margin = 12f * k;
            panel = new Rect(Screen.width - w - margin, Screen.height - h - margin, w, h);
            bool hover = panel.Contains(Event.current.mousePosition);
            float a = hover ? 1f : idleOpacity;
            Color keep = GUI.color;

            GUI.color = new Color(0.05f, 0.06f, 0.08f, 0.8f * a);
            GUI.DrawTexture(panel, HudIcons.White);

            // Header: title and the two tabs
            GUI.color = new Color(1f, 1f, 1f, a);
            GUI.Label(new Rect(panel.x + 8f, panel.y + 4f, w * 0.4f, lh), "BATTLE LOG", title);
            float tw = 64f * Mathf.Max(k, 0.75f);
            var rFull = new Rect(panel.xMax - 8f - tw, panel.y + 4f, tw, lh);
            var rShort = new Rect(rFull.x - 4f - tw, rFull.y, tw, lh);
            GUI.color = new Color(1f, 1f, 1f, (full ? 0.6f : 1f) * a);
            if (GUI.Button(rShort, full ? "Short" : "[Short]", tab)) { full = false; scroll = Vector2.zero; }
            GUI.color = new Color(1f, 1f, 1f, (full ? 1f : 0.6f) * a);
            if (GUI.Button(rFull, full ? "[Full]" : "Full", tab)) { full = true; scroll = Vector2.zero; }

            // The rows: heights first (the scroll view needs the whole height)
            var view = new Rect(panel.x + 4f, panel.y + 8f + lh, w - 8f, h - 12f - lh);
            float inner = view.width - 18f;
            float total = 0f;
            foreach (var e in entries) total += RowHeight(e, lh, inner);
            GUI.color = new Color(1f, 1f, 1f, a);
            scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, inner, Mathf.Max(total, view.height - 2f)));
            float y = 0f;
            foreach (var e in entries)
            {
                float rh = RowHeight(e, lh, inner);
                if (y + rh >= scroll.y && y <= scroll.y + view.height) DrawRow(e, 4f, y, inner, lh, a);
                y += rh;
            }
            GUI.EndScrollView();
            GUI.color = keep;
        }

        float RowHeight(Entry e, float lh, float width)
        {
            if (e.volley != null) return full ? lh * 1.85f : lh;
            if (!full) return 0f;
            return Mathf.Max(lh, wrap.CalcHeight(new GUIContent(e.text), width - lh * 1.6f) + 3f);
        }

        void DrawRow(Entry e, float x, float y, float width, float lh, float a)
        {
            if (e.volley == null)
            {
                if (!full) return;
                float x0 = x;
                Label(ref x0, y, lh, $"{e.t:0}s", A(Dim, a), small, lh * 1.6f);
                GUI.color = A(e.color, a);
                GUI.Label(new Rect(x + lh * 1.6f, y + 2f, width - lh * 1.6f, wrap.CalcHeight(new GUIContent(e.text), width - lh * 1.6f) + 2f), e.text, wrap);
                return;
            }

            var v = e.volley;
            Color who = v.player ? Blue : Red;
            Label(ref x, y, lh, $"{v.t:0}s", A(Dim, a), text, lh * 1.6f);
            Label(ref x, y, lh, v.player ? "You" : v.shooter, A(who, a), title, lh * 3.6f);
            Icon(ref x, y, lh, AmmoIcon(v.ammo), new Color(1f, 1f, 1f, a));
            Label(ref x, y, lh, $"{(v.side == Broadside.Port ? "P" : "S")}{v.guns}", A(Dim, a), text, lh * 1.5f);
            if (!v.landed) Label(ref x, y, lh, "…", A(Dim, a), text, lh);
            else if (v.hits == 0) Label(ref x, y, lh, "miss", A(Dim, a), text, lh * 2f);
            else
            {
                Color d = A(Dmg, a);
                if (v.gunsLost > 0) { Icon(ref x, y, lh, HudIcons.Gun, d); Label(ref x, y, lh, $"-{v.gunsLost}", d, text, 0f); }
                if (v.crew > 0) { Icon(ref x, y, lh, HudIcons.Crew, d); Label(ref x, y, lh, $"-{v.crew}", d, text, 0f); }
                if (v.below > 0) { Icon(ref x, y, lh, HudIcons.Leak, new Color(1f, 1f, 1f, a)); Label(ref x, y, lh, $"{v.below}", d, text, 0f); }
                if (v.hp >= 0.5f) Label(ref x, y, lh, $"-{v.hp:F0} HP", d, text, 0f);
                if (v.masts > 0) Label(ref x, y, lh, $"-{v.masts} mast", d, text, 0f);
            }
            if (!full) return;

            // Second line: distance, where the balls went, what the AI expected
            float x2 = lh * 1.6f + 4f, y2 = y + lh * 0.9f;
            var sb = new System.Text.StringBuilder();
            if (v.dist > 0f) sb.Append($"{v.dist:F0} m");
            if (v.landed)
            {
                sb.Append($" · {v.hits} hits");
                if (v.hits > 0)
                {
                    sb.Append($": hull {v.hull}");
                    if (v.below > 0) sb.Append($" ({v.below} below water)");
                    if (v.sails > 0) sb.Append($", sails {v.sails}");
                    if (v.spars > 0) sb.Append($", spars {v.spars}");
                    if (v.deck > 0) sb.Append($", deck {v.deck}");
                }
            }
            if (v.expected >= 0f) sb.Append($" · AI expected {v.expected:F1}");
            GUI.color = A(Dim, a);
            GUI.Label(new Rect(x2, y2, width - x2, lh * 0.9f), sb.ToString(), small);
        }

        static Color A(Color c, float a) => new Color(c.r, c.g, c.b, c.a * a);

        static Texture2D AmmoIcon(AmmoKind k) => k switch
        {
            AmmoKind.Chain => HudIcons.ChainShot,
            AmmoKind.Grape => HudIcons.Grapeshot,
            _ => HudIcons.RoundShot,
        };

        static void Icon(ref float x, float y, float lh, Texture2D icon, Color c)
        {
            float hgt = lh * 0.8f, w = hgt * icon.width / (float)icon.height;
            GUI.color = c;
            GUI.DrawTexture(new Rect(x, y + (lh - hgt) * 0.5f, w, hgt), icon, ScaleMode.ScaleToFit);
            x += w + 3f;
        }

        /// <summary>A label; the next one starts after it (or after minWidth, for columns).</summary>
        static void Label(ref float x, float y, float lh, string s, Color c, GUIStyle style, float minWidth)
        {
            float w = style.CalcSize(new GUIContent(s)).x + 2f;
            GUI.color = c;
            GUI.Label(new Rect(x, y, w, lh), s, style);
            x += Mathf.Max(w + lh * 0.3f, minWidth);
        }
    }
}
