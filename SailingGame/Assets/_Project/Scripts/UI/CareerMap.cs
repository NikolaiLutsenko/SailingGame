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

        static readonly Color Ink = new Color(0.23f, 0.13f, 0.06f), RedInk = new Color(0.6f, 0.1f, 0.06f), TrackInk = new Color(0.6f, 0.1f, 0.06f, 0.55f), RoundInk = new Color(0.07f, 0.2f, 0.45f), Paper = new Color(0.93f, 0.85f, 0.68f);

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
        Task<(WorldPlaces places, List<(Faction who, CareerLine line)> borders)> placing;
        WorldPlaces places;      // null: could not be worked out
        List<(Faction who, CareerLine line)> borders;   // of whose waters they are
        WorldPlaces.Strait overStrait;   // under the mouse
        WorldPlaces.Fort overFort;

        // the voyage
        readonly CareerCourse course;
        List<(float x, float z)> way => course.Way;
        float depth;             // she grounds in less water, m
        float bow = float.NaN;   // the figurine's, eased: she goes about, not jumps
        int round = -1;          // the way round a shut strait under the mouse
        float daysFirst, daysAll, nextDays;   // to the first stop and to the end, in the wind of now; counted 4 times a second
        int daysPoints, daysStops;
        /// <summary>A place on the way she was told to sail to.</summary>
        struct Stop
        {
            public Port port;    // null = open sea
            public int at;       // its point of the way
        }
        readonly List<Stop> stops = new List<Stop>();   // still ahead
        readonly List<int> stopsAt = new List<int>();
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
        Image token;
        static readonly Color BankInk = new Color(0.07f, 0.23f, 0.28f, 0.8f), FairwayInk = new Color(0.07f, 0.23f, 0.28f);
        static Texture2D shipPicture, blot;
        static readonly Texture2D[] pins = new Texture2D[3];   // by PinHead
        static readonly Dictionary<Faction, Texture2D> fortPictures = new Dictionary<Faction, Texture2D>();
        static WorldData fortsOf;   // an empire's colour is its world's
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
        int laidFor;             // the ports she was bound for then

        sealed class Mark
        {
            public Label label;
            public float x, z;       // world m
            public float below;      // the label hangs this far under the point, m (an island's southern shore)
            public float width, height;   // of the text, px
            public float from;       // shown from this zoom, px per m
            public Port port;
            public WorldPlaces.Fort fort;
            public WorldPlaces.Strait strait;
            public CareerLine fairway;
            public VisualElement pin;
            public float grow = 1f, pinFrom;   // the pin's size beside a great port's; it is shown from this zoom
            public float turn;       // of the name, degrees clockwise
            // how far each is in sight, 0..1 (Ease); −1: not laid yet
            public bool nameWanted, pinWanted;
            public float nameSeen = -1f, pinSeen = -1f, drawn, told;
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
            course = new CareerCourse(career, Faster, DaySeconds);
            since = Time.realtimeSinceStartup;
            cx = (float)career.x;
            cz = (float)career.z;
            painting = CareerChartMaker.Want(world, out var cacheFile);
            float start = StartZoom;
            _ = CareerChartTiles.WarmStart(cacheFile, PaperAt(start, cx, cz), ScreenArea, world.size);
            charting = Chart();
            placing = Task.Run(() => { var p = WorldPlaces.Of(world); return (p, p.borders.ConvertAll(b => ((Faction)(b.who - 1), new CareerLine(b.line, true, 2)))); });
        }

        /// <summary>The sea as it is for the active ship: her shoals by her draught.</summary>
        Task<WorldRoute> Chart()
        {
            var w = world;
            float depth = this.depth = ShipCard.Find(career.ActiveShip.shipClass)?.safeDepth ?? 0f;
            return Task.Run(() => new WorldRoute(w, depth));
        }

        /// <summary>The career has another ship: the old one's course is over, the next waits for the new one's shoals.</summary>
        internal void ShipChanged()
        {
            Forget();
            course.ShipChanged();
            sea = null;
            charting = Chart();
        }

        public void Dispose()
        {
            course.Clear();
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
            if (Ready || Failed || !painting.IsCompleted || !placing.IsCompleted) return false;
            if (painting.Status != TaskStatus.RanToCompletion)
            {
                if (painting.IsFaulted) Debug.LogException(painting.Exception);
                CareerChartMaker.Release(world);
                Failed = true;
                return false;
            }
            if (placing.IsFaulted) Debug.LogException(placing.Exception);
            else
            {
                places = placing.Result.places;
                borders = placing.Result.borders;
            }
            placing = null;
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

        readonly struct Hand
        {
            public readonly UiTheme.CartographicFont font;
            public readonly float pen;
            public readonly Color ink;

            public Hand(UiTheme.CartographicFont font, float pen, Color ink)
            {
                this.font = font;
                this.pen = pen;
                this.ink = ink;
            }
        }

        /// <summary>The lands as the old map has them, with flourishes; the ports as if somebody wrote them in by hand.</summary>
        static readonly Hand Script = new Hand(UiTheme.CareerLandFont, 0.035f, new Color(74f / 255f, 47f / 255f, 27f / 255f)),   // the coasts' ink (WorldMapPainter)
            Written = new Hand(UiTheme.CareerPortFont, 0f, new Color(0.04f, 0.09f, 0.30f)),
            Waterway = new Hand(UiTheme.CareerLandFont, 0.035f, new Color(0.07f, 0.21f, 0.36f));

        Label Name(VisualElement parent, string text, int size, Hand hand)
        {
            int px = Mathf.Max(8, Mathf.RoundToInt(size * u));
            var l = Ui.Text(parent, px, false, TextAnchor.MiddleCenter);
            hand.font.Apply(l);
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
            eased = false;
            circles.Clear();
            names.Clear();
            float min = Screen.height * 0.98f / world.size;   // the sheet fills the screen's height: the names are counted from it
            if (zoom <= 0f) zoom = zoomTo = StartZoom;
            zoom = Mathf.Clamp(zoom, MinZoom, MaxZoom);
            zoomTo = Mathf.Clamp(zoomTo, MinZoom, MaxZoom);

            if (pinFor != u || pins[0] == null)
            {
                for (int k = 0; k < pins.Length; k++) { if (pins[k] != null) UnityEngine.Object.Destroy(pins[k]); pins[k] = PaintPin((PinHead)k); }
            }
            if (pinFor != u || fortsOf != world)
            {
                foreach (var t in fortPictures.Values) UnityEngine.Object.Destroy(t);
                fortPictures.Clear();
                fortsOf = world;
            }
            pinFor = u;
            view = Ui.Box(root, null, "Map");
            view.Place(0f, 0f, Screen.width, Screen.height);
            view.style.overflow = Overflow.Hidden;
            // the hints (only before an element is in the panel): moved by the graphics card, nothing laid out or built anew
            tiles.Attach(view, picture);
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
                // the smaller ones come nearer by; a world of version 1 knows no sizes
                var m = Add(p.name, p.role == 1 ? 20 : 23, p.site.x, p.site.z, 0f, p.role == 3 ? 0f : p.role == 1 ? min * 3f : min * 1.5f, Written);
                m.port = p;
                m.pinFrom = p.role == 1 ? min * 2f : p.role == 2 ? min * 1.3f : 0f;
                m.grow = p.role == 1 ? 0.62f : p.role == 2 ? 0.8f : 1f;
                m.pin = Ui.Picture(marks, pins[(int)(p.role == 0 ? PinHead.Ball : p.place == PortPlace.City ? PinHead.Star : p.place == PortPlace.Mine ? PinHead.Picks : PinHead.Ball)]);
                var cloth = Ui.Picture(m.pin, ShipPennants.EnsignPicture(p.firstOwner));
                cloth.Place(PinLeft + FlagX + PinEdge, PinTop - FlagUp - FlagH + PinEdge, FlagW - 2f * PinEdge, FlagH - 2f * PinEdge);
                m.pin.style.transformOrigin = new TransformOrigin(PinLeft, PinTop);   // its point stays in its place
            }
            if (places != null)
            {
                foreach (var s in places.straits)
                {
                    if (s.hidden) continue;   // no chart shows it
                    var m = Add(s.name, s.gateway ? 26 : 21, s.x, s.z, 0f, s.gateway ? 0f : s.wide > 3000f ? min * 2.5f : min * 5f, Waterway);
                    m.strait = s;
                    if (s.fairway.Count > 1) m.fairway = new CareerLine(s.fairway, false);
                    float turn = Mathf.Atan2(s.one.z - s.other.z, s.other.x - s.one.x) * Mathf.Rad2Deg;   // along the water, never upside down
                    m.turn = turn > 90f ? turn - 180f : turn < -90f ? turn + 180f : turn;
                    m.label.style.rotate = new Rotate(new Angle(m.turn, AngleUnit.Degree));
                }
                foreach (var f in places.forts)
                {
                    var m = Add(f.name, 20, f.x, f.z, 0f, min * 5f, Written);
                    m.fort = f;
                    m.pinFrom = min * 1.5f;
                    if (!fortPictures.TryGetValue(f.owner, out var plan)) fortPictures[f.owner] = plan = PaintFort(CareerInk.Of(world, f.owner));
                    m.pin = Ui.Picture(marks, plan);
                }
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
                var m = new Mark { label = l, x = x, z = z, below = below, from = from, width = hand.font.Width(text, Mathf.RoundToInt(size * u)) + size * u * 0.6f, height = size * u * 1.5f };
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
        Texture2D PaintPin(PinHead head)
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
                if (head == PinHead.Star)
                {
                    float deep = CareerInk.Star(x / (6f * u), (y - top) / (6f * u), 5, 0.5f);
                    return deep < 0f ? c : deep < 0.16f ? new Color(Ink.r, Ink.g, Ink.b, 1f) : Gold;
                }
                if (head == PinHead.Picks)
                {
                    float px1 = x / (6f * u), py1 = (y - top) / (6f * u), a = Mathf.Abs(px1), far = Mathf.Sqrt(px1 * px1 + (py1 + 0.35f) * (py1 + 0.35f));
                    bool haft = Mathf.Abs(a - Mathf.Abs(py1)) < 0.16f && a < 0.72f, iron = Mathf.Abs(far - 1f) < 0.17f && py1 > 0.1f;   // two crossed, their irons one arc
                    return iron ? new Color(0.24f, 0.22f, 0.20f) : haft ? Gold : c;
                }
                return Over(c, Ball(x / ball, (y - top) / ball));
            });
        }

        /// <summary>A port's pin has a brass ball for a head, the great city's a star, the gold mine's crossed picks.</summary>
        enum PinHead { Ball, Star, Picks }
        static readonly Color Gold = new Color(0.93f, 0.70f, 0.26f);

        // a fort's plan, px at its largest
        float FortHalf => Mathf.Round(12f * PinU);

        /// <summary>A fort from above, as engineers drew them: a star of bastions in ink, in its holder's colour, a yard in the middle.</summary>
        Texture2D PaintFort(Color holder)
        {
            float half = FortHalf, pen = 1.5f * PinU / half;
            var ink = new Color(Ink.r, Ink.g, Ink.b, 1f);
            return PaintSmall("Career fort", Mathf.RoundToInt(2f * half), Mathf.RoundToInt(2f * half), (px, py) =>
            {
                float x = px / half - 1f, y = py / half - 1f, deep = CareerInk.Star(x, y, 5, 0.58f), yard = Mathf.Sqrt(x * x + y * y);
                return deep < 0f ? Color.clear : deep < pen || Mathf.Abs(yard - 0.26f) < pen * 0.4f ? ink : yard < 0.26f ? Paper : Color.Lerp(holder, Paper, 0.15f);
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
            stopsAt.Clear();
            foreach (var s in stops) stopsAt.Add(s.at);
            course.Tick(sea, depth, stopsAt, stops.Count > 0 && stops[0].port != null, Speeds[speed]);
            Port over = null;
            WantsIsland = false;
            if (active) { Sail(dt); over = Look(at, free, dt); } else held = dragging = false;
            overPort = over;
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
                overStrait = null; overFort = null;
                if (free && !dragging) { over = PortAt(at); if (over == null) PlaceAt(at); }
                round = free && !dragging && over == null ? RoundAt(at) : -1;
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
                overStrait = null; overFort = null;
                if (over == null) PlaceAt(middle);
                round = over == null ? RoundAt(middle) : -1;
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
            foreach (var m in names)
            {
                if (m.port == null || !PinShown(m)) continue;
                float s = PinScale * m.grow, w = FlagW * s, h = FlagH * s, up = FlagUp * s;
                Vector2 p = ToScreen(m.x, m.z);
                var r = new Rect(p.x - 7f * u, p.y - h - up - 2f * u, w + 14f * u, h + up + 9f * u);
                if (r.Contains(at)) return m.port;
            }
            return null;
        }

        /// <summary>The fort or the strait there, for the hint.</summary>
        void PlaceAt(Vector2 at)
        {
            if (places == null) return;
            foreach (var m in names)
                if (m.fort != null && PinShown(m) && (ToScreen(m.x, m.z) - at).magnitude < FortHalf * PinScale + 3f * u) { overFort = m.fort; return; }
            foreach (var m in names)
            {
                if (m.strait == null || zoom < m.from) continue;
                var s = m.strait;
                if ((ToScreen(s.x, s.z) - at).magnitude < Mathf.Max(14f * u, s.wide * 0.5f * zoom) || In(s.one) || In(s.other)) { overStrait = s; return; }
            }
            bool In(WorldPlaces.Mouth e) => (ToScreen(e.x, e.z) - at).magnitude < e.radius * zoom;
        }

        /// <summary>A pin is shown from its own zoom on; where she is bound for, always.</summary>
        bool PinShown(Mark m)
        {
            if (zoom >= m.pinFrom) return true;
            foreach (var s in stops) if (s.port != null && s.port == m.port) return true;
            return false;
        }

        // ------------------------------------------------------------------ the voyage

        // ------------------------------------------------------------------ the island near by (M22.9)

        /// <summary>The island she can go up to; −1: none, the open sea.</summary>
        public int Near { get; private set; } = -1;
        /// <summary>Whose the port is, for the player: a country's name or the faction's own (#364).</summary>
        string Owner(Port p) => world.version < 2 || p.faction == Faction.FirstEmpire || p.faction == Faction.SecondEmpire ? ShipCard.NationName(p.firstOwner) : Owner(p.faction);
        string Owner(Faction who) => who switch
        {
            Faction.NewWorld => "Міста Нового Світу",
            Faction.FreeHavens => "Вільні гавані",
            Faction.Company => "Торгова компанія",
            Faction.Natives => "місцева громада",
            _ => ShipCard.NationName(CareerInk.NationOf(world, who)),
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
            if (way != null && !Paused && course.Ready)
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
            course.Clear();
            stops.Clear();
            round = -1;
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
                course.Cut(end);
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
            course.Refit();
            bow = float.NaN;
            returned = Time.frameCount;
            following = true;
            cx = (float)career.x;
            cz = (float)career.z;
            nextLook = 0f;
        }

        /// <summary>The way round the shut strait under the pointer; −1: none.</summary>
        int RoundAt(Vector2 at)
        {
            int best = -1;
            float near = Sq(12f * u, 0f);
            for (int k = 0; k < course.Detours.Count; k++)
            {
                var line = course.Detours[k].way;
                for (int i = 1; i < line.Count; i++)
                {
                    Vector2 a = ToScreen(line[i - 1].x, line[i - 1].z), d = ToScreen(line[i].x, line[i].z) - a;
                    float off = (at - a - d * Mathf.Clamp01(Vector2.Dot(at - a, d) / Mathf.Max(d.sqrMagnitude, 1e-3f))).sqrMagnitude;
                    if (off < near) { near = off; best = k; }
                }
            }
            return best;
        }

        /// <summary>She goes round the strait this way; her further places stay.</summary>
        void GoRound(int which)
        {
            int moved = course.Take(course.Detours[which], stops[0].at);
            for (int i = 0; i < stops.Count; i++) { var s = stops[i]; s.at += moved; stops[i] = s; }
            round = -1;
            nextDays = 0f;
        }

        /// <summary>A click: she sails there instead of her old way; <paramref name="append"/> — after its end.</summary>
        void SailTo(Vector2 at, Port port, bool append)
        {
            if (sea == null && charting == null) return;
            if (!append && round >= 0 && round < course.Detours.Count) { GoRound(round); return; }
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
                lock (route)   // a way round a strait may be looked for on it still
                {
                    var found = route.Find(x, z, to.x, to.y, open: port == null);
                    return (found, found != null ? route.OverShoals(found) : 0f);
                }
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
                stops.Clear();
            }
            for (int i = 1; i < found.Count; i++) length += Mathf.Sqrt(Sq(found[i].x - found[i - 1].x, found[i].z - found[i - 1].z));
            if (length < 1f) return;   // she is there already
            if (way != null) course.Append(found);
            else
            {
                if (length > 1f && (found[0].x != (float)career.x || found[0].z != (float)career.z)) found.Insert(0, ((float)career.x, (float)career.z));
                course.Set(found);
            }
            stops.Add(new Stop { port = plottingTo, at = way.Count - 1 });
        }

        static float Sq(float x, float z) => x * x + z * z;

        void CountDays()
        {
            if (Time.unscaledTime < nextDays && daysPoints == way.Count && daysStops == stops.Count) return;
            nextDays = Time.unscaledTime + 0.25f;
            daysPoints = way.Count;
            daysStops = stops.Count;
            daysFirst = course.Time(-1, stops[0].at) / DaySeconds;
            daysAll = daysFirst + course.Time(stops[0].at, way.Count - 1) / DaySeconds;
        }

        void Sail(float dt)
        {
            if (!Sailing) return;
            bool waited = course.Waiting;
            bool come = course.Sail(dt * Speeds[speed]);   // the time goes evenly, the wind makes the way longer or shorter
            while (stops.Count > 1 && course.At(stops[0].at) <= course.Along + 1f)
            {
                int gone = stops[0].at;
                course.Passed(gone);
                stops.RemoveAt(0);
                for (int i = 0; i < stops.Count; i++) { var s = stops[i]; s.at -= gone; stops[i] = s; }
                nextDays = 0f;
            }
            if (course.Waiting && !waited) Save();
            if (!come) return;
            course.Clear();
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
            float pace = Sailing ? 60f * Mathf.Sqrt(Speeds[speed]) : 360f;
            bow = float.IsNaN(bow) ? career.heading : Mathf.MoveTowardsAngle(bow, career.heading, pace * dt);
            float east = Mathf.Sin(bow * Mathf.Deg2Rad);
            if (Mathf.Abs(east) > 0.12f || !shipTurned) flipped = east < 0f;   // 7° over north or south first: no tumbling there
            float want = flipped ? -1f : 1f;
            flip = shipTurned ? Mathf.MoveTowards(flip, want, 7f * dt) : want;
            shipTurned = true;
            float w = ship * 1.6f * 512f / 472f, h = w * shipPicture.height / shipPicture.width, turn = bow - 90f;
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
            int bound = 0;
            foreach (var stop in stops) bound = bound * 97 + (stop.port != null ? stop.port.id + 1 : 0);
            if (laidZoom != zoom || laidFor != bound) { laidZoom = zoom; laidFor = bound; Lay(); }
            Ease(dt);

            float hour = (float)career.Hour;
            cabin.Tick(career.Climate, Sailing, dt);
            UiKit.CartographicLighting(light, cabin.Draw(hour, lies, bare), cabin.Tint);
            DrawDial(hour, dt);
            float ship = ShipSide;
            ink.Clear();
            DrawPlaces();
            if (way != null)
            {
                float pen = ship / ShipUsual;   // the way grows as she does
                float dash = 11f * pen, gap = 7f * pen, wide = Mathf.Max(2f, 3f * pen);
                // counted from the end: the dashes stay where they are while she sails over them
                float phase = 0f;
                var abeam = course.Abeam;
                for (int i = way.Count - 1; i >= course.Next; i--)
                {
                    Vector2 a = ToScreen(way[i].x, way[i].z), b = i > course.Next ? ToScreen(way[i - 1].x, way[i - 1].z) : ToScreen(abeam.x, abeam.z);
                    phase = Dashes(a, b, dash, gap, wide, phase, RedInk);
                }
                // how she sails it in this wind, half a day ahead, thin
                DrawTrack(Mathf.Max(1f, 1.3f * pen));
                for (int k = 0; k < course.Detours.Count; k++)
                {
                    var line = course.Detours[k].way;
                    float along = 0f;
                    for (int i = line.Count - 1; i > 0; i--)
                        along = Dashes(ToScreen(line[i].x, line[i].z), ToScreen(line[i - 1].x, line[i - 1].z), dash, gap, k == round ? wide * 1.8f : wide, along, RoundInk);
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

        /// <summary>Whose waters: dashes along their edges, each holder's on its own side. The straits' deep ways, seen from afar too: thick in a
        /// deep one, thin in a middling one, dots in a small one; near by the deep water's edges. The circles before them,
        /// whence ships catch those who go in, dashed round a light wash; round the fort under the mouse, how far its guns reach.</summary>
        void DrawPlaces()
        {
            if (places == null) return;
            rings.Clear();
            var world0 = ToScreen(0f, 0f);
            foreach (var (who, edge) in borders) edge.Draw(ink, world0, zoom, 1.9f * u, 14f * u, 0.64f, 1.5f * u, CareerInk.Of(world, who));
            foreach (var m in names)
            {
                // where the port is shut in: under the mouse or bound for
                if (m.port != null && m.told > 0f && places.blockades.TryGetValue(m.port.id, out var shut))
                    foreach (var e in shut.circles)
                        rings[e] = rings.TryGetValue(e, out var other) ? (Mathf.Max(other.alpha, m.told), Mathf.Max(other.told, m.told)) : (m.told, m.told);
                if (m.fort != null && m.told > 0f) Ring(new WorldPlaces.Mouth { x = m.fort.x, z = m.fort.z, radius = WorldPlaces.FortReach, owner = m.fort.owner }, m.told, m.told);
                if (m.fairway != null)
                {
                    bool small = m.strait.depth < WorldPlaces.Middling, deep = m.strait.depth >= WorldPlaces.Deep;
                    m.fairway.Draw(ink, world0, zoom, 0f, small ? 4.5f * u : 0f, 0.5f, (deep ? 2.8f : small ? 2f : 1.4f) * u, FairwayInk);
                }
                if (m.strait == null || m.drawn <= 0f) continue;
                var s = m.strait;
                // one circle may be before two straits
                foreach (var e in new[] { s.one, s.other })
                    rings[e] = rings.TryGetValue(e, out var had) ? (Mathf.Max(had.alpha, m.drawn), Mathf.Max(had.told, m.told)) : (m.drawn, m.told);
                var mid = ToScreen(s.x, s.z);
                float room = 4f * (s.one.radius + s.other.radius) * zoom;
                if (mid.x < -room || mid.y < -room || mid.x > Screen.width + room || mid.y > Screen.height + room) continue;
                var c = BankInk;
                c.a *= m.drawn * Mathf.InverseLerp(14f * u, 24f * u, Mathf.Min(s.one.radius, s.other.radius) * zoom);
                if (c.a <= 0f) continue;
                foreach (var bank in s.banks)
                {
                    line.Clear(); press.Clear();
                    float along = 0f;
                    for (int k = 0; k < bank.Count; k++)
                    {
                        var p = ToScreen(bank[k].x, bank[k].z);
                        if (line.Count > 0)
                        {
                            float step = (p - line[line.Count - 1]).magnitude;
                            if (step < 2f && k < bank.Count - 1) continue;
                            along += step;
                        }
                        line.Add(p);
                        press.Add(CareerInk.Press(along / u, bank[0].x * 0.001f) * Mathf.Clamp01(0.3f + Mathf.Min(k, bank.Count - 1 - k) * 0.25f));   // the pen is set down and lifted
                    }
                    ink.Line(line, press, u, c);
                }
            }
            foreach (var e in rings) Ring(e.Key, e.Value.alpha, e.Value.told);

            void Ring(WorldPlaces.Mouth e, float alpha, float told)
            {
                var mid = ToScreen(e.x, e.z);
                float r = e.radius * zoom;
                if (mid.x < -r || mid.y < -r || mid.x > Screen.width + r || mid.y > Screen.height + r) return;
                Color wash = CareerInk.Of(world, e.owner), pencil = wash;
                wash.a = alpha * Mathf.Lerp(0.24f, 0.42f, told);
                pencil.a = alpha;
                float seed = e.x * 0.0013f + e.z * 0.0007f;
                ink.Turned(mid, 2f * r, seed * 360f, blot ??= PaintSmall("Career blot", 192, 192, (x, y) => CareerInk.Blot(x / 96f - 1f, y / 96f - 1f)), wash);
                if (!circles.TryGetValue((e.x, e.z, e.radius), out var circle)) circles[(e.x, e.z, e.radius)] = circle = CareerLine.Circle(e.x, e.z, e.radius);
                circle.Draw(ink, ToScreen(0f, 0f), zoom, 0f, 8f * u, 0.58f, Mathf.Lerp(1.2f, 2f, told) * u, pencil);
            }
        }
        readonly Dictionary<(float x, float z, float radius), CareerLine> circles = new Dictionary<(float x, float z, float radius), CareerLine>();
        readonly Dictionary<WorldPlaces.Mouth, (float alpha, float told)> rings = new Dictionary<WorldPlaces.Mouth, (float alpha, float told)>();
        readonly List<Vector2> line = new List<Vector2>();
        readonly List<float> press = new List<float>();

        /// <summary>What comes into sight with the zoom or goes out of it does so gently; at once only when the map is opened.</summary>
        void Ease(float dt)
        {
            float by = eased ? dt / FadeTime : 1f;
            eased = true;
            foreach (var m in names)
            {
                m.nameSeen = Show(m.label, m.nameSeen, m.nameWanted);
                if (m.pin != null) m.pinSeen = Show(m.pin, m.pinSeen, m.pinWanted);
                bool told = m.strait != null && m.strait == overStrait || m.fort != null && m.fort == overFort || m.port != null && (m.port == overPort || Bound(m.port));
                m.told = Mathf.MoveTowards(m.told, told ? 1f : 0f, by);
                if (m.strait == null) continue;
                bool drawn = told || zoom >= m.from && Mathf.Min(m.strait.one.radius, m.strait.other.radius) * zoom >= 7f * u;
                m.drawn = Mathf.MoveTowards(m.drawn, drawn ? 1f : 0f, by);
            }

            float Show(VisualElement e, float seen, bool wanted)
            {
                float to = Mathf.MoveTowards(Mathf.Max(0f, seen), wanted ? 1f : 0f, by);
                if (to == seen) return seen;
                e.Show(to > 0f);
                e.style.opacity = Mathf.SmoothStep(0f, 1f, to);
                return to;
            }
        }
        bool Bound(Port p) { foreach (var s in stops) if (s.port == p) return true; return false; }
        Port overPort;
        const float FadeTime = 0.35f;   // s
        bool eased;

        /// <summary>The track's far end goes out: beyond half a day nobody knows the wind.</summary>
        void DrawTrack(float wide)
        {
            const float Out = 0.4f, Piece = 6f;   // the share of its length it goes out over; so long a piece is of one shade, px
            var corners = course.Line(out float fades);
            Vector2 a = ToScreen((float)career.x, (float)career.z), start = a;
            float total = 0f, gone = 0f;
            foreach (var c in corners) { Vector2 b = ToScreen(c.x, c.z); total += (b - a).magnitude; a = b; }
            float full = total * (1f - Out);
            a = start;
            foreach (var c in corners)
            {
                Vector2 b = ToScreen(c.x, c.z);
                float length = (b - a).magnitude, at = fades > 0f ? Mathf.Clamp(full - gone, 0f, length) : length;
                if (length > 0.01f)
                {
                    Vector2 d = (b - a) / length;
                    ink.Stroke(a, a + d * at, wide, TrackInk);
                    while (at < length)
                    {
                        float to = Mathf.Min(length, at + Piece);
                        var shade = TrackInk;
                        shade.a *= 1f - fades * Mathf.Clamp01((gone + (at + to) * 0.5f - full) / (total - full));
                        ink.Stroke(a + d * at, a + d * to, wide, shade);
                        at = to;
                    }
                }
                gone += length;
                a = b;
            }
        }

        float Dashes(Vector2 a, Vector2 b, float dash, float gap, float wide, float phase, Color color)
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
                ink.Stroke(a + d * from, a + d * to, wide, color);
            }
            return (phase + length) % period;
        }

        void DrawScale()
        {
            float km = 1f;
            foreach (float k in new[] { 1f, 2f, 5f, 10f, 20f, 50f }) if (k * 1000f * zoom <= 260f * u) km = k;
            float w = Mathf.Round(km * 1000f * zoom), x = Mathf.Round(Screen.width - 40f * u - w), y = Mathf.Round(Screen.height - 44f * u), h = Mathf.Round(7f * u);
            UiKit.CartographicScale(ink, scaleText, new Rect(x, y, w, h), u, km, Paper, Ink);
        }

        /// <summary>The names' places at this zoom: those that would lie on others are not shown. Ports first, then the
        /// archipelagos, then the islands from the largest.</summary>
        void Lay()
        {
            taken.Clear();
            float dialHalf = rose.radius * zoom * CareerDial.Half;   // no name on the dial or the day under it
            taken.Add(new Rect(rose.x * zoom - dialHalf, -rose.z * zoom - dialHalf, dialHalf * 2f, dialHalf * 2.35f));
            foreach (var m in names)
            {
                if (m.pin == null) continue;
                bool seen = PinShown(m);
                m.pinWanted = seen;
                if (!seen && m.pinSeen <= 0f) continue;
                float px = Mathf.Round(m.x * zoom), py = Mathf.Round(-m.z * zoom), s = PinScale * m.grow;
                if (m.port != null)
                {
                    var t = pins[0];
                    m.pin.Place(px - PinLeft, py - PinTop, t.width, t.height);
                    if (seen) taken.Add(new Rect(px + FlagX * s, py - (FlagUp + FlagH) * s, FlagW * s, FlagH * s));
                }
                else
                {
                    float half = FortHalf;
                    m.pin.Place(px - half, py - half, 2f * half, 2f * half);
                    if (seen) taken.Add(new Rect(px - half * s, py - half * s, 2f * half * s, 2f * half * s));
                }
                m.pin.style.scale = new Scale(new Vector2(s, s));
            }
            foreach (var m in names)
            {
                float x = m.x * zoom, y = -m.z * zoom, s = PinScale * m.grow;
                var r = m.port != null ? new Rect(x + FlagW * s + 5f * u, y - (FlagUp + FlagH * 0.5f) * s - m.height * 0.5f, m.width, m.height)
                    : m.fort != null ? new Rect(x + FortHalf * s + 3f * u, y - m.height * 0.5f, m.width, m.height)
                    : new Rect(x - m.width * 0.5f, m.below > 0f ? y + 2f * u : y - m.height * 0.5f, m.width, m.height);
                var room = r;
                if (m.turn != 0f)
                {
                    float cos = Mathf.Abs(Mathf.Cos(m.turn * Mathf.Deg2Rad)), sin = Mathf.Abs(Mathf.Sin(m.turn * Mathf.Deg2Rad));
                    float w = r.width * cos + r.height * sin, h = r.width * sin + r.height * cos;
                    room = new Rect(r.center.x - w * 0.5f, r.center.y - h * 0.5f, w, h);
                }
                bool shown = zoom >= m.from && (m.pin == null || PinShown(m)) || m.port != null && zoom < m.pinFrom && PinShown(m);   // the port she is bound for, by its name too
                for (int i = 0; shown && i < taken.Count; i++) shown = !taken[i].Overlaps(room);
                m.nameWanted = shown;
                if (shown) taken.Add(room);
                else if (m.nameSeen <= 0f) continue;   // one that goes out still moves with the rest
                m.label.Place(Mathf.Round(r.x), Mathf.Round(r.y), Mathf.Round(r.width), Mathf.Round(r.height));
            }
        }

        static string Far(float m, float days) => $"{m / 1000f:0} км, {days:0.0} дн.";

        /// <summary>«Обхід: 34 км (+12), 1,5 дн.»</summary>
        string RoundText(Detour d)
        {
            float more = (d.length - (course.At(stops[0].at) - course.Along)) / 1000f;
            return $"Обхід: {Far(d.length, d.time / DaySeconds)} ({(more >= 0f ? "+" : "−")}{Mathf.Abs(more):0} км)";
        }

        /// <summary>«·  блокада: один корабель (протока Сагамор)»</summary>
        string BlockadeText(Port p)
        {
            if (places == null || !places.blockades.TryGetValue(p.id, out var shut)) return "";
            if (shut.circles.Count == 0) return "  ·  відкритий берег, блокада лише ескадрою";
            string by = "";
            foreach (var s in shut.straits) if (!by.Contains(s.name)) by += (by.Length > 0 ? ", " : "") + s.name;
            return $"  ·  блокада: {(shut.circles.Count == 1 ? "один корабель" : "два кораблі")}{(by.Length > 0 ? $" ({by})" : "")}";
        }

        string StraitText(WorldPlaces.Strait s) => $"{s.name}, {(s.depth >= WorldPlaces.Deep ? "глибока" : s.depth >= WorldPlaces.Middling ? "середня" : "мала")}: {(s.depth > 25f ? "понад 25" : s.depth.ToString("0.0"))} м"
            + (depth <= 0f ? "" : s.depth >= depth - 0.01f ? ", пройдеш" : $", тобі треба {depth:0.0} м") + $"  ·  ширина {s.wide / 1000f:0.0} км  ·  " + (s.one.owner == s.other.owner
            ? $"обидва входи — {Owner(s.one.owner)}" : $"входи — {Owner(s.one.owner)} / {Owner(s.other.owner)}");

        void Tell(Vector2 at, Port over)
        {
            string text;
            Color color = Color.white;
            if (NotSaved) { text = "Не вдалося зберегти кар'єру"; color = new Color(1f, 0.55f, 0.45f); }
            else if (way != null)
            {
                CountDays();
                float left = course.Total - course.Along, first = course.At(stops[0].at) - course.Along;
                var goal = stops[0].port;
                text = (goal != null ? $"До порту {goal.name}: " : "До цілі: ") + Far(first, daysFirst);
                if (stops.Count > 1) text += $"  ·  усього {Far(left, daysAll)}";
                if (!course.Ready) text = "Готую корабель…";
                else if (course.Waiting)
                    text = course.Detours.Count > 0 ? "Чекає на вітер: протока попереду закрита. Синім — обхід, клацни по ньому"
                        : course.Seeking ? "Чекає на вітер: протока попереду закрита. Шукаю обхід…" : "Чекає на вітер: протока попереду закрита, обходу немає";
                else if (course.Blocked) text += "  ·  далі не пускає вітер";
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

            bool other = over == null && round >= 0 && round < course.Detours.Count;
            string told = other ? RoundText(course.Detours[round]) : over != null ? $"{over.name}, {Owner(over)}{BlockadeText(over)}"
                : overFort != null ? $"{overFort.name}, {Owner(overFort.owner)}" : overStrait != null ? StraitText(overStrait) : null;
            tipBox.Show(told != null);
            if (told == null) return;
            tip.Set(told, Color.white);
            float w = Mathf.Round(Ui.TextWidth(told, Mathf.RoundToInt(17f * u), false) + 24f * u), h = Mathf.Round(32f * u);
            if (PadInput.UsingPad) at = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            tipBox.PlaceMoving(new Rect(Mathf.Min(at.x + 18f * u, Screen.width - w), Mathf.Min(at.y + 18f * u, Screen.height - h), w, h));
            tip.Place(0f, 0f, w, h);
        }
    }
}
