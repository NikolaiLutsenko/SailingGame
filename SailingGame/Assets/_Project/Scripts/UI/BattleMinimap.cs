using System.Collections.Generic;
using SailingGame.CameraControl;
using SailingGame.Ship;
using SailingGame.UI.Toolkit;
using SailingGame.World;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace SailingGame.UI
{
    /// <summary>
    /// The battle's minimap in the top right corner (MECHANICS.md M10.5, the user's request 2026-12-09): the map round
    /// your ship, north up — islands, shallows and depths as in the pre-battle window (World/MapMinimap) — with your ship
    /// (gold) and every other ship (enemies red, friends blue, out of the fight grey) as arrows along their bows. A ship
    /// beyond the edge sits on the edge, pale, pointing the way she goes. A faint ring is the guns' reach (400 m). In free
    /// flight the map follows the camera and shows where it is and looks. Wheel over the map: zoom (750 m … the whole
    /// map); M: hide / show. Created on its own in every scene, like the menu.
    /// </summary>
    public class BattleMinimap : MonoBehaviour
    {
        public static BattleMinimap Instance { get; private set; }

        [Tooltip("Side of the map on a 1080-line screen at the minimap size setting of 100%, px (grows with taller screens; #190: was 260)")]
        public float size = 208f;
        [Tooltip("Margin from the screen's corner, px")]
        public float margin = 12f;
        [Tooltip("Half the side of the map's view at start, m")]
        public float startRadius = 2500f;
        [Tooltip("The wheel zooms within these, m (half the side)")]
        public Vector2 radiusRange = new Vector2(750f, 5800f);
        [Tooltip("Guns' reach drawn round your ship, m (MECHANICS.md M9: the ball flies ~400 m)")]
        public float gunRange = 400f;

        static readonly Color PlayerColor = new Color(1f, 0.83f, 0.3f);
        static readonly Color EnemyColor = new Color(0.95f, 0.25f, 0.2f);
        static readonly Color FriendColor = new Color(0.35f, 0.65f, 1f);
        static readonly Color GoneColor = new Color(0.6f, 0.6f, 0.6f);
        static readonly Color DeepSea = new Color32(12, 60, 106, 255);

        bool hidden;
        float radius, radiusGoal;
        Texture2D arrow, ring, cone, white;
        HudShape shape;
        const float Pace = 30f;
        float nextDraw;
        Rect drawnRect;
        Label north, scale;

        /// <summary>The map's rectangle on the screen (GUI coordinates, y down); empty when hidden.</summary>
        public static Rect ScreenRect { get; private set; }

        /// <summary>Width taken from the top right corner by the map (and its margins), px: others place their HUD left of it.</summary>
        public static float ReservedWidth => ScreenRect.width > 0f ? ScreenRect.width + 2f * (Instance != null ? Instance.margin : 12f) : 0f;

        /// <summary>The bottom of the map and its frame (GUI y), px; 0 when hidden.</summary>
        public static float Bottom => ScreenRect.height > 0f ? ScreenRect.yMax + 3f : 0f;

        /// <summary>The cursor is over the map (mouse coordinates, y up): the wheel zooms it, a click doesn't fire.</summary>
        public static bool Blocks(Vector2 mouseScreen)
        {
            var r = ScreenRect;
            if (r.width <= 0f) return false;
            return r.Contains(new Vector2(mouseScreen.x, Screen.height - mouseScreen.y));
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (FindAnyObjectByType<BattleMinimap>() != null) return;
            var go = new GameObject("Battle Minimap");
            DontDestroyOnLoad(go);
            go.AddComponent<BattleMinimap>();
        }

        void OnEnable()
        {
            Instance = this;
            radius = radiusGoal = startRadius;
            HudRoot.Late(Tick);
        }

        void OnDisable()
        {
            if (Instance == this) Instance = null;
            ScreenRect = Rect.zero;
            HudRoot.Unlate(Tick);
            if (shape != null) { shape.Show(false); north.Show(false); scale.Show(false); }
        }

        void OnDestroy()
        {
            foreach (var t in new[] { arrow, ring, cone }) if (t != null) Destroy(t);   // (white is Unity's own)
        }

        // Shown under the settings opened from the battle's menu (#190, the user): its size slider is seen at work
        bool WindowOver => ShipSelectWindow.IsOpen || StatsWindow.IsOpen || (GameMenu.IsOpen && !SettingsWindow.IsOpen);

        void Update()
        {
            var kb = Keyboard.current;
            bool toggle = (kb != null && kb.mKey.wasPressedThisFrame) || (SailingGame.Core.PadInput.CreateTapped && !PadNav.Active);   // the pad's Create (#155)
            if (toggle && !WeatherOverlay.Typing && !ShipSelectWindow.IsOpen) hidden = !hidden;

            float s = Mathf.Round(size * Mathf.Max(1f, Screen.height / 1080f) * SailingGame.Core.GameSettings.MinimapScale);   // Settings → Game → minimap size (#190)
            ScreenRect = hidden || WindowOver ? Rect.zero : new Rect(Screen.width - margin - s, margin, s, s);

            var mouse = Mouse.current;
            if (mouse != null && Blocks(mouse.position.ReadValue()))
            {
                float sv = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(sv) > 0.01f) radiusGoal = Mathf.Clamp(radiusGoal * Mathf.Exp(-Mathf.Sign(sv) * 0.2f), radiusRange.x, Wide(IslandMap.Instance) ? WideRadius : radiusRange.y);
            }
            // zoomed out no further than the whole map in the window (2026-12-11, the user)
            var im = IslandMap.Instance;
            if (Wide(im)) radiusGoal = Mathf.Min(radiusGoal, WideRadius);
            else if (im != null && im.Map != null) radiusGoal = Mathf.Min(radiusGoal, Mathf.Max(radiusRange.x, im.Map.size * 0.5f));
            radius = Mathf.Lerp(radius, radiusGoal, 1f - Mathf.Exp(-Time.unscaledDeltaTime * 12f));
        }

        /// <summary>In the career the world past the window is shown too, coarse (#347): the window moves on and the view does not.</summary>
        static bool Wide(IslandMap map) => map != null && map.Map != null && map.Map.world && FarIslands.Chart != null;
        const float WideRadius = 3500f;   // m: so far the window nearly always reaches; past it the shoals are a guess, not to sail by (the user, 2026-12-27)

        Transform shoalsFor;
        bool shoalsDeep;
        SailingGame.MapGen.MapData beyondFor;
        Color beyondIce;

        /// <summary>The sea past an island map's edge: the median colour of the map texture's edge pixels (mostly deep
        /// water; a shoal or an island near the edge does not shift it), <see cref="DeepSea"/> if it cannot be read.</summary>
        static Color EdgeSea(Texture picture)
        {
            var t = picture as Texture2D;
            if (t == null || !t.isReadable) return DeepSea;
            int w = t.width, hh = t.height, step = Mathf.Max(1, w / 256);
            var rs = new List<float>(); var gs = new List<float>(); var bs = new List<float>();
            void Add(Color c) { rs.Add(c.r); gs.Add(c.g); bs.Add(c.b); }
            for (int x = 0; x < w; x += step) { Add(t.GetPixel(x, 0)); Add(t.GetPixel(x, hh - 1)); }
            for (int y = 0; y < hh; y += step) { Add(t.GetPixel(0, y)); Add(t.GetPixel(w - 1, y)); }
            rs.Sort(); gs.Sort(); bs.Sort();
            int m = rs.Count / 2;
            return new Color(rs[m], gs[m], bs[m], 1f);
        }

        /// <summary>#293: the map as a mesh of UI Toolkit (HudShape), made anew 30 times a second while shown (the ships move),
        /// north and the scale as texts of its own.</summary>
        void Tick()
        {
            using var perf = SailingGame.Core.PerfTimer.Measure("HUD.BattleMinimap");
            var r = ScreenRect;
            if (shape == null)
            {
                if (r.width <= 0f) return;
                var layer = HudRoot.Layer(HudLayer.Minimap);
                if (layer == null) return;
                shape = new HudShape(layer, "Minimap");
                north = Ui.Text(layer, 14, true, TextAnchor.MiddleCenter);
                scale = Ui.Text(layer, 12, false, TextAnchor.MiddleLeft);
                foreach (var l in new[] { north, scale }) { l.style.paddingLeft = 0f; l.style.paddingRight = 0f; l.style.paddingTop = 0f; l.style.paddingBottom = 0f; l.Shadow(1f, new Color(0f, 0f, 0f, 0.8f)); }
            }
            bool shown = r.width > 0f;
            shape.Show(shown); north.Show(shown); scale.Show(shown);
            if (!shown) return;
            // #293: the map drawn anew Pace times a second (at once when it moves or grows), not every frame
            if (Time.unscaledTime < nextDraw && r == drawnRect) return;
            nextDraw = Time.unscaledTime + 1f / Pace;
            drawnRect = r;
            MakeArt();
            shape.Clear();

            var cam = Camera.main;
            var shipCam = cam != null ? cam.GetComponent<ShipCamera>() : null;
            Transform player = shipCam != null ? shipCam.Target : null;
            bool flying = ShipCamera.Flying && cam != null;
            Vector3 center = flying ? cam.transform.position : player != null ? player.position : Vector3.zero;
            float half = radius;

            // frame and the sea / map under it
            Fill(new Rect(r.x - 3f, r.y - 3f, r.width + 6f, r.height + 6f), new Color(0.05f, 0.06f, 0.08f, 0.85f));
            Fill(r, DeepSea);
            var map = IslandMap.Instance;
            // #190: no map in the open sea (M21.1.1) or with the islands moved away — the last battle's map is still held
            // there, and the view, kept inside it, showed its edge
            if (map != null && map.Map != null && map.HudMinimap != null && !map.OpenSea && map.LastSpotFound)
            {
                // v16: the shoals are marked for a player's ship that grounds on them (M16.6)
                if (player != shoalsFor)
                {
                    shoalsFor = player;
                    var hull = player != null ? player.GetComponentInParent<ShipHull>() : null;
                    float deep = ShipCollisions.Instance != null ? ShipCollisions.Instance.deepDraft : 5f;
                    shoalsDeep = hull != null && hull.Draft >= deep;
                }
                map.ShowShoals(shoalsDeep);
                float mapSize = map.Map.size;
                bool wide = Wide(map);
                float cu = (center.x - map.Offset.x - map.Map.origin) / mapSize;
                float cv = (center.z - map.Offset.z - map.Map.origin) / mapSize;
                // Never past the map's edge (2026-12-11, the user): at most the whole map in the window, and the view
                // slides to keep inside it (the ship is then off the window's middle near the edge)
                if (!wide) half = Mathf.Min(half, mapSize * 0.5f);
                float h = half / mapSize;
                if (!wide)
                {
                    cu = Mathf.Clamp(cu, h, 1f - h);
                    cv = Mathf.Clamp(cv, h, 1f - h);
                }
                center.x = cu * mapSize + map.Offset.x + map.Map.origin;
                center.z = cv * mapSize + map.Offset.z + map.Map.origin;
                // Past the map's edge (#25; on island maps too, 2026-12-11, the user's screenshot): one colour under all,
                // the map only within its own square — Clamp stretched the edge's pixels into streaks when zoomed out.
                // The north: the floes' colour (M21.5); the islands: the deep sea of the map's own edge
                if (wide)
                {
                    Vector3 lies = FarIslands.ChartRect;
                    float side = 1f / lies.z;
                    Fill(r, new Color32(28, 80, 116, 255));   // past the chart: MapMinimap.Far's deep sea
                    Piece(FarIslands.Chart, (center.x - lies.x) * side, (center.z - lies.y) * side, half * side);
                }
                else
                {
                    if (beyondFor != map.Map)
                    {
                        beyondFor = map.Map;
                        beyondIce = map.Map.ice != null ? (Color)MapMinimap.IceBeyond(map.Map) : EdgeSea(map.HudMinimap);
                    }
                    Fill(r, beyondIce);
                }
                Piece(map.HudMinimap, cu, cv, h);

                // of a square picture what lies in the view; its middle and half in the picture's own 0…1
                void Piece(Texture picture, float u, float v, float reach)
                {
                    float u0 = Mathf.Max(u - reach, 0f), u1 = Mathf.Min(u + reach, 1f);
                    float v0 = Mathf.Max(v - reach, 0f), v1 = Mathf.Min(v + reach, 1f);
                    if (u1 <= u0 || v1 <= v0) return;
                    float pu = r.width / (2f * reach), pv = r.height / (2f * reach);   // px per uv
                    var inside = new Rect(r.x + (u0 - (u - reach)) * pu, r.y + ((v + reach) - v1) * pv, (u1 - u0) * pu, (v1 - v0) * pv);
                    shape.Quad(inside, picture, new Rect(u0, v0, u1 - u0, v1 - v0), Color.white);
                }
            }

            float k = r.width / (2f * half);   // px per m
            Vector2 ToScreen(Vector3 p) => new Vector2(r.center.x + (p.x - center.x) * k, r.center.y - (p.z - center.z) * k);

            // guns' reach round your ship
            if (player != null)
            {
                float d = 2f * gunRange * k;
                if (d > 10f) Draw(ring, Centered(ToScreen(player.position), d), new Color(1f, 1f, 1f, 0.35f));
            }

            // ships: others first, yours on top
            int myTeam = player != null && player.TryGetComponent(out ShipTeam pt) ? pt.team : ShipTeam.PlayerTeam;
            float arrowPx = Mathf.Round(r.width * 0.075f);
            foreach (var t in ShipTeam.All)
            {
                if (t == null || player != null && t.transform == player) continue;
                Color c = !t.Fighting ? GoneColor : t.team == myTeam ? FriendColor : EnemyColor;
                DrawShip(t.transform, t.Hull, ToScreen(t.transform.position), r, arrowPx, c);
            }
            if (player != null)
            {
                player.TryGetComponent(out ShipHull hull);
                DrawShip(player, hull, ToScreen(player.position), r, arrowPx * 1.15f, PlayerColor);
            }

            // the flying camera: where it is and the way it looks
            if (flying)
            {
                Vector3 f = cam.transform.forward;
                float yaw = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
                Vector2 p = ClampInto(ToScreen(cam.transform.position), r, 4f, out _);
                float c = r.width * 0.32f;
                shape.Turned(new Rect(p.x - c * 0.5f, p.y - c, c, c), p, yaw, cone, new Color(1f, 1f, 1f, 0.45f));
                Fill(Centered(p, 6f), Color.white);
            }

            // north, scale bar
            north.Place(new Rect(r.center.x - 10f, r.y + 2f, 20f, 18f));
            north.Set("Пн", Color.white);

            float barM = NiceLength(half * 0.5f);
            float barPx = barM * k;
            var bar = new Rect(r.x + 10f, r.yMax - 12f, barPx, 3f);
            Fill(new Rect(bar.x - 1f, bar.y - 1f, bar.width + 2f, bar.height + 2f), new Color(0f, 0f, 0f, 0.6f));
            Fill(bar, Color.white);
            if (scaleText == null || barM != scaleOf) { scaleOf = barM; scaleText = barM >= 1000f ? $"{barM / 1000f:0.#} км" : $"{barM:0} м"; }
            scale.Place(new Rect(bar.x, bar.y - 17f, 120f, 16f));
            scale.Set(scaleText, Color.white);
            shape.Done();
            // no caption under the map (#190, the user; was "wheel — zoom · M to hide" and the flying camera's speed)
        }

        /// <summary>One ship's arrow along her bow; beyond the map's edge — on the edge, smaller and pale.</summary>
        void DrawShip(Transform ship, ShipHull hull, Vector2 p, Rect r, float px, Color c)
        {
            Vector3 bow = ship.forward * (hull != null ? hull.bowSign : 1f);
            float heading = Mathf.Atan2(bow.x, bow.z) * Mathf.Rad2Deg;
            p = ClampInto(p, r, px * 0.4f, out bool outside);
            if (outside) { px *= 0.75f; c.a *= 0.6f; }
            // the shadow lies 1.5 px off along the arrow's own axes, as it did when the GUI was turned
            float a = heading * Mathf.Deg2Rad, cos = Mathf.Cos(a), sin = Mathf.Sin(a);
            shape.Turned(p + 1.5f * new Vector2(cos - sin, sin + cos), px, heading, arrow, new Color(0f, 0f, 0f, 0.6f * c.a));
            shape.Turned(p, px, heading, arrow, c);
        }

        static Vector2 ClampInto(Vector2 p, Rect r, float inset, out bool outside)
        {
            var q = new Vector2(Mathf.Clamp(p.x, r.xMin + inset, r.xMax - inset), Mathf.Clamp(p.y, r.yMin + inset, r.yMax - inset));
            outside = q != p;
            return q;
        }

        static Rect Centered(Vector2 p, float side) => new Rect(p.x - side * 0.5f, p.y - side * 0.5f, side, side);

        void Fill(Rect r, Color c) => shape.Fill(r, c);

        void Draw(Texture t, Rect r, Color c) => shape.Quad(r, t, c);

        string scaleText;
        float scaleOf;

        /// <summary>1, 2 or 5 × a power of ten, not over <paramref name="m"/>.</summary>
        static float NiceLength(float m)
        {
            float p = Mathf.Pow(10f, Mathf.Floor(Mathf.Log10(Mathf.Max(m, 1f))));
            float n = m / p;
            return (n >= 5f ? 5f : n >= 2f ? 2f : 1f) * p;
        }

        // ------------------------------------------------------------------ art (made once, white, tinted when drawn)

        void MakeArt()
        {
            if (arrow != null) return;
            white = Texture2D.whiteTexture;
            arrow = Shape(64, (x, y) =>
            {
                // a pointed hull seen from above: the bow at the top, a notch at the stern
                float u = x * 2f - 1f, v = 1f - y * 2f;   // u across, v up (bow +1)
                float width = Mathf.Lerp(0.62f, 0f, Mathf.InverseLerp(-0.55f, 0.95f, v));
                float side = width - Mathf.Abs(u);
                float stern = v - (-0.8f + 0.35f * (1f - Mathf.Abs(u) / 0.62f));
                return Mathf.Min(side * 0.5f, stern) * 32f;
            });
            ring = Shape(256, (x, y) =>
            {
                float d = Mathf.Sqrt((x - 0.5f) * (x - 0.5f) + (y - 0.5f) * (y - 0.5f));
                return (0.006f - Mathf.Abs(d - 0.49f)) * 256f;
            });
            cone = Shape(128, (x, y) =>
            {
                // a 50° wedge from the bottom middle, fading with distance
                float u = x - 0.5f, v = 1f - y;
                float ang = Mathf.Abs(Mathf.Atan2(u, v)) * Mathf.Rad2Deg;
                float inside = Mathf.Min((25f - ang) * 0.2f, (1f - v) * 8f);
                return inside * (1f - v);
            });
        }

        /// <summary>A white texture whose alpha is the given coverage (clamped 0…1); x, y in 0…1, y down.</summary>
        static Texture2D Shape(int n, System.Func<float, float, float> alpha)
        {
            var t = new Texture2D(n, n, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.DontSave };
            var px = new Color32[n * n];
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    float a = Mathf.Clamp01(alpha((i + 0.5f) / n, 1f - (j + 0.5f) / n));   // texture row 0 is the bottom
                    px[j * n + i] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            t.SetPixels32(px);
            t.Apply(true, false);
            return t;
        }
    }
}
