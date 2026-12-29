using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SailingGame.Career;
using SailingGame.Core;
using SailingGame.MapGen;
using SailingGame.Ship;
using SailingGame.UI.Toolkit;
using SailingGame.World;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace SailingGame.UI
{
    /// <summary>
    /// The career's paper map (MECHANICS.md M22.7): an overview and the visible detail (<see cref="WorldMapPainter"/>),
    /// over it the names, the ports' flags, the way in red ink and the player's ship, which sails along it. The time of
    /// the career goes only while she sails. Owned by <see cref="CareerScreen"/>, which draws the buttons.
    /// </summary>
    sealed class CareerMap
    {
        /// <summary>The real seconds a day takes at ×1, and how many times faster than in a battle she sails here.</summary>
        const float DaySeconds = 360f, Faster = 10f;
        public static readonly int[] Speeds = { 1, 2, 4, 8 };
        /// <summary>The least of the world the screen's height shows, m.</summary>
        const float Closest = 24400f;
        /// <summary>From this near its coast she can go up to an island, m; its terrain is begun this long before she comes, s.</summary>
        const float NearCoast = 3000f, PrepareFor = 60f;
        /// <summary>She is in port this near its anchorage, m.</summary>
        const float InPort = 60f;
        const float DragFrom = 6f;

        static readonly Color Ink = new Color(0.23f, 0.13f, 0.06f), RedInk = new Color(0.6f, 0.1f, 0.06f), Paper = new Color(0.93f, 0.85f, 0.68f);

        readonly CareerState career;
        public CareerState Career => career;
        readonly WorldData world;

        // made on workers; let go once taken (the picture's bytes)
        Task<(byte[] packed, WorldMapPainter.Rose rose, string file, bool cached)> painting;
        CareerChartTiles tiles;
        Task<WorldRoute> charting;
        readonly float since;
        Texture2D picture;
        WorldRoute sea;
        WorldMapPainter.Rose rose;

        // the voyage
        List<(float x, float z)> way;
        int next;                // the point of the way ahead of her
        float left;              // m to the end of the way
        ShipHelmControl helm;    // the active ship's prefab: her speed in this wind
        string helmOf;
        float daysFirst, daysAll, nextDays;   // to the first stop and to the end, in the wind of now; counted 4 times a second
        int daysPoints, daysStops;
        /// <summary>A place on the way she was told to sail to.</summary>
        struct Stop
        {
            public Port port;    // null = open sea
            public int at;       // its point of the way
            public float leg;    // m from the stop before
        }
        readonly List<Stop> stops = new List<Stop>();   // still ahead
        readonly List<(Vector2 to, Port port)> orders = new List<(Vector2, Port)>();   // not plotted yet
        Task<(List<(float x, float z)> way, float shoals)> plotting;
        Port plottingTo;
        bool stale;
        int speed;

        // the view: world m at the middle of the screen, px per m
        float cx, cz, zoom, zoomTo;
        bool following = true, dragging, held;
        Vector2 heldAt, zoomAt;

        // the elements
        VisualElement view, marks;
        Image sheet, token;
        static Texture2D shipPicture, pinPicture;
        static float pinFor;     // the scale it was painted at
        HudShape ink;
        Label status, tip, scaleText, dayText;
        VisualElement tipBox, statusBox, cross;
        readonly CareerDial dial = new CareerDial();   // the weather and the hour, in the compass rose's place
        Image dialView, light, table;
        readonly CareerCabin cabin = new CareerCabin();   // the light over it all, and what is heard
        Vector2 windShown;       // the pointer: where the wind blows, as long as it is strong, 0..1; eased
        bool windKnown;
        float u, laidZoom;

        sealed class Mark
        {
            public Label label;
            public float x, z;       // world m
            public float below;      // the label hangs this far under the point, m (an island's southern shore)
            public float width, height;   // of the text, px
            public float from;       // shown from this zoom, px per m
            public Port port;
            public VisualElement pin;
        }
        readonly List<Mark> names = new List<Mark>();
        readonly List<Rect> taken = new List<Rect>();

        public bool Ready => picture != null;
        /// <summary>How near it is looked at, for the log.</summary>
        internal string Nearness { get { float by = zoom / MinZoom; return by < 1.4f ? "x1" : by < 2.8f ? "x2" : by < 5.6f ? "x4" : "x8+"; } }
        public bool Failed { get; private set; }
        /// <summary>Stopped by the player: only the player sets her going again, a new course does not.</summary>
        public bool Paused { get; private set; }
        bool Sailing => !Paused && way != null;
        public bool Following => following;
        public int Speed => speed;
        /// <summary>The last save failed.</summary>
        public bool NotSaved { get; internal set; }
        string note = "";

        public CareerMap(CareerState career)
        {
            this.career = career;
            world = career.world;
            since = Time.realtimeSinceStartup;
            cx = (float)career.x;
            cz = (float)career.z;
            painting = CareerChartMaker.Want(world, out var cacheFile);
            float start = StartZoom;
            _ = CareerChartTiles.WarmStart(cacheFile, PaperAt(start, cx, cz), ScreenArea, world.size);
            charting = Chart();
        }

        /// <summary>The sea as it is for the active ship: her shoals by her draught.</summary>
        Task<WorldRoute> Chart()
        {
            var w = world;
            var ship = ShipCard.Find(career.ActiveShip.shipClass)?.player;
            var hull = ship != null ? ship.GetComponent<ShipHull>() : null;
            float depth = hull != null ? ShipCollisions.SafeDepth(hull) : 0f;
            return Task.Run(() => new WorldRoute(w, depth));
        }

        /// <summary>The career has another ship: the old one's course is over, the next waits for the new one's shoals.</summary>
        internal void ShipChanged()
        {
            Forget();
            sea = null;
            charting = Chart();
        }

        public void Dispose()
        {
            if (picture != null) UnityEngine.Object.Destroy(picture);
            picture = null;
            tiles?.Dispose();
            CareerChartMaker.Release(world);
            dial.ReleaseGraphics();
            cabin.Dispose();
        }

        /// <summary>Takes what the workers have made; true once, when the map can be shown.</summary>
        public bool TakeReady()
        {
            if (Ready || Failed || !painting.IsCompleted) return false;
            if (painting.Status != TaskStatus.RanToCompletion)
            {
                if (painting.IsFaulted) Debug.LogException(painting.Exception);
                CareerChartMaker.Release(world);
                Failed = true;
                return false;
            }
            float made = Time.realtimeSinceStartup;
            var result = painting.Result;
            rose = result.rose;
            picture = Take(result.packed, CareerChartMaker.Size);
            tiles = new CareerChartTiles(world, CareerChartMaker.Files.Result.engravings, rose, result.file);
            painting = null;
            CareerChartMaker.Release(world);
            Debug.Log($"[Career] overview {(result.cached ? "read" : "painted")} in {(made - since) * 1000f:F0} ms, upload {(Time.realtimeSinceStartup - made) * 1000f:F1} ms");
            return true;
        }

        static Texture2D Take(byte[] packed, int size)
        {
            var t = new Texture2D(size, size, TextureFormat.DXT1, true)
            {
                name = "Career map", hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear,
                ignoreMipmapLimit = true,   // the textures' setting is not for a map with fine lines
            };
            t.LoadRawTextureData(packed);
            t.Apply(false, true);
            return t;
        }


        // ------------------------------------------------------------------ the elements

        /// <summary>A hand of the map's names: a font of the game's own (Art/Fonts), as an SDF font.</summary>
        sealed class Hand
        {
            readonly string file;
            /// <summary>The pen's extra width, share of the size, in the same ink; 0 = the letters as they are.</summary>
            public readonly float pen;
            public readonly Color ink;
            Font font;
            StyleFontDefinition style;
            bool made;

            public Hand(string file, float pen, Color ink) { this.file = file; this.pen = pen; this.ink = ink; }

            void Make()
            {
                if (made) return;
                made = true;
                font = Resources.Load<Font>("Fonts/" + file);
                var sdf = font != null ? FontAsset.CreateFontAsset(font) : null;
                if (sdf != null) { sdf.hideFlags = HideFlags.DontSave; style = new StyleFontDefinition(FontDefinition.FromSDFFont(sdf)); }
                else { Debug.LogWarning($"[Career] no font {file}: the map's names in the HUD's"); font = null; style = HudRoot.Font; }
            }

            public StyleFontDefinition Style { get { Make(); return style; } }

            public float Width(string text, int size)
            {
                Make();
                if (font == null) return Ui.TextWidth(text, size, false);
                font.RequestCharactersInTexture(text, size);
                float w = 0f;
                foreach (char c in text) w += font.GetCharacterInfo(c, out CharacterInfo i, size) ? i.advance : size * 0.5f;
                return w;
            }
        }
        /// <summary>The lands as the old map has them, with flourishes; the ports as if somebody wrote them in by hand.</summary>
        static readonly Hand Script = new Hand("GreatVibes-Regular", 0.035f, new Color(74f / 255f, 47f / 255f, 27f / 255f)),   // the coasts' ink (WorldMapPainter)
            Written = new Hand("MarckScript-Regular", 0f, new Color(0.04f, 0.09f, 0.30f));

        Label Name(VisualElement parent, string text, int size, Hand hand)
        {
            int px = Mathf.Max(8, Mathf.RoundToInt(size * u));
            var l = Ui.Text(parent, px, false, TextAnchor.MiddleCenter);
            l.style.unityFontDefinition = hand.Style;
            l.enableRichText = false;
            if (hand.pen > 0f) l.Outline(px * hand.pen, hand.ink);
            l.Set(text, hand.ink);
            return l;
        }

        /// <summary>Makes the map's elements anew in the screen's root (opened, or the screen's size changed).</summary>
        public void Build(VisualElement root, float scale)
        {
            u = scale;
            laidZoom = 0f;
            names.Clear();
            float min = Screen.height * 0.98f / world.size;   // the sheet fills the screen's height: the names are counted from it
            if (zoom <= 0f) zoom = zoomTo = StartZoom;
            zoom = Mathf.Clamp(zoom, MinZoom, MaxZoom);
            zoomTo = Mathf.Clamp(zoomTo, MinZoom, MaxZoom);

            if (pinPicture == null || pinFor != u) { if (pinPicture != null) UnityEngine.Object.Destroy(pinPicture); pinPicture = PaintPin(); pinFor = u; }
            view = Ui.Box(root, null, "Map");
            view.Place(0f, 0f, Screen.width, Screen.height);
            view.style.overflow = Overflow.Hidden;
            // the hints (only before an element is in the panel): moved by the graphics card, nothing laid out or built anew
            sheet = Ui.Picture((VisualElement)null, picture);
            sheet.usageHints = UsageHints.DynamicTransform;
            view.Add(sheet);
            tiles.Attach(view);
            // over the sheet, with a hole for it: things lie on the map's worn edges
            table = Ui.Picture((VisualElement)null, CareerCabin.Table);
            table.usageHints = UsageHints.DynamicTransform;
            view.Add(table);
            marks = Ui.Box(null);
            marks.usageHints = UsageHints.GroupTransform;
            view.Add(marks);
            marks.Place(0f, 0f, 1f, 1f);
            dialView = Ui.Picture((VisualElement)null, null);
            dialView.usageHints = UsageHints.DynamicTransform;
            view.Add(dialView);
            dayText = Name(view, "", 22, Script);
            ink = new HudShape(view);

            foreach (var p in world.ports)
            {
                var m = Add(p.name, 23, p.site.x, p.site.z, 0f, min * 1.5f, Written);
                m.port = p;
                m.pin = Ui.Picture(marks, pinPicture);
                var cloth = Ui.Picture(m.pin, ShipPennants.EnsignPicture(p.firstOwner));
                cloth.Place(PinLeft + FlagX + PinEdge, PinTop - FlagUp - FlagH + PinEdge, FlagW - 2f * PinEdge, FlagH - 2f * PinEdge);
                m.pin.style.transformOrigin = new TransformOrigin(PinLeft, PinTop);   // its point stays in its place
            }
            foreach (var a in world.archipelagos)
            {
                float x = 0f, z = 0f;
                foreach (int i in a.islands) { x += world.islands[i].x; z += world.islands[i].z; }
                if (a.islands.Count > 0) Add(a.name, 32, x / a.islands.Count, z / a.islands.Count, 0f, 0f, Script);
            }
            var bySize = new List<IslandPassport>(world.islands);
            bySize.Sort((a, b) => b.radius.CompareTo(a.radius));
            foreach (var i in bySize)
            {
                float south = i.z;
                foreach (var r in i.outline) for (int k = 1; k < r.Length; k += 2) south = Mathf.Min(south, r[k]);
                Add(i.name, 25, i.x, south, 1f, Mathf.Max(min * 1.8f, 13f * u / i.radius), Script);
            }

            token = Ui.Picture((VisualElement)null, shipPicture ??= Resources.Load<Texture2D>("CareerDial/Ship"));
            token.usageHints = UsageHints.DynamicTransform;
            view.Add(token);
            light = Ui.Picture((VisualElement)null, null);
            light.usageHints = UsageHints.DynamicTransform;
            view.Add(light);
            light.Place(0f, 0f, Screen.width, Screen.height);

            cross = Ui.Box(view);   // the pad's aim: the middle of the screen
            float c = Mathf.Round(18f * u);
            Ui.Box(cross, RedInk).Place(-c, -1f, 2f * c, 2f);
            Ui.Box(cross, RedInk).Place(-1f, -c, 2f, 2f * c);
            cross.Place(Mathf.Round(Screen.width * 0.5f), Mathf.Round(Screen.height * 0.5f), 1f, 1f);

            var dark = new Color(0.05f, 0.035f, 0.02f, 0.82f);
            statusBox = Ui.Box(view, dark);
            statusBox.Place(Mathf.Round((Screen.width - 720f * u) * 0.5f), Mathf.Round(18f * u), Mathf.Round(720f * u), Mathf.Round(44f * u));
            status = Ui.Text(statusBox, Mathf.RoundToInt(20f * u), false, TextAnchor.MiddleCenter);
            status.enableRichText = false;
            status.Place(0f, 0f, Mathf.Round(720f * u), Mathf.Round(44f * u));
            scaleText = Ui.Text(view, Mathf.RoundToInt(16f * u), false, TextAnchor.LowerCenter);
            tipBox = Ui.Box(view, dark);
            tip = Ui.Text(tipBox, Mathf.RoundToInt(17f * u), false, TextAnchor.MiddleCenter);
            tip.enableRichText = false;
            tipBox.Show(false);

            Mark Add(string text, int size, float x, float z, float below, float from, Hand hand)
            {
                var l = Name(marks, text, size, hand);
                var m = new Mark { label = l, x = x, z = z, below = below, from = from, width = hand.Width(text, Mathf.RoundToInt(size * u)) + size * u * 0.6f, height = size * u * 1.5f };
                names.Add(m);
                return m;
            }
        }

        const float ShipLeast = 26f, ShipMost = 46f, ShipUsual = 32f;
        /// <summary>The ship's side on the map, px. Small over the whole world, so the islands under her are seen; larger near by,
        /// but far less than they grow. The way and the ports' pins grow as she does.</summary>
        float ShipSide => Mathf.Lerp(ShipLeast, ShipMost, Mathf.InverseLerp(Mathf.Log(MinZoom), Mathf.Log(MaxZoom), Mathf.Log(zoom))) * u;

        // a pin is painted at its largest and shown at PinScale of it
        float PinU => u * ShipMost / ShipUsual;
        float PinScale => ShipSide / (ShipMost * u);
        float PinEdge => Mathf.Max(1f, PinU);
        float FlagW => Mathf.Round(27f * PinU);
        float FlagH => Mathf.Round(18f * PinU);
        // the pin's picture, px: its point is PinLeft from the left edge and PinTop from the top; the flag hangs FlagUp over the point
        float FlagX => Mathf.Max(1f, Mathf.Round(PinU));
        float FlagUp => Mathf.Round(9f * PinU);
        float PinLeft => Mathf.Round(6f * PinU);
        float PinTop => Mathf.Round(38f * PinU);
        /// <summary>From farthest the whole sheet is seen lying on the table.</summary>
        float MinZoom => Screen.height * CareerCabin.PaperOnTable / world.size;
        float MaxZoom => Screen.height / Closest;
        float StartZoom => Mathf.Clamp(Screen.height * 0.98f * 2.6f / world.size, MinZoom, MaxZoom);
        static Rect ScreenArea => new Rect(0f, 0f, Screen.width, Screen.height);

        Vector2 ZoomCenter(float scale)
        {
            if (following) return new Vector2((float)career.x, (float)career.z);
            Vector2 offset = zoomAt - ScreenArea.center;
            float shift = 1f / zoom - 1f / scale;
            return new Vector2(cx + offset.x * shift, cz - offset.y * shift);
        }

        Rect PaperAt(float scale, float x, float z)
        {
            float side = world.size * scale;
            float half = world.size * 0.5f;
            float roomX = Mathf.Max(0f, half - Screen.width * 0.5f / scale);
            float roomZ = Mathf.Max(0f, half - Screen.height * 0.5f / scale);
            float left = (Screen.width - side) * 0.5f - Mathf.Clamp(x, -roomX, roomX) * scale;
            float top = (Screen.height - side) * 0.5f + Mathf.Clamp(z, -roomZ, roomZ) * scale;
            return new Rect(left, top, side, side);
        }

        Vector2 ToScreen(float x, float z) => new Vector2(Screen.width * 0.5f + (x - cx) * zoom, Screen.height * 0.5f - (z - cz) * zoom);
        Vector2 ToWorld(Vector2 at) => new Vector2(cx + (at.x - Screen.width * 0.5f) / zoom, cz - (at.y - Screen.height * 0.5f) / zoom);

        /// <summary>A glass ball lit from the upper left; the colour's alpha is its edge. x, y from its middle, y up, in its radii.</summary>
        static Color Ball(float x, float y)
        {
            float d = x * x + y * y;
            if (d > 1f) return Color.clear;
            float lit = Mathf.Clamp01(-0.5f * x + 0.55f * y + 0.67f * Mathf.Sqrt(1f - d));
            var c = Color.Lerp(new Color(0.32f, 0.17f, 0.04f), new Color(0.93f, 0.70f, 0.26f), lit);
            return Color.Lerp(c, new Color(1f, 0.97f, 0.85f), Mathf.Clamp01((lit - 0.9f) * 9f));
        }

        static Color Over(Color under, Color c) => c.a <= 0f ? under
            : new Color(Mathf.Lerp(under.r, c.r, c.a), Mathf.Lerp(under.g, c.g, c.a), Mathf.Lerp(under.b, c.b, c.a), c.a + under.a * (1f - c.a));

        /// <summary>A picture of w × h px, each the mean of 4 × 4 samples; <paramref name="at"/> takes px, y up.</summary>
        static Texture2D PaintSmall(string name, int w, int h, Func<float, float, Color> at)
        {
            const int ss = 4;
            var px = new Color32[w * h];
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    float r = 0f, g = 0f, b = 0f, a = 0f;
                    for (int q = 0; q < ss * ss; q++)
                    {
                        Color c = at(i + (q % ss + 0.5f) / ss, j + (q / ss + 0.5f) / ss);
                        r += c.r * c.a; g += c.g * c.a; b += c.b * c.a; a += c.a;
                    }
                    if (a > 0f) px[j * w + i] = new Color(r / a, g / a, b / a, a / (ss * ss));
                }
            var t = new Texture2D(w, h, TextureFormat.RGBA32, true) { name = name, hideFlags = HideFlags.DontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, ignoreMipmapLimit = true };
            t.SetPixels32(px);
            t.Apply(true, true);
            return t;
        }

        /// <summary>A port's pin, stuck into the sheet: a steel needle with a brass head and the paper of its flag. The flag's cloth is put over it. Painted at the largest size it is shown.</summary>
        Texture2D PaintPin()
        {
            float u = PinU, edge = PinEdge;
            float x0 = PinLeft, foot = Mathf.Round(2f * u), w = FlagW, h = FlagH, ball = 3.6f * u, needle = Mathf.Max(0.8f, 0.9f * u), left = FlagX, up = FlagUp, top = up + h + 1.5f * u;
            return PaintSmall("Career pin", Mathf.RoundToInt(PinLeft + FlagX + w), Mathf.RoundToInt(PinTop + foot), (px, py) =>
            {
                float x = px - x0, y = py - foot;
                Color c = Color.clear;
                if (x >= left && x < left + w && y >= up && y < up + h)
                    c = x < left + edge || x >= left + w - edge || y < up + edge || y >= up + h - edge ? new Color(Ink.r, Ink.g, Ink.b, 1f) : Paper;
                if (y >= 0f && y < top && Mathf.Abs(x) < needle * Mathf.Clamp01(0.35f + y / (4f * u))) c = x < 0f ? new Color(0.62f, 0.60f, 0.56f) : new Color(0.24f, 0.22f, 0.20f);
                return Over(c, Ball(x / ball, (y - top) / ball));
            });
        }

        // ------------------------------------------------------------------ every frame

        /// <param name="at">the mouse, px, y down</param>
        /// <param name="free">the mouse is in use and over no button</param>
        /// <param name="active">false: the map's menu is over it — nothing moves, nothing is pressed</param>
        public void Tick(Vector2 at, bool free, bool active)
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            Plot();
            Port over = null;
            WantsIsland = false;
            if (active) { Sail(dt); over = Look(at, free, dt); } else held = dragging = false;
            Draw(dt, active && free && !dragging && !PadInput.UsingPad ? at : (Vector2?)null);
            LookForIsland();
            Tell(at, over);
        }

        Port Look(Vector2 at, bool free, float dt)
        {
            var mouse = Mouse.current;
            var kb = Keyboard.current;
            var middle = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            Port over = null;
            if (mouse != null && !PadInput.UsingPad)
            {
                float wheel = mouse.scroll.ReadValue().y;
                if (free && wheel != 0f) Zoom(wheel > 0f ? 1.25f : 0.8f, at);
                if (free && mouse.leftButton.wasPressedThisFrame) { held = true; dragging = false; heldAt = at; }
                if (held && !dragging && (at - heldAt).magnitude > DragFrom) { dragging = true; following = false; }
                if (dragging)
                {
                    cx -= (at.x - heldAt.x) / zoom;
                    cz += (at.y - heldAt.y) / zoom;
                    heldAt = at;
                }
                if (free && !dragging) over = PortAt(at);
                if (free && mouse.rightButton.wasPressedThisFrame) TakeBack(kb == null || !kb.shiftKey.isPressed);
                if (mouse.leftButton.wasReleasedThisFrame)
                {
                    if (held && !dragging && free) SailTo(at, over, kb != null && kb.shiftKey.isPressed);
                    held = dragging = false;
                }
            }
            else held = dragging = false;

            if (kb != null)
            {
                if (kb.spaceKey.wasPressedThisFrame) PauseOrGo();
                if (kb.digit1Key.wasPressedThisFrame) speed = 0;
                if (kb.digit2Key.wasPressedThisFrame) speed = 1;
                if (kb.digit3Key.wasPressedThisFrame) speed = 2;
                if (kb.digit4Key.wasPressedThisFrame) speed = 3;
                if (kb.fKey.wasPressedThisFrame) following = true;
                WantsIsland = ((kb.nKey.wasPressedThisFrame && Time.frameCount != returned) ||   // not the N that opened the map
                    kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame);
            }
            var pad = PadInput.UsingPad ? PadInput.Pad : null;
            if (pad != null)
            {
                Vector2 move = PadInput.Stick(pad.leftStick);
                if (move != Vector2.zero)
                {
                    following = false;
                    cx += move.x * dt * Screen.height * 0.9f / zoom;
                    cz += move.y * dt * Screen.height * 0.9f / zoom;
                }
                float z = PadInput.Stick(pad.rightStick).y;
                if (z != 0f) Zoom(Mathf.Exp(z * dt * 2.5f), middle);
                over = PortAt(middle);
                if (PadInput.Take(pad.buttonSouth)) SailTo(middle, over, PadInput.LookHeld);   // L2 held: another stop
                if (PadInput.Take(pad.rightStickButton)) TakeBack(!PadInput.LookHeld);   // L2 held: only the last stop
                if (PadInput.Take(pad.buttonWest)) PauseOrGo();
                if (PadInput.Take(pad.buttonNorth)) following = true;
                if (PadInput.Take(pad.rightTrigger)) WantsIsland = true;
                if (PadInput.Take(pad.leftShoulder)) speed = Mathf.Max(0, speed - 1);
                if (PadInput.Take(pad.rightShoulder)) speed = Mathf.Min(Speeds.Length - 1, speed + 1);
            }

            if (zoom != zoomTo)
            {
                float scale = Mathf.Lerp(zoom, zoomTo, 1f - Mathf.Exp(-14f * dt));
                if (Mathf.Abs(scale / zoomTo - 1f) < 0.002f) scale = zoomTo;
                if (!following)
                {
                    Vector2 center = ZoomCenter(scale);
                    cx = center.x;
                    cz = center.y;
                }
                zoom = scale;
            }
            if (following)
            {
                float t = 1f - Mathf.Exp(-6f * dt);
                cx = Mathf.Lerp(cx, (float)career.x, t);
                cz = Mathf.Lerp(cz, (float)career.z, t);
            }
            // the sheet does not leave the screen
            float half = world.size * 0.5f, roomX = Mathf.Max(0f, half - Screen.width * 0.5f / zoom), roomZ = Mathf.Max(0f, half - Screen.height * 0.5f / zoom);
            cx = Mathf.Clamp(cx, -roomX, roomX);
            cz = Mathf.Clamp(cz, -roomZ, roomZ);
            return over;
        }

        void Zoom(float by, Vector2 at)
        {
            zoomTo = Mathf.Clamp(zoomTo * by, MinZoom, MaxZoom);
            zoomAt = at;
        }

        Port PortAt(Vector2 at)
        {
            float s = PinScale, w = FlagW * s, h = FlagH * s, up = FlagUp * s;
            foreach (var m in names)
            {
                if (m.port == null) continue;
                Vector2 p = ToScreen(m.x, m.z);
                var r = new Rect(p.x - 7f * u, p.y - h - up - 2f * u, w + 14f * u, h + up + 9f * u);
                if (r.Contains(at)) return m.port;
            }
            return null;
        }

        // ------------------------------------------------------------------ the voyage

        // ------------------------------------------------------------------ the island near by (M22.9)

        /// <summary>The island she can go up to; −1: none, the open sea.</summary>
        public int Near { get; private set; } = -1;
        /// <summary>Whose the port is, for the player: a country's name or the faction's own (#364).</summary>
        string Owner(Port p) => world.version < 2 ? ShipCard.NationName(p.firstOwner) : p.faction switch
        {
            Faction.NewWorld => "Міста Нового Світу",
            Faction.FreeHavens => "Вільні гавані",
            Faction.Company => "Торгова компанія",
            Faction.Natives => "місцева громада",
            _ => ShipCard.NationName(p.firstOwner),
        };
        public string NearName => world.islands[Near].name;
        /// <summary>The key for it was pressed this frame.</summary>
        public bool WantsIsland { get; private set; }
        float nextLook;
        int returned = -1;   // the frame she came back on the map

        /// <summary>The square to show her in, by that island or on the open sea: the one made ahead if she is well inside it.</summary>
        public WorldPlace PlaceHere()
        {
            var st = IslandMap.Instance.settings;
            float x = (float)career.x, z = (float)career.z;
            if (IslandMap.Instance.PlaceNext is WorldPlace made && (Near < 0 || made.island == Near))
            {
                float half = st.mapSize * st.worldScale * 0.5f - 1000f;
                if (Mathf.Abs(x - WorldTerrain.X(made, st)) < half && Mathf.Abs(z - WorldTerrain.Z(made, st)) < half) return made;
            }
            return PlaceFor(Near, x, z, st);
        }

        WorldPlace PlaceFor(int island, float x, float z, MapGenSettings st) =>
            island >= 0 ? WorldTerrain.PlaceFor(world, island, x, z, st) : WorldTerrain.PlaceAtSea(world, x, z, st);

        /// <summary>Looks for the island nearby and prepares the terrain where she stands or is about to come.</summary>
        void LookForIsland()
        {
            if (IslandMap.Instance != null) IslandMap.Instance.AheadOnMap(world, (float)career.x, (float)career.z);
            if (Time.unscaledTime < nextLook) return;
            nextLook = Time.unscaledTime + 0.25f;
            float x = (float)career.x, z = (float)career.z;
            Near = WorldTerrain.Nearest(world, x, z, NearCoast);
            if (CareerVoyage.Kept) return;   // back there from anywhere over its terrain; no other is made meanwhile (#326)
            CareerVoyage.Unload();
            var islands = IslandMap.Instance;
            if (islands == null || islands.PlaceBusy || plotting != null || (!Sailing && tiles.FirstViewPending)) return;
            WorldPlace place;
            if (way != null && !Paused)
            {
                CountDays();
                if (daysAll * DaySeconds > PrepareFor * Speeds[speed]) return;
                (x, z) = way[way.Count - 1];
                place = PlaceFor(WorldTerrain.Nearest(world, x, z, NearCoast), x, z, islands.settings);
            }
            else place = PlaceHere();
            if (!Equals(islands.PlaceNext, place)) islands.StartPlace(world, place);
        }

        /// <summary>She leaves the map for the island: her course is over.</summary>
        public void Leave()
        {
            tiles?.Suspend();
            Forget();
            note = "";
            WantsIsland = false;
        }

        /// <summary>No course any more: she stands where she is.</summary>
        void Forget()
        {
            orders.Clear();
            stale = plotting != null;   // what is being plotted is not wanted any more
            way = null;
            stops.Clear();
        }

        /// <summary>Takes back the last place she was told to sail to, be its course plotted or not yet; <paramref name="all"/> —
        /// every one. With none left she stands.</summary>
        void TakeBack(bool all)
        {
            note = "";
            bool sailed = way != null;
            if (all) Forget();
            else if (orders.Count > 0) orders.RemoveAt(orders.Count - 1);
            else if (plotting != null && !stale) stale = true;
            else if (stops.Count > 1)
            {
                int end = stops[stops.Count - 2].at + 1;
                left -= stops[stops.Count - 1].leg;
                way.RemoveRange(end, way.Count - end);
                stops.RemoveAt(stops.Count - 1);
            }
            else Forget();
            if (sailed && way == null) Save();   // as when she arrives
        }

        /// <summary>She is back on the map, where she sailed to.</summary>
        public void Return(string say)
        {
            dial.ReleaseGraphics();
            note = say;
            returned = Time.frameCount;
            following = true;
            cx = (float)career.x;
            cz = (float)career.z;
            nextLook = 0f;
        }

        /// <summary>A click: she sails there instead of her old way; <paramref name="append"/> — after its end.</summary>
        void SailTo(Vector2 at, Port port, bool append)
        {
            if (sea == null && charting == null) return;
            Vector2 to = port != null ? new Vector2(port.site.anchorX, port.site.anchorZ) : ToWorld(at);
            note = "";
            if (!append) Forget();   // she waits for her new course
            orders.Add((to, port));
        }

        /// <summary>One course at a time: takes the finished one, starts the next.</summary>
        void Plot()
        {
            if (plotting != null && plotting.IsCompleted)
            {
                var done = plotting;
                plotting = null;
                if (done.IsFaulted) Debug.LogException(done.Exception);
                if (!stale) Take(done.IsFaulted ? null : done.Result.way, done.IsFaulted ? 0f : done.Result.shoals);
                stale = false;
            }
            if (charting != null)
            {
                if (!charting.IsCompleted) return;
                if (charting.IsFaulted) Debug.LogException(charting.Exception);
                else if (charting.Status == TaskStatus.RanToCompletion)
                {
                    sea = charting.Result;
                    Debug.Log($"[Career] navigation ready in {(Time.realtimeSinceStartup - since) * 1000f:F0} ms since opening");
                }
                charting = null;
                if (sea == null) orders.Clear();
            }
            if (sea == null || plotting != null || orders.Count == 0) return;
            var (to, port) = orders[0];
            orders.RemoveAt(0);
            plottingTo = port;
            float x = (float)career.x, z = (float)career.z;
            if (way != null) (x, z) = way[way.Count - 1];
            var route = sea;
            plotting = Task.Run(() =>
            {
                var found = route.Find(x, z, to.x, to.y, open: port == null);
                return (found, found != null ? route.OverShoals(found) : 0f);
            });
        }

        /// <summary>So much of a course over shoals is told of, m.</summary>
        const float ShoalsTold = 300f;

        /// <summary>A plotted course: the way itself, or its next leg.</summary>
        void Take(List<(float x, float z)> found, float shoals)
        {
            if (found == null) { note = "Туди не дістатися"; return; }
            if (shoals > ShoalsTold) note = $"Частина шляху — {shoals / 1000f:0.0} км — мілка для цього корабля";
            float length = 0f;
            if (way == null)   // from where she is now
            {
                length = Mathf.Sqrt(Sq(found[0].x - (float)career.x, found[0].z - (float)career.z));
                left = 0f;
                next = 0;
                stops.Clear();
            }
            for (int i = 1; i < found.Count; i++) length += Mathf.Sqrt(Sq(found[i].x - found[i - 1].x, found[i].z - found[i - 1].z));
            if (length < 1f) return;   // she is there already
            if (way == null) way = found; else way.AddRange(found);
            left += length;
            stops.Add(new Stop { port = plottingTo, at = way.Count - 1, leg = length });
        }

        static float Sq(float x, float z) => x * x + z * z;

        /// <summary>Her speed over the map on this course, m/s at ×1: the battle's own for an unhurt ship under full sail in
        /// this wind (<see cref="ShipHelmControl.AsleepPolarSpeed"/>), <see cref="Faster"/> times over.</summary>
        float Way(float course, in CareerClimate now)
        {
            if (helmOf != career.ActiveShip.shipClass)
            {
                helmOf = career.ActiveShip.shipClass;
                var ship = ShipCard.Find(helmOf)?.player;
                helm = ship != null ? ship.GetComponent<ShipHelmControl>() : null;
            }
            float v = helm != null ? helm.AsleepPolarSpeed(Mathf.Abs(Mathf.DeltaAngle(course, now.windFrom)), now.windSpeed) : 15f;
            return Mathf.Max(v, 0.5f) * Faster;
        }

        void CountDays()
        {
            if (Time.unscaledTime < nextDays && daysPoints == way.Count && daysStops == stops.Count) return;
            nextDays = Time.unscaledTime + 0.25f;
            daysPoints = way.Count;
            daysStops = stops.Count;
            var now = career.Climate;
            float x = (float)career.x, z = (float)career.z, s = 0f;
            daysFirst = 0f;
            for (int i = next; i < way.Count; i++)
            {
                float dx = way[i].x - x, dz = way[i].z - z;
                s += Mathf.Sqrt(Sq(dx, dz)) / Way(Mathf.Atan2(dx, dz) * Mathf.Rad2Deg, now);
                (x, z) = way[i];
                if (i == stops[0].at) daysFirst = s / DaySeconds;
            }
            daysAll = s / DaySeconds;
        }

        void Sail(float dt)
        {
            if (!Sailing) return;
            double go = dt * Speeds[speed];   // s; the time goes evenly, the wind makes the way longer or shorter
            var now = career.Climate;
            while (go > 0 && next < way.Count)
            {
                double dx = way[next].x - career.x, dz = way[next].z - career.z, d = Math.Sqrt(dx * dx + dz * dz);
                if (d > 1.0) career.heading = (float)(Math.Atan2(dx, dz) * 180.0 / Math.PI);
                double v = Way(career.heading, now), step = Math.Min(go * v, d);
                if (step >= d) 
                {
                    career.x = way[next].x;
                    career.z = way[next].z;
                    if (stops.Count > 1 && next >= stops[0].at) stops.RemoveAt(0);
                    next++;
                }
                else { career.x += dx / d * step; career.z += dz / d * step; }
                career.time += step / v / DaySeconds;
                left -= (float)step;
                go -= step / v;
            }
            if (next < way.Count) return;
            way = null;
            stops.Clear();
            Save();
        }

        public void PauseOrGo()
        {
            Paused = !Paused;
            if (Paused) Save();
        }

        public void SetSpeed(int which) => speed = which;
        public void Follow() => following = true;

        public void Save() => NotSaved = !CareerSaves.Save();

        Port Here()
        {
            foreach (var p in world.ports)
                if (Sq(p.site.anchorX - (float)career.x, p.site.anchorZ - (float)career.z) < InPort * InPort) return p;
            return null;
        }

        // ------------------------------------------------------------------ drawing

        /// <summary>The weather dial and the day under it.</summary>
        void DrawDial(float hour, float dt)
        {
            Vector2 mid = ToScreen(rose.x, rose.z);
            float radius = rose.radius * zoom, half = radius * CareerDial.Half;
            bool seen = mid.x > -half && mid.y > -half * 1.4f && mid.x < Screen.width + half && mid.y < Screen.height + half;
            dialView.Show(seen);
            int size = Mathf.RoundToInt(Mathf.Min(radius * 0.19f, 44f * u));
            dayText.Show(seen && size >= 9);
            if (!seen) return;
            if (cabin.Struck) dial.Strike();
            dialView.Picture(dial.Draw(career.Climate, career.MoonAge, hour, half * 2f, dt));
            dialView.PlaceMoving(new Rect(mid.x - half, mid.y - half, half * 2f, half * 2f));
            if (size < 9) return;
            dayText.Size(size);
            dayText.Set($"День {career.Day}", Script.ink);
            dayText.PlaceMoving(new Rect(mid.x - size * 5f, mid.y + half + size * 0.1f, size * 10f, size * 1.7f));
        }

        /// <summary>The bronze compass (Art/CareerDial, Compass.png): the ring in the left half, its line at RingShare of the half's
        /// half; then the three pointers up, weak wind first, their feet on the ring at PointerFoot from the top, px of 512.</summary>
        const float RingShare = 0.782f, PointerCell = 170f, PointerFoot = 390f;
        static readonly float[] PointerTall = { 210f, 216f, 240f }, WindSteps = { 0.33f, 0.75f };
        static readonly Color Shade = new Color(0f, 0f, 0f, 0.33f);
        static Texture2D compassPicture;
        float flip = 1f;         // the figurine's masts to her left, 1, or to her right, -1; between — turning over
        bool flipped, shipTurned;

        /// <summary>The wind now, one for the whole world (M22.11): a bronze ring round the ship, north up, and on it a pointer to
        /// where the wind blows, the larger the stronger it is. It grows with the zoom as she does.</summary>
        void DrawWind(Vector2 at, float ship, float dt)
        {
            var now = career.Climate;
            float to = (now.windFrom + 180f) * Mathf.Deg2Rad;
            var aim = new Vector2(Mathf.Sin(to), -Mathf.Cos(to)) * Mathf.Lerp(0.15f, 1f, Mathf.InverseLerp(1.5f, 14f, now.windSpeed));
            windShown = windKnown ? Vector2.Lerp(windShown, aim, 1f - Mathf.Exp(-3f * dt)) : aim;
            windKnown = true;
            float strong = windShown.magnitude;
            if (compassPicture == null) compassPicture = Resources.Load<Texture2D>("CareerDial/Compass");
            float r = ship * 0.95f, side = 2f * r / RingShare;
            var shade = Vector2.one * Mathf.Max(1f, ship * 0.04f);
            var ring = new Rect(at.x - side * 0.5f, at.y - side * 0.5f, side, side);
            var half = new Rect(0f, 0f, 0.5f, 1f);
            ink.Turned(new Rect(ring.position + shade, ring.size), at, 0f, compassPicture, Shade, half);
            ink.Turned(ring, at, 0f, compassPicture, Color.white, half);
            if (strong < 0.01f) return;   // the wind turning right round
            float turn = Mathf.Atan2(windShown.x, -windShown.y) * Mathf.Rad2Deg, tall = r * Mathf.Lerp(0.4f, 1.25f, strong);
            for (int i = 0; i < 3; i++)
            {
                // one of the three pointers, two only while one turns into the next
                float a = Mathf.Min(i == 0 ? 1f : Mathf.InverseLerp(WindSteps[i - 1] - 0.04f, WindSteps[i - 1] + 0.04f, strong),
                                    i == 2 ? 1f : Mathf.InverseLerp(WindSteps[i] + 0.04f, WindSteps[i] - 0.04f, strong));
                if (a <= 0f) continue;
                float k = tall / PointerTall[i];
                var cell = new Rect(at.x - PointerCell * k * 0.5f, at.y - r - PointerFoot * k, PointerCell * k, 512f * k);
                var part = new Rect((512f + PointerCell * i) / 1024f, 0f, PointerCell / 1024f, 1f);
                ink.Turned(new Rect(cell.position + shade, cell.size), at + shade, turn, compassPicture, new Color(0f, 0f, 0f, Shade.a * a), part);
                ink.Turned(cell, at, turn, compassPicture, new Color(1f, 1f, 1f, a), part);
            }
        }

        /// <summary>The bronze ship in the ring, seen from the side: she turns with her course, and going over from east to west
        /// she turns over about her keel, so that the masts never hang down.</summary>
        void DrawShip(Vector2 at, float ship, float dt)
        {
            float east = Mathf.Sin(career.heading * Mathf.Deg2Rad);
            if (Mathf.Abs(east) > 0.12f || !shipTurned) flipped = east < 0f;   // 7° over north or south first: no tumbling there
            float want = flipped ? -1f : 1f;
            flip = shipTurned ? Mathf.MoveTowards(flip, want, 7f * dt) : want;
            shipTurned = true;
            float w = ship * 1.6f * 512f / 472f, h = w * shipPicture.height / shipPicture.width, turn = career.heading - 90f;
            var shade = Vector2.one * Mathf.Max(1f, ship * 0.04f);
            float high = h * Mathf.Abs(flip);
            ink.Turned(new Rect(at.x + shade.x - w * 0.5f, at.y + shade.y - high * 0.5f, w, high), at + shade, turn, shipPicture, Shade,
                       flip < 0f ? new Rect(0f, 1f, 1f, -1f) : new Rect(0f, 0f, 1f, 1f));
            token.PlaceMoving(new Rect(at.x - w * 0.5f, at.y - h * 0.5f, w, h));
            var turned = new Rotate(new Angle(turn, AngleUnit.Degree));
            if (token.style.rotate.value != turned) token.style.rotate = turned;
            var scaled = new Scale(new Vector3(1f, flip, 1f));
            if (token.style.scale.value != scaled) token.style.scale = scaled;
        }

        void Draw(float dt, Vector2? pointer)
        {
            float side = world.size * zoom;
            Vector2 origin = ToScreen(0f, 0f);
            var paper = new Rect(origin.x - side * 0.5f, origin.y - side * 0.5f, side, side);
            sheet.PlaceMoving(paper);
            var target = paper;
            if (following || zoom != zoomTo)
            {
                Vector2 center = ZoomCenter(zoomTo);
                target = PaperAt(zoomTo, center.x, center.y);
                if (following && pointer.HasValue)
                {
                    Vector2 middle = center / world.size;
                    pointer = target.center + new Vector2(middle.x, -middle.y) * target.width;
                }
            }
            tiles.Draw(paper, target, ScreenArea, pointer);
            // the table round it: not seen once the sheet is over the whole screen
            float tall = side / CareerCabin.PaperOnTable;
            var lies = new Rect(origin.x - tall * CareerCabin.TableWide * 0.5f, origin.y - tall * 0.5f, tall * CareerCabin.TableWide, tall);
            bool bare = origin.x - side * 0.5f > 0f || origin.y - side * 0.5f > 0f || origin.x + side * 0.5f < Screen.width || origin.y + side * 0.5f < Screen.height;
            table.Show(bare);
            if (bare) table.PlaceMoving(lies);
            marks.Move(origin.x, origin.y);   // not to whole pixels: the names would jump against the picture
            if (laidZoom != zoom) { laidZoom = zoom; Lay(); }

            float hour = (float)career.Hour;
            cabin.Tick(career.Climate, Sailing, dt);
            light.Picture(cabin.Draw(hour, lies, bare));
            light.style.backgroundColor = cabin.Tint;
            DrawDial(hour, dt);
            float ship = ShipSide;
            ink.Clear();
            if (way != null)
            {
                float pen = ship / ShipUsual;   // the way grows as she does
                float dash = 11f * pen, gap = 7f * pen, wide = Mathf.Max(2f, 3f * pen);
                // counted from the end: the dashes stay where they are while she sails over them
                float phase = 0f;
                for (int i = way.Count - 1; i >= next; i--)
                {
                    Vector2 a = ToScreen(way[i].x, way[i].z), b = i > next ? ToScreen(way[i - 1].x, way[i - 1].z) : ToScreen((float)career.x, (float)career.z);
                    phase = Dashes(a, b, dash, gap, wide, phase);
                }
                foreach (var stop in stops)
                {
                    Vector2 to = ToScreen(way[stop.at].x, way[stop.at].z);
                    float arm = 11f * pen * 0.7071f;
                    ink.Stroke(to - new Vector2(arm, arm), to + new Vector2(arm, arm), 4f * pen, RedInk);
                    ink.Stroke(to - new Vector2(arm, -arm), to + new Vector2(arm, -arm), 4f * pen, RedInk);
                }
            }
            Vector2 s = ToScreen((float)career.x, (float)career.z);
            DrawWind(s, ship, dt);
            DrawShip(s, ship, dt);
            DrawScale();
            ink.Done();

            cross.Show(PadInput.UsingPad);
        }

        float Dashes(Vector2 a, Vector2 b, float dash, float gap, float wide, float phase)
        {
            float length = (b - a).magnitude, period = dash + gap;
            if (length < 0.01f) return phase;
            Vector2 d = (b - a) / length;
            for (float t = -phase; t < length; t += period)
            {
                float from = Mathf.Max(0f, t), to = Mathf.Min(length, t + dash);
                if (to <= from) continue;
                Vector2 m = a + d * ((from + to) * 0.5f);
                if (m.x < -20f || m.y < -20f || m.x > Screen.width + 20f || m.y > Screen.height + 20f) continue;
                ink.Stroke(a + d * from, a + d * to, wide, RedInk);
            }
            return (phase + length) % period;
        }

        void DrawScale()
        {
            float km = 1f;
            foreach (float k in new[] { 1f, 2f, 5f, 10f, 20f, 50f }) if (k * 1000f * zoom <= 260f * u) km = k;
            float w = Mathf.Round(km * 1000f * zoom), x = Mathf.Round(Screen.width - 40f * u - w), y = Mathf.Round(Screen.height - 44f * u), h = Mathf.Round(7f * u);
            ink.Fill(x - 14f * u, y - 34f * u, w + 28f * u, 54f * u, new Color(Paper.r, Paper.g, Paper.b, 0.85f));
            for (int q = 0; q < 4; q++) ink.Fill(x + w * q / 4f, y, w / 4f, h, q % 2 == 0 ? Ink : new Color(0.8f, 0.7f, 0.5f));
            scaleText.Set($"{km:0} км", Ink);
            scaleText.Place(x - 20f * u, y - 30f * u, w + 40f * u, 28f * u);
        }

        /// <summary>The names' places at this zoom: those that would lie on others are not shown. Ports first, then the
        /// archipelagos, then the islands from the largest.</summary>
        void Lay()
        {
            taken.Clear();
            float dialHalf = rose.radius * zoom * CareerDial.Half;   // no name on the dial or the day under it
            taken.Add(new Rect(rose.x * zoom - dialHalf, -rose.z * zoom - dialHalf, dialHalf * 2f, dialHalf * 2.35f));
            float s = PinScale, flagW = FlagW * s, flagH = FlagH * s, flagUp = FlagUp * s;
            var grown = new Scale(new Vector2(s, s));
            foreach (var m in names)
                if (m.port != null)
                {
                    float px = Mathf.Round(m.x * zoom), py = Mathf.Round(-m.z * zoom);
                    var f = new Rect(px + FlagX * s, py - flagUp - flagH, flagW, flagH);
                    m.pin.Place(px - PinLeft, py - PinTop, pinPicture.width, pinPicture.height);
                    m.pin.style.scale = grown;
                    taken.Add(f);
                }
            foreach (var m in names)
            {
                float x = m.x * zoom, y = -m.z * zoom;
                var r = m.port != null ? new Rect(x + flagW + 5f * u, y - flagUp - flagH * 0.5f - m.height * 0.5f, m.width, m.height)
                    : new Rect(x - m.width * 0.5f, m.below > 0f ? y + 2f * u : y - m.height * 0.5f, m.width, m.height);
                bool shown = zoom >= m.from;
                for (int i = 0; shown && i < taken.Count; i++) shown = !taken[i].Overlaps(r);
                m.label.Show(shown);
                if (!shown) continue;
                taken.Add(r);
                m.label.Place(Mathf.Round(r.x), Mathf.Round(r.y), Mathf.Round(r.width), Mathf.Round(r.height));
            }
        }

        static string Far(float m, float days) => $"{m / 1000f:0} км, {days:0.0} дн.";

        void Tell(Vector2 at, Port over)
        {
            string text;
            Color color = Color.white;
            if (NotSaved) { text = "Не вдалося зберегти кар'єру"; color = new Color(1f, 0.55f, 0.45f); }
            else if (way != null)
            {
                CountDays();
                float first = left;
                for (int i = 1; i < stops.Count; i++) first -= stops[i].leg;
                var goal = stops[0].port;
                text = (goal != null ? $"До порту {goal.name}: " : "До цілі: ") + Far(first, daysFirst);
                if (stops.Count > 1) text += $"  ·  усього {Far(left, daysAll)}";
            }
            else if ((plotting != null && !stale) || orders.Count > 0) text = "Прокладаю курс…";
            else if (charting != null) text = "Готую навігацію…";
            else if (sea == null) text = "Не вдалося підготувати навігацію";
            else if (note.Length > 0) text = note;
            else
            {
                var here = Here();
                text = here != null ? $"Порт {here.name}, {Owner(here)}" : "Вибери, куди плисти";
            }
            status.Set(Paused && !NotSaved ? "Пауза  ·  " + text : text, color);

            tipBox.Show(over != null);
            if (over == null) return;
            string what = $"{over.name}, {Owner(over)}";
            tip.Set(what, Color.white);
            float w = Mathf.Round(Ui.TextWidth(what, Mathf.RoundToInt(17f * u), false) + 24f * u), h = Mathf.Round(32f * u);
            if (PadInput.UsingPad) at = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            tipBox.PlaceMoving(new Rect(Mathf.Min(at.x + 18f * u, Screen.width - w), Mathf.Min(at.y + 18f * u, Screen.height - h), w, h));
            tip.Place(0f, 0f, w, h);
        }
    }
}
