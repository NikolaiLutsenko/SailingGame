using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// Procedural pictures for the pre-battle window's dials (no art assets): the 24-hour day ring, the wind scale, a
    /// soft disc for markers. Made once, kept for the game. Angles are screen angles: clockwise from the top.
    /// </summary>
    public static class DialArt
    {
        /// <summary>Ring of the day: inner and outer radius as a share of the picture's half side.</summary>
        public const float RingIn = 0.70f, RingOut = 0.97f;
        /// <summary>The wind scale: a 270° arc open at the bottom.</summary>
        public const float WindSweep = 270f;

        /// <summary>Screen angle (clockwise from the top) of a solar hour on the day ring: midnight at the bottom, noon at the top, morning on the left.</summary>
        public static float HourAngle(float hour) => Mathf.Repeat(hour / 24f * 360f + 180f, 360f);

        /// <summary>Solar hour under a screen angle of the day ring.</summary>
        public static float AngleHour(float angle) => Mathf.Repeat(angle - 180f, 360f) / 360f * 24f;

        /// <summary>Unit direction of a screen angle, in GUI coordinates (y down).</summary>
        public static Vector2 Dir(float angle)
        {
            float a = angle * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(a), -Mathf.Cos(a));
        }

        /// <summary>Screen angle (clockwise from the top, 0…360) of a GUI offset from a centre.</summary>
        public static float AngleOf(Vector2 offset) => Mathf.Repeat(Mathf.Atan2(offset.x, -offset.y) * Mathf.Rad2Deg, 360f);

        static Texture2D New(int n) => new Texture2D(n, n, TextureFormat.RGBA32, false)
        { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };

        /// <summary>Pixel loop: f(gui offset from the centre in half-sides, y down) → colour.</summary>
        static Texture2D Paint(int n, System.Func<Vector2, float, Color> f)
        {
            var t = New(n);
            var px = new Color[n * n];
            float aa = 2f / n;   // one pixel, in half-sides
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    var p = new Vector2((x + 0.5f) / n * 2f - 1f, -((y + 0.5f) / n * 2f - 1f));   // texture rows go up
                    px[y * n + x] = f(p, aa);
                }
            t.SetPixels(px);
            t.Apply(false, false);
            return t;
        }

        /// <summary>0…1 coverage of the band r0 ≤ r ≤ r1, soft over one pixel.</summary>
        static float Band(float r, float r0, float r1, float aa) =>
            Mathf.Clamp01((r - r0) / aa + 0.5f) * Mathf.Clamp01((r1 - r) / aa + 0.5f);

        static Color Over(Color under, Color c, float a)
        {
            a *= c.a;
            float outA = a + under.a * (1f - a);
            if (outA <= 0f) return new Color(0f, 0f, 0f, 0f);
            float wu = under.a * (1f - a) / outA, wc = a / outA;
            return new Color(c.r * wc + under.r * wu, c.g * wc + under.g * wu, c.b * wc + under.b * wu, outA);
        }

        /// <summary>A soft white disc (tint it with GUI.color).</summary>
        public static Texture2D Disc(int n = 64) => Paint(n, (p, aa) => new Color(1f, 1f, 1f, Band(p.magnitude, -1f, 1f - aa, aa)));

        /// <summary>
        /// The day ring: night dark blue, twilight glowing around sunrise and sunset, day blue brightest at noon; hour ticks,
        /// long ones at 0, 6, 12, 18. <paramref name="rise"/> and <paramref name="set"/> are solar hours of the battle's biome.
        /// </summary>
        public static Texture2D DayRing(float rise, float set, int n = 256)
        {
            var night = new Color(0.07f, 0.09f, 0.20f);
            var glow = new Color(0.93f, 0.52f, 0.30f);
            var day = new Color(0.36f, 0.62f, 0.86f);
            var noon = new Color(0.62f, 0.82f, 0.96f);
            var inner = new Color(0.10f, 0.11f, 0.14f, 1f);
            return Paint(n, (p, aa) =>
            {
                float r = p.magnitude;
                float hour = AngleHour(AngleOf(p));
                // light of the hour: -1 deep night … 0 at sunrise / sunset … 1 at noon
                float light;
                if (hour >= rise && hour <= set) light = Mathf.Sin(Mathf.PI * (hour - rise) / Mathf.Max(0.1f, set - rise));
                else
                {
                    float fromEdge = hour > set ? Mathf.Min(hour - set, 24f - hour + rise) : Mathf.Min(rise - hour, hour + 24f - set);
                    light = -Mathf.Clamp01(fromEdge / 2f);
                }
                Color c = light < 0f ? Color.Lerp(glow * 0.75f, night, Mathf.SmoothStep(0f, 1f, -light))
                                     : light < 0.35f ? Color.Lerp(glow, day, light / 0.35f) : Color.Lerp(day, noon, (light - 0.35f) / 0.65f);
                c.a = 1f;
                var o = Over(new Color(0, 0, 0, 0), inner, Band(r, -1f, RingIn, aa));
                o = Over(o, c, Band(r, RingIn, RingOut, aa));
                // the line between day and night ring and the inner disc
                o = Over(o, new Color(0f, 0f, 0f, 0.55f), Band(r, RingIn - 0.012f, RingIn + 0.012f, aa));
                // hour ticks on the outer edge
                float a = AngleOf(p), per = 360f / 24f;
                float off = Mathf.Abs(Mathf.Repeat(a + per * 0.5f, per) - per * 0.5f) * Mathf.Deg2Rad * r;   // distance to the nearest tick line
                int h = Mathf.RoundToInt(AngleHour(a)) % 24;
                bool major = h % 6 == 0;
                float len = major ? 0.11f : 0.05f, w = major ? 0.012f : 0.007f;
                float tick = Mathf.Clamp01((w - off) / aa + 0.5f) * Band(r, RingOut - len, RingOut, aa);
                o = Over(o, new Color(1f, 1f, 1f, major ? 0.8f : 0.45f), tick);
                return o;
            });
        }

        /// <summary>
        /// The wind scale: a 270° arc (open at the bottom) cut into <paramref name="colours"/>.Length equal segments, one
        /// per weather state, calm on the left; a thin inner arc marks <paramref name="limitFrom"/>…<paramref name="limitTo"/>
        /// (segment units: the random battle's band).
        /// </summary>
        public static Texture2D WindScale(Color[] colours, float limitFrom, float limitTo, int n = 256)
        {
            var inner = new Color(0.10f, 0.11f, 0.14f, 1f);
            int k = colours.Length;
            return Paint(n, (p, aa) =>
            {
                float r = p.magnitude;
                float a = AngleOf(p);
                float s = Mathf.Repeat(a + WindSweep * 0.5f, 360f);   // 0 at the arc's left end
                var o = Over(new Color(0, 0, 0, 0), inner, Band(r, -1f, RingIn - 0.1f, aa));
                if (s <= WindSweep)
                {
                    float u = s / WindSweep * k;
                    int i = Mathf.Min(k - 1, (int)u);
                    // a thin gap between segments (not at the arc's ends)
                    float du = Mathf.Min(i > 0 ? u - i : 99f, i < k - 1 ? i + 1 - u : 99f);
                    float edge = du * (WindSweep / k) * Mathf.Deg2Rad * r;
                    float gap = Mathf.Clamp01((edge - 0.012f) / aa + 0.5f);
                    o = Over(o, colours[i], Band(r, RingIn, RingOut, aa) * gap);
                    // the random battle's band: a thin arc inside
                    if (u >= limitFrom && u <= limitTo) o = Over(o, new Color(1f, 1f, 1f, 0.75f), Band(r, RingIn - 0.075f, RingIn - 0.04f, aa));
                }
                // round ends of the arc
                foreach (float end in new[] { -WindSweep * 0.5f, WindSweep * 0.5f })
                {
                    var c = Dir(end) * ((RingIn + RingOut) * 0.5f);
                    float d = (p - c).magnitude;
                    var col = end < 0f ? colours[0] : colours[k - 1];
                    o = Over(o, col, Band(d, -1f, (RingOut - RingIn) * 0.5f, aa));
                }
                return o;
            });
        }

        // ------------------------------------------------------------------ the weather ring (2026-12-09)

        /// <summary>The weather ring: two half arcs, each this many degrees either side of its middle (a gap at the sides).</summary>
        public const float HalfSweep = 87f;

        /// <summary>Screen angle of segment i of k: clouds on the top arc, wind on the bottom one; both left to right.</summary>
        public static float WeatherAngle(bool top, int i, int k)
        {
            float u = -HalfSweep + (i + 0.5f) * 2f * HalfSweep / k;
            return top ? u : 180f - u;
        }

        /// <summary>
        /// Segment under a screen angle, or -1: on the top arc when <paramref name="top"/>, else on the bottom one.
        /// </summary>
        public static int WeatherSegment(float angle, bool top, int k)
        {
            float u = top ? Mathf.DeltaAngle(0f, angle) : -Mathf.DeltaAngle(180f, angle);
            if (Mathf.Abs(u) > HalfSweep) return -1;
            return Mathf.Clamp((int)((u + HalfSweep) / (2f * HalfSweep) * k), 0, k - 1);
        }

        /// <summary>The weather ring's inner radius (share of the half side): thicker than the day's, the icons sit inside.</summary>
        public const float WeatherIn = 0.56f;

        /// <summary>Coverage of segment <paramref name="only"/> (−1: any) of an arc at p; seg — the segment there.</summary>
        static float SegmentCov(Vector2 p, float aa, bool top, int k, int only, out int seg, float r0 = WeatherIn, float r1 = RingOut)
        {
            float r = p.magnitude, a = AngleOf(p);
            float u = top ? Mathf.DeltaAngle(0f, a) : -Mathf.DeltaAngle(180f, a);
            seg = -1;
            if (Mathf.Abs(u) > HalfSweep + 10f) return 0f;
            float su = (u + HalfSweep) / (2f * HalfSweep) * k;   // segment units, 0 at the arc's left end
            int i = Mathf.Clamp((int)su, 0, k - 1);
            seg = i;
            if (only >= 0 && only != i) return 0f;
            float du = Mathf.Min(i > 0 ? su - i : 99f, i < k - 1 ? i + 1 - su : 99f);
            float gap = Mathf.Clamp01((du * 2f * HalfSweep / k * Mathf.Deg2Rad * r - 0.012f) / aa + 0.5f);
            float end = Mathf.Clamp01(((HalfSweep - Mathf.Abs(u)) * Mathf.Deg2Rad * r) / aa + 0.5f);   // square ends
            return Band(r, r0, r1, aa) * gap * end;
        }

        /// <summary>
        /// The weather ring: the clouds' colours on the top arc, the wind's on the bottom (each left to right), thin gaps
        /// between segments; a thin inner arc on the wind's side marks <paramref name="limitFrom"/>…<paramref name="limitTo"/>
        /// (segment units: the random battle's band); the centre a dark disc.
        /// </summary>
        public static Texture2D WeatherRing(Color[] clouds, Color[] winds, float limitFrom, float limitTo, int n = 256)
        {
            var inner = new Color(0.10f, 0.11f, 0.14f, 1f);
            return Paint(n, (p, aa) =>
            {
                float r = p.magnitude;
                var o = Over(new Color(0, 0, 0, 0), inner, Band(r, -1f, WeatherIn - 0.1f, aa));
                for (int half = 0; half < 2; half++)
                {
                    bool top = half == 0;
                    var cols = top ? clouds : winds;
                    float cov = SegmentCov(p, aa, top, cols.Length, -1, out int i);
                    if (i < 0) continue;
                    o = Over(o, cols[i], cov);
                    if (!top)
                    {
                        float a = AngleOf(p), u = -Mathf.DeltaAngle(180f, a);
                        float su = (u + HalfSweep) / (2f * HalfSweep) * cols.Length;
                        if (Mathf.Abs(u) <= HalfSweep && su >= limitFrom && su <= limitTo)
                            o = Over(o, new Color(1f, 1f, 1f, 0.75f), Band(r, WeatherIn - 0.075f, WeatherIn - 0.04f, aa));
                    }
                }
                return o;
            });
        }

        /// <summary>One segment of the weather ring in white (tint it: dim, hover, chosen).</summary>
        public static Texture2D SegmentMask(bool top, int i, int k, int n = 256) =>
            Paint(n, (p, aa) => new Color(1f, 1f, 1f, SegmentCov(p, aa, top, k, i, out _)));

        /// <summary>
        /// The chosen mark of one segment: a line along the ring's inner edge, just inside it, the segment's whole width,
        /// <paramref name="thick"/> of the half side (2026-12-10, the user: instead of the hands).
        /// </summary>
        public static Texture2D SegmentUnderline(bool top, int i, int k, float thick, int n = 256) =>
            Paint(n, (p, aa) => new Color(1f, 1f, 1f, SegmentCov(p, aa, top, k, i, out _, WeatherIn - 0.01f - thick, WeatherIn - 0.01f)));

        /// <summary>A plain cloud (white: tint it) — the ring's "random clouds".</summary>
        public static Texture2D CloudGlyph(int n = 64) =>
            Paint(n, (p, aa) => new Color(1f, 1f, 1f, Cov(SdCloud(p, new Vector2(-0.02f, 0.08f), 1.05f), aa)));

        /// <summary>The forecasts' wind: three strokes, two curled at the end (white: tint it) — the ring's "random wind".</summary>
        public static Texture2D WindGlyph(int n = 64) => Paint(n, (p, aa) =>
        {
            const float w = 0.09f;
            float d = SdSegment(p, new Vector2(-0.85f, -0.35f), new Vector2(0.35f, -0.35f), w);
            d = Mathf.Min(d, SdSegment(p, new Vector2(-0.85f, 0.05f), new Vector2(0.55f, 0.05f), w));
            d = Mathf.Min(d, SdSegment(p, new Vector2(-0.6f, 0.45f), new Vector2(0.15f, 0.45f), w));
            // the curls: half circles up from the ends of the top two strokes
            float Curl(Vector2 end, float r)
            {
                var c = end + new Vector2(0f, -r);
                float arc = Mathf.Abs(SdCircle(p, c, r)) - w;
                return p.x >= c.x || p.y <= c.y ? arc : 99f;
            }
            d = Mathf.Min(d, Curl(new Vector2(0.35f, -0.35f), 0.22f));
            d = Mathf.Min(d, Curl(new Vector2(0.55f, 0.05f), 0.25f));
            return new Color(1f, 1f, 1f, Cov(d, aa));
        });

        /// <summary>A soft white half disc, the top one or the bottom one (tint it with GUI.color).</summary>
        public static Texture2D HalfDisc(bool top, int n = 128) => Paint(n, (p, aa) =>
            new Color(1f, 1f, 1f, Band(p.magnitude, -1f, 1f - aa, aa) * Mathf.Clamp01(((top ? -p.y : p.y) - 0.02f) / aa + 0.5f)));

        // ------------------------------------------------------------------ weather icons (as on a forecast)

        static float Cov(float sdf, float aa) => Mathf.Clamp01(-sdf / aa + 0.5f);
        static float SdCircle(Vector2 p, Vector2 c, float r) => (p - c).magnitude - r;
        static float SdSegment(Vector2 p, Vector2 a, Vector2 b, float r)
        {
            Vector2 pa = p - a, ba = b - a;
            float h = Mathf.Clamp01(Vector2.Dot(pa, ba) / Vector2.Dot(ba, ba));
            return (pa - ba * h).magnitude - r;
        }

        /// <summary>A forecast's cloud (puffs on a flat bottom) at c, s wide-ish; y down.</summary>
        static float SdCloud(Vector2 p, Vector2 c, float s)
        {
            float d = SdCircle(p, c + new Vector2(0.08f, -0.14f) * s, 0.40f * s);
            d = Mathf.Min(d, SdCircle(p, c + new Vector2(-0.40f, 0.06f) * s, 0.27f * s));
            d = Mathf.Min(d, SdCircle(p, c + new Vector2(0.48f, 0.06f) * s, 0.27f * s));
            d = Mathf.Min(d, SdSegment(p, c + new Vector2(-0.40f, 0.15f) * s, c + new Vector2(0.48f, 0.15f) * s, 0.18f * s));
            return d;
        }

        static readonly Color SunCol = new Color(1f, 0.80f, 0.25f), Cut = new Color(0.10f, 0.11f, 0.14f, 1f);

        static Color Sun(Color o, Vector2 p, Vector2 c, float r, float aa)
        {
            o = Over(o, SunCol, Cov(SdCircle(p, c, r), aa));
            for (int i = 0; i < 8; i++)
            {
                var d = Dir(i * 45f + 22.5f);
                o = Over(o, SunCol, Cov(SdSegment(p, c + d * r * 1.4f, c + d * r * 1.85f, r * 0.13f), aa));
            }
            return o;
        }

        /// <summary>A cloud with a thin cut round it (the panel's colour) so it stands off what is behind; top lighter.</summary>
        static Color Cloud(Color o, Vector2 p, Vector2 c, float s, Color top, Color bottom, float aa)
        {
            float d = SdCloud(p, c, s);
            o = Over(o, Cut, Cov(d - 0.06f, aa));
            float t = Mathf.Clamp01((p.y - (c.y - 0.55f * s)) / (0.9f * s));
            return Over(o, Color.Lerp(top, bottom, t), Cov(d, aa));
        }

        /// <summary>
        /// Six cloudiness icons, clear … overcast (2026-12-09, the user): a sun; a sun with a small cloud aside; with a
        /// medium and a small one; with a dark dramatic one; almost hidden behind a cloud; a cloud without the sun.
        /// </summary>
        public static Texture2D CloudIcon(int level, int n = 96)
        {
            var white = new Color(0.97f, 0.97f, 1f);
            var whiteLow = new Color(0.80f, 0.83f, 0.88f);
            return Paint(n, (p, aa) =>
            {
                var o = new Color(0, 0, 0, 0);
                switch (level)
                {
                    case 0: o = Sun(o, p, Vector2.zero, 0.42f, aa); break;
                    case 1:
                        o = Sun(o, p, new Vector2(-0.14f, -0.14f), 0.38f, aa);
                        o = Cloud(o, p, new Vector2(0.45f, 0.50f), 0.42f, white, whiteLow, aa);
                        break;
                    case 2:
                        o = Sun(o, p, new Vector2(-0.30f, -0.30f), 0.32f, aa);
                        o = Cloud(o, p, new Vector2(0.58f, -0.42f), 0.30f, white, whiteLow, aa);
                        o = Cloud(o, p, new Vector2(0.10f, 0.32f), 0.62f, white, whiteLow, aa);
                        break;
                    case 3:
                        o = Sun(o, p, new Vector2(-0.50f, -0.08f), 0.25f, aa);
                        // a tall dark one: a tower with a flat anvil on top (sharp ends), lit on top, near black below
                        {
                            float d = Mathf.Min(SdCloud(p, new Vector2(0.10f, 0.36f), 0.78f), Anvil(p));
                            o = Over(o, Cut, Cov(d - 0.06f, aa));
                            float t = Mathf.Clamp01((p.y + 0.6f) / 1.3f);
                            o = Over(o, Color.Lerp(new Color(0.62f, 0.64f, 0.72f), new Color(0.20f, 0.21f, 0.27f), t), Cov(d, aa));
                        }
                        break;
                    case 4:
                        o = Sun(o, p, new Vector2(-0.28f, -0.32f), 0.34f, aa);
                        o = Cloud(o, p, new Vector2(0.08f, 0.16f), 0.86f, new Color(0.86f, 0.88f, 0.92f), new Color(0.58f, 0.61f, 0.67f), aa);
                        break;
                    default:
                        o = Cloud(o, p, new Vector2(-0.22f, -0.18f), 0.60f, new Color(0.66f, 0.68f, 0.73f), new Color(0.48f, 0.50f, 0.56f), aa);
                        o = Cloud(o, p, new Vector2(0.12f, 0.20f), 0.78f, new Color(0.86f, 0.88f, 0.92f), new Color(0.62f, 0.65f, 0.71f), aa);
                        break;
                }
                return o;
            });
        }

        /// <summary>
        /// The wind's icons, weakest to strongest of <paramref name="k"/> (2026-12-09, the user: the barbs did not fit):
        /// the first — near calm, a smooth wave; then an arrow with 1, 2, 3 ticks on its tail; the last but one — an
        /// arrow with an exclamation mark; the last — the hurricane sign (a disc with two arms).
        /// Coloured: draw untinted.
        /// </summary>
        public static Texture2D WindIcon(int i, int k, int n = 96)
        {
            var ink = new Color(0.08f, 0.08f, 0.10f);
            return Paint(n, (p, aa) =>
            {
                var o = new Color(0, 0, 0, 0);
                const float w = 0.075f;
                if (i == 0)
                {
                    float d = 99f;
                    Vector2 prev = default;
                    for (int j = 0; j <= 20; j++)
                    {
                        float x = -0.78f + 1.56f * j / 20f;
                        var q = new Vector2(x, 0.16f * Mathf.Sin(x * Mathf.PI * 1.4f));
                        if (j > 0) d = Mathf.Min(d, SdSegment(p, prev, q, w));
                        prev = q;
                    }
                    return Over(o, ink, Cov(d, aa));
                }
                if (k >= 4 && i == k - 2)
                {
                    // an arrow and an exclamation mark (2026-12-09, the user: a red flag stood out of the set)
                    float d = SdSegment(p, new Vector2(-0.40f, 0.06f), new Vector2(0.50f, 0.06f), 0.09f);
                    d = Mathf.Min(d, Triangle(p, new Vector2(0.86f, 0.06f), new Vector2(0.38f, -0.28f), new Vector2(0.38f, 0.40f)));
                    d = Mathf.Min(d, SdSegment(p, new Vector2(-0.72f, -0.60f), new Vector2(-0.72f, 0.10f), 0.10f));
                    d = Mathf.Min(d, SdCircle(p, new Vector2(-0.72f, 0.40f), 0.11f));
                    return Over(o, ink, Cov(d, aa));
                }
                if (k >= 3 && i == k - 1)
                {
                    // the hurricane sign: a disc, two arms spiralling out from its top and bottom
                    float d = SdCircle(p, Vector2.zero, 0.26f);
                    for (int arm = 0; arm < 2; arm++)
                    {
                        Vector2 prev = default;
                        for (int j = 0; j <= 14; j++)
                        {
                            float t = j / 14f;
                            float ang = (arm == 0 ? -90f : 90f) - t * 110f;   // turning counter-clockwise on screen
                            float r = 0.22f + 0.52f * t;
                            var q = new Vector2(Mathf.Cos(ang * Mathf.Deg2Rad), Mathf.Sin(ang * Mathf.Deg2Rad)) * r;
                            if (j > 0) d = Mathf.Min(d, SdSegment(p, prev, q, Mathf.Lerp(0.13f, 0.035f, t)));
                            prev = q;
                        }
                    }
                    return Over(o, ink, Cov(d, aa));
                }
                {
                    // an arrow, ticks on its tail: one per step of strength
                    float d = SdSegment(p, new Vector2(-0.78f, 0.06f), new Vector2(0.50f, 0.06f), w);
                    d = Mathf.Min(d, Triangle(p, new Vector2(0.84f, 0.06f), new Vector2(0.40f, -0.24f), new Vector2(0.40f, 0.36f)));
                    for (int t = 0; t < i; t++)
                    {
                        float x = -0.74f + t * 0.22f;
                        d = Mathf.Min(d, SdSegment(p, new Vector2(x, 0.06f), new Vector2(x - 0.16f, -0.40f), w));
                    }
                    return Over(o, ink, Cov(d, aa));
                }
            });
        }

        /// <summary>The squall icon's anvil: a flat top, sharp at both ends (the right one drawn out downwind), on a tower.</summary>
        static float Anvil(Vector2 p)
        {
            Vector2 a = new Vector2(-0.42f, -0.70f), b = new Vector2(0.86f, -0.74f), c = new Vector2(0.36f, -0.46f), e = new Vector2(-0.08f, -0.46f);
            float top = Mathf.Min(Triangle(p, a, b, c), Triangle(p, a, c, e));
            Vector2 f = new Vector2(0.44f, 0.05f), g = new Vector2(-0.16f, 0.05f);
            float tower = Mathf.Min(Triangle(p, e, c, f), Triangle(p, e, f, g));
            return Mathf.Min(top, tower);
        }

        static float Triangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float e = Mathf.Min(SdSegment(p, a, b, 0f), Mathf.Min(SdSegment(p, b, c, 0f), SdSegment(p, c, a, 0f)));
            float s1 = Cross(b - a, p - a), s2 = Cross(c - b, p - b), s3 = Cross(a - c, p - c);
            bool inside = (s1 >= 0f && s2 >= 0f && s3 >= 0f) || (s1 <= 0f && s2 <= 0f && s3 <= 0f);
            return inside ? -e : e;
        }

        static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
    }
}
