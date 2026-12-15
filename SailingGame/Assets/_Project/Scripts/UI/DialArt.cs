using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// Procedural pictures for the pre-battle window's dials and the pad's wheel (no art assets): the 24-hour day ring, the wind scale, a
    /// soft disc for markers. Painting them pixel by pixel took 2–4 s (perf.log 2026-12-11), so a build carries them ready
    /// (DialArtBaked, made by DialArtBaker before every build); the editor paints. Made once, kept for the game. Angles are screen angles: clockwise from the top.
    /// </summary>
    public static class DialArt
    {
        /// <summary>Ring of the day: inner and outer radius as a share of the picture's half side.</summary>
        public const float RingIn = 0.70f, RingOut = 0.97f;
        /// <summary>The wind scale: a 270° arc open at the bottom.</summary>
        public const float WindSweep = 270f;

        /// <summary>Screen angle (clockwise from the top) of a solar hour on the day ring: midnight at the bottom, noon at the top, morning on the left.</summary>
        public static float HourAngle(float hour) => Mathf.Repeat(hour / 24f * 360f + 180f, 360f);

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

        /// <summary>Every picture there is, by what it was asked for with: the menu's dials and F11's share them.</summary>
        static readonly Dictionary<string, Texture2D> made = new Dictionary<string, Texture2D>();
        /// <summary>Not null: nothing is painted, only what was asked for is noted (DialArtBaker).</summary>
        static HashSet<string> asked;
        static bool bakedLoaded;

        /// <summary>The names of the pictures <paramref name="ask"/> asks for, none painted (DialArtBaker).</summary>
        public static HashSet<string> Asked(System.Action ask)
        {
            asked = new HashSet<string>();
            try { ask(); return asked; }
            finally { asked = null; }
        }

        /// <summary>The pictures <paramref name="ask"/> asks for, freshly painted (DialArtBaker: they become its).</summary>
        public static Dictionary<string, Texture2D> Painted(System.Action ask)
        {
            made.Clear();
            ask();
            var all = new Dictionary<string, Texture2D>(made);
            made.Clear();
            return all;
        }

        /// <summary>A picture's name: what it is and the numbers it is made of.</summary>
        static string Key(string what, params object[] of)
        {
            var sb = new StringBuilder(what);
            void Add(object o)
            {
                if (o is System.Array many) { foreach (var x in many) Add(x); sb.Append(" /"); }
                else if (o is Color c) { Add(c.r); Add(c.g); Add(c.b); Add(c.a); }
                else if (o is float f) sb.Append(' ').Append(f.ToString("0.##", CultureInfo.InvariantCulture));
                else sb.Append(' ').Append(o);
            }
            foreach (var o in of) Add(o);
            return sb.ToString();
        }

        static Texture2D Paint(string key, int n, System.Func<Vector2, float, Color> f)
        {
            key += " @" + n;
            if (asked != null) { asked.Add(key); return null; }
            if (!Application.isEditor && !bakedLoaded)
            {
                bakedLoaded = true;
                var baked = Resources.Load<DialArtBaked>(DialArtBaked.ResourceName);
                for (int i = 0; baked != null && i < baked.keys.Length; i++) made[baked.keys[i]] = baked.pictures[i];
            }
            if (made.TryGetValue(key, out var t) && t != null) return t;
            if (!Application.isEditor) Debug.LogWarning("[DialArt] not in the build, painted now: " + key);
            return made[key] = Paint(n, f);
        }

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
        public static Texture2D Disc(int n = 64) => Paint(Key(nameof(Disc)), n, (p, aa) => new Color(1f, 1f, 1f, Band(p.magnitude, -1f, 1f - aa, aa)));

        /// <summary>Coverage of the ring's zone from one screen angle clockwise to another (a thin gap at both ends).</summary>
        static float ZoneCov(Vector2 p, float aa, float from, float to, float r0, float r1)
        {
            float r = p.magnitude, half = Mathf.Repeat(to - from, 360f) * 0.5f;
            float off = Mathf.Abs(Mathf.DeltaAngle(from + half, AngleOf(p)));
            return Band(r, r0, r1, aa) * Mathf.Clamp01(((half - off) * Mathf.Deg2Rad * r - 0.012f) / aa + 0.5f);
        }

        /// <summary>
        /// The day ring, as thick as the weather's (2026-12-10): a zone per time of day, zone i from edges[i] clockwise to
        /// edges[i + 1]; the rest of the circle is night.
        /// </summary>
        public static Texture2D DayZones(float[] edges, Color[] colours, int n = 256)
        {
            var inner = new Color(0.10f, 0.11f, 0.14f, 1f);
            var night = new Color(0.07f, 0.09f, 0.20f);
            return Paint(Key(nameof(DayZones), edges, colours), n, (p, aa) =>
            {
                var o = Over(new Color(0, 0, 0, 0), inner, Band(p.magnitude, -1f, WeatherIn - 0.1f, aa));
                for (int i = 0; i < colours.Length; i++)
                    o = Over(o, colours[i], ZoneCov(p, aa, edges[i], edges[i + 1], WeatherIn, RingOut));
                return Over(o, night, ZoneCov(p, aa, edges[colours.Length], edges[0], WeatherIn, RingOut));
            });
        }

        /// <summary>One zone of the day ring in white (tint it).</summary>
        public static Texture2D ZoneMask(float from, float to, int n = 256) =>
            Paint(Key(nameof(ZoneMask), from, to), n, (p, aa) => new Color(1f, 1f, 1f, ZoneCov(p, aa, from, to, WeatherIn, RingOut)));

        /// <summary>The chosen mark of a zone: a line just inside the ring, as the weather ring's.</summary>
        public static Texture2D ZoneLine(float from, float to, float thick, int n = 256) =>
            Paint(Key(nameof(ZoneLine), from, to, thick), n, (p, aa) => new Color(1f, 1f, 1f, ZoneCov(p, aa, from, to, WeatherIn - 0.01f - thick, WeatherIn - 0.01f)));

        /// <summary>
        /// The wind scale: a 270° arc (open at the bottom) cut into <paramref name="colours"/>.Length equal segments, one
        /// per weather state, calm on the left; a thin inner arc marks <paramref name="limitFrom"/>…<paramref name="limitTo"/>
        /// (segment units: the random battle's band).
        /// </summary>
        public static Texture2D WindScale(Color[] colours, float limitFrom, float limitTo, int n = 256)
        {
            var inner = new Color(0.10f, 0.11f, 0.14f, 1f);
            int k = colours.Length;
            return Paint(Key(nameof(WindScale), colours, limitFrom, limitTo), n, (p, aa) =>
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

        /// <summary>The clouds' arc, outside the ring over its top half (2026-12-10): its pictures' half side against the
        /// ring's, and its edges as shares of that half side.</summary>
        public const float OuterScale = 1.5f, OuterIn = 0.683f, OuterOut = 0.944f;

        /// <summary>The outer arc: its segments' colours, left to right, thin gaps between.</summary>
        public static Texture2D OuterArc(Color[] colours, int n = 384) => Paint(Key(nameof(OuterArc), colours), n, (p, aa) =>
        {
            float cov = SegmentCov(p, aa, true, colours.Length, -1, out int i, OuterIn, OuterOut);
            if (i < 0) return new Color(0f, 0f, 0f, 0f);
            var c = colours[i];
            c.a *= cov;
            return c;
        });

        /// <summary>One segment of the outer arc in white (tint it).</summary>
        public static Texture2D OuterMask(int i, int k, int n = 384) =>
            Paint(Key(nameof(OuterMask), i, k), n, (p, aa) => new Color(1f, 1f, 1f, SegmentCov(p, aa, true, k, i, out _, OuterIn, OuterOut)));

        /// <summary>The chosen mark of an outer segment: a line just outside its outer edge.</summary>
        public static Texture2D OuterLine(int i, int k, float thick, int n = 384) =>
            Paint(Key(nameof(OuterLine), i, k, thick), n, (p, aa) => new Color(1f, 1f, 1f, SegmentCov(p, aa, true, k, i, out _, OuterOut + 0.01f, OuterOut + 0.01f + thick)));

        /// <summary>A piece of an arc outside the ring in white (tint it): from one screen angle clockwise to another, its edges
        /// shares of the outer pictures' half side (the nights under the day ring, M17.14).</summary>
        public static Texture2D OuterZone(float from, float to, float r0, float r1, int n = 384) =>
            Paint(Key(nameof(OuterZone), from, to, r0 * 100f, r1 * 100f), n, (p, aa) => new Color(1f, 1f, 1f, ZoneCov(p, aa, from, to, r0, r1)));

        /// <summary>
        /// The pad's wheel (PadWheel): a ring's piece in white (tint it) from one screen angle clockwise to another, a thin
        /// gap (≈4° at mid-ring) at an end marked so. 512: the ring is up to 720 px across (1440 high).
        /// </summary>
        public static Texture2D WheelSector(float from, float to, bool gapFrom, bool gapTo, float r0, float r1, int n = 512) =>
            Paint(Key(nameof(WheelSector), from, to, gapFrom, gapTo, r0 * 100f, r1 * 100f), n, (p, aa) =>
            {
                const float Gap = 0.025f;
                float r = p.magnitude, span = Mathf.Repeat(to - from, 360f), inFrom = Mathf.Repeat(AngleOf(p) - from, 360f);
                if (inFrom > span + 0.5f * (360f - span)) inFrom -= 360f;   // just before 'from': negative
                float dFrom = inFrom * Mathf.Deg2Rad * r, dTo = (span - inFrom) * Mathf.Deg2Rad * r;   // to the edges, half-sides
                float across = Mathf.Clamp01((dFrom - (gapFrom ? Gap : 0f)) / aa + 0.5f) * Mathf.Clamp01((dTo - (gapTo ? Gap : 0f)) / aa + 0.5f);
                return new Color(1f, 1f, 1f, Band(r, r0, r1 - aa, aa) * across);
            });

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
        /// The weather ring: the precipitation's colours on the top arc, the wind's on the bottom (each left to right), thin gaps
        /// between segments; a thin inner arc on the wind's side marks <paramref name="limitFrom"/>…<paramref name="limitTo"/>
        /// (segment units: the random battle's band); the centre a dark disc.
        /// </summary>
        public static Texture2D WeatherRing(Color[] clouds, Color[] winds, float limitFrom, float limitTo, int n = 256)
        {
            var inner = new Color(0.10f, 0.11f, 0.14f, 1f);
            return Paint(Key(nameof(WeatherRing), clouds, winds, limitFrom, limitTo), n, (p, aa) =>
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
            Paint(Key(nameof(SegmentMask), top, i, k), n, (p, aa) => new Color(1f, 1f, 1f, SegmentCov(p, aa, top, k, i, out _)));

        /// <summary>
        /// The chosen mark of one segment: a line along the ring's inner edge, just inside it, the segment's whole width,
        /// <paramref name="thick"/> of the half side (2026-12-10, the user: instead of the hands).
        /// </summary>
        public static Texture2D SegmentUnderline(bool top, int i, int k, float thick, int n = 256) =>
            Paint(Key(nameof(SegmentUnderline), top, i, k, thick), n, (p, aa) => new Color(1f, 1f, 1f, SegmentCov(p, aa, top, k, i, out _, WeatherIn - 0.01f - thick, WeatherIn - 0.01f)));

        /// <summary>A plain cloud (white: tint it) — the ring's "random clouds".</summary>
        public static Texture2D CloudGlyph(int n = 64) =>
            Paint(Key(nameof(CloudGlyph)), n, (p, aa) => new Color(1f, 1f, 1f, Cov(SdCloud(p, new Vector2(-0.02f, 0.08f), 1.05f), aa)));

        /// <summary>A plain sun (white: tint it) — the day ring's "random time".</summary>
        public static Texture2D SunGlyph(int n = 64) => Paint(Key(nameof(SunGlyph)), n, (p, aa) =>
        {
            float d = SdCircle(p, Vector2.zero, 0.42f);
            for (int i = 0; i < 8; i++)
            {
                var dir = Dir(i * 45f);
                d = Mathf.Min(d, SdSegment(p, dir * 0.64f, dir * 0.84f, 0.08f));
            }
            return new Color(1f, 1f, 1f, Cov(d, aa));
        });

        /// <summary>A plain drop (white: tint it) — the ring's "random precipitation".</summary>
        public static Texture2D DropGlyph(int n = 64) =>
            Paint(Key(nameof(DropGlyph)), n, (p, aa) => new Color(1f, 1f, 1f, Cov(SdDrop(p, Vector2.zero, 1.1f), aa)));

        /// <summary>The forecasts' wind: three strokes, two curled at the end (white: tint it) — the ring's "random wind".</summary>
        public static Texture2D WindGlyph(int n = 64) => Paint(Key(nameof(WindGlyph)), n, (p, aa) =>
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
        public static Texture2D HalfDisc(bool top, int n = 128) => Paint(Key(nameof(HalfDisc), top), n, (p, aa) =>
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

        /// <summary>A rain drop, its point up, about 1.5 s tall, at c; y down.</summary>
        static float SdDrop(Vector2 p, Vector2 c, float s) => Mathf.Min(
            SdCircle(p, c + new Vector2(0f, 0.25f) * s, 0.45f * s),
            Triangle(p, c + new Vector2(0f, -0.80f) * s, c + new Vector2(0.407f, 0.057f) * s, c + new Vector2(-0.407f, 0.057f) * s));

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
            return Paint(Key(nameof(CloudIcon), level), n, (p, aa) =>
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
        /// The day ring's icons by how high the sun is (2026-12-10, the user): 0 — half of it over the sea's line;
        /// 1 — whole, right over the line; 2 — smaller, high over the line; 3 — the noon's big sun, no line. Morning and evening alike. One
        /// dark line (the light fog's icon has two white ones).
        /// </summary>
        public static Texture2D SunIcon(int height, int n = 96)
        {
            var sea = new Color(0.06f, 0.09f, 0.15f);
            var (y, r, line) = height switch
            {
                0 => (0.30f, 0.46f, 0.34f),
                1 => (-0.06f, 0.36f, 0.48f),
                2 => (-0.38f, 0.27f, 0.80f),
                _ => (0f, 0.42f, 9f),
            };
            return Paint(Key(nameof(SunIcon), height), n, (p, aa) =>
            {
                var c = new Vector2(0f, y);
                float d = SdCircle(p, c, r);
                for (int i = 0; i < 8; i++)
                {
                    var dir = Dir(i * 45f + 22.5f);
                    d = Mathf.Min(d, SdSegment(p, c + dir * r * 1.4f, c + dir * r * 1.85f, r * 0.13f));
                }
                var o = Over(new Color(0, 0, 0, 0), Cut, Cov(d - 0.05f, aa));
                o = Over(o, SunCol, Cov(d, aa));
                o.a *= Mathf.Clamp01((line - p.y) / aa + 0.5f);   // nothing of it under the horizon
                return Over(o, sea, Cov(SdSegment(p, new Vector2(-0.80f, line), new Vector2(0.80f, line), 0.085f), aa));
            });
        }

        /// <summary>A night's icon: the moon's crescent, or the northern lights (one faint curtain; two bright).</summary>
        public static Texture2D NightIcon(SailingGame.Weather.NightLight night, int n = 96) => Paint(Key(nameof(NightIcon), (int)night), n, (p, aa) =>
        {
            var o = new Color(0, 0, 0, 0);
            void Star(float x, float y, float r) => o = Over(o, new Color(0.95f, 0.97f, 1f), Cov(SdCircle(p, new Vector2(x, y), r), aa));
            if (night == SailingGame.Weather.NightLight.Moon)
            {
                float d = Mathf.Max(SdCircle(p, new Vector2(-0.08f, 0.05f), 0.62f), -SdCircle(p, new Vector2(0.24f, -0.14f), 0.52f));
                o = Over(o, new Color(0.95f, 0.93f, 0.82f), Cov(d, aa));
                Star(0.52f, -0.50f, 0.08f); Star(0.34f, 0.00f, 0.06f);
                return o;
            }
            if (SailingGame.Weather.TimeOfDay.IsTwilight(night))   // a low yellow crescent over the sea's line
            {
                float side = night == SailingGame.Weather.NightLight.DuskMoon ? 1f : -1f;
                float d = Mathf.Max(SdCircle(p, new Vector2(0f, -0.08f), 0.46f), -SdCircle(p, new Vector2(0.24f * side, -0.20f), 0.40f));
                o = Over(o, new Color(1f, 0.82f, 0.48f), Cov(d, aa));
                return Over(o, new Color(0.04f, 0.06f, 0.11f), Cov(SdSegment(p, new Vector2(-0.80f, 0.56f), new Vector2(0.80f, 0.56f), 0.085f), aa));
            }
            bool bright = night == SailingGame.Weather.NightLight.BrightAurora;
            Star(-0.60f, -0.68f, 0.06f); Star(0.62f, -0.50f, 0.06f);
            for (int i = bright ? 0 : 1; i < 2; i++)
            {
                // a curtain: a wavy lower edge, fading upward, in rays
                float edge = (i == 0 ? 0.12f : 0.58f) + 0.14f * Mathf.Sin(p.x * 4.2f + i * 2f), up = (edge - p.y) / (bright ? 1.0f : 0.8f);
                float rays = 0.7f + 0.3f * Mathf.Sin(p.x * 21f + i);
                float a = Mathf.Clamp01((edge - p.y) / aa + 0.5f) * Mathf.Pow(Mathf.Clamp01(1f - up), 1.4f) * rays
                        * Mathf.Clamp01((0.88f - Mathf.Abs(p.x)) * 5f) * (bright ? 1f : 0.65f);
                o = Over(o, Color.Lerp(new Color(0.40f, 1f, 0.62f), new Color(0.66f, 0.45f, 1f), up), a);
            }
            return o;
        });

        /// <summary>
        /// The precipitation's icons, by the enum's order (2026-12-10, the user: as on a forecast): heavy fog — a cloud over
        /// three lines; light fog — half a sun over two; none — a drop struck out; light rain — a cloud, two drops; heavy
        /// rain — a dark cloud, four streaks; a thunderstorm — a dark cloud, a bolt and streaks;
        /// after the enum's, the north's: 6 — light snow: a cloud, two snowflakes; 7 — a blizzard: a dark cloud, gusts and a snowflake.
        /// </summary>
        public static Texture2D PrecipitationIcon(int kind, int n = 96)
        {
            var white = new Color(0.97f, 0.97f, 1f);
            var whiteLow = new Color(0.80f, 0.83f, 0.88f);
            var dark = new Color(0.62f, 0.64f, 0.72f);
            var darkLow = new Color(0.26f, 0.27f, 0.34f);
            var rain = new Color(0.62f, 0.84f, 1f);
            return Paint(Key(nameof(PrecipitationIcon), kind), n, (p, aa) =>
            {
                var o = new Color(0, 0, 0, 0);
                void Stroke(float x0, float x1, float y, Color c) =>
                    o = Over(o, c, Cov(SdSegment(p, new Vector2(x0, y), new Vector2(x1, y), 0.08f), aa));
                void Flake(float x, float y, float r)
                {
                    float d = 1e9f;
                    for (int k = 0; k < 3; k++)
                    {
                        var arm = new Vector2(Mathf.Sin(k * Mathf.PI / 3f), Mathf.Cos(k * Mathf.PI / 3f)) * r;
                        d = Mathf.Min(d, SdSegment(p, new Vector2(x, y) - arm, new Vector2(x, y) + arm, 0.055f));
                    }
                    o = Over(o, white, Cov(d, aa));
                }
                void Streak(float x) =>
                    o = Over(o, rain, Cov(SdSegment(p, new Vector2(x + 0.09f, 0.36f), new Vector2(x - 0.09f, 0.82f), 0.075f), aa));
                switch (kind)
                {
                    case 0:
                        o = Cloud(o, p, new Vector2(-0.03f, -0.30f), 0.78f, white, whiteLow, aa);
                        Stroke(-0.70f, 0.50f, 0.28f, white);
                        Stroke(-0.50f, 0.72f, 0.55f, white);
                        Stroke(-0.70f, 0.40f, 0.82f, white);
                        break;
                    case 1:
                        o = Sun(o, p, new Vector2(0f, 0.15f), 0.38f, aa);
                        o.a *= Mathf.Clamp01((0.15f - p.y) / aa + 0.5f);   // only what is above the fog
                        Stroke(-0.72f, 0.72f, 0.36f, white);
                        Stroke(-0.48f, 0.48f, 0.64f, white);
                        break;
                    case 2:
                    {
                        float d = SdDrop(p, new Vector2(0f, 0.04f), 1f);
                        o = Over(o, Color.Lerp(white, whiteLow, Mathf.Clamp01((p.y + 0.7f) / 1.4f)), Cov(d, aa));
                        float s = SdSegment(p, new Vector2(-0.66f, 0.62f), new Vector2(0.66f, -0.62f), 0.075f);
                        o = Over(o, Cut, Cov(s - 0.09f, aa));
                        o = Over(o, white, Cov(s, aa));
                        break;
                    }
                    case 3:
                        o = Cloud(o, p, new Vector2(-0.03f, -0.26f), 0.80f, white, whiteLow, aa);
                        o = Over(o, rain, Cov(SdDrop(p, new Vector2(-0.28f, 0.56f), 0.38f), aa));
                        o = Over(o, rain, Cov(SdDrop(p, new Vector2(0.26f, 0.56f), 0.38f), aa));
                        break;
                    case 4:
                        for (int i = 0; i < 4; i++) Streak(-0.50f + i * 0.32f);
                        o = Cloud(o, p, new Vector2(-0.03f, -0.26f), 0.86f, dark, darkLow, aa);
                        break;
                    case 6:
                        o = Cloud(o, p, new Vector2(-0.03f, -0.26f), 0.80f, white, whiteLow, aa);
                        Flake(-0.30f, 0.60f, 0.24f);
                        Flake(0.28f, 0.60f, 0.24f);
                        break;
                    case 7:
                        o = Cloud(o, p, new Vector2(-0.03f, -0.30f), 0.82f, dark, darkLow, aa);
                        Stroke(-0.78f, 0.06f, 0.40f, white);
                        Stroke(-0.50f, 0.20f, 0.64f, white);
                        Stroke(-0.78f, 0.00f, 0.88f, white);
                        Flake(0.52f, 0.62f, 0.27f);
                        break;
                    default:
                        Streak(-0.50f);
                        Streak(0.54f);
                        o = Cloud(o, p, new Vector2(-0.03f, -0.26f), 0.86f, dark, darkLow, aa);
                        {
                            float d = Mathf.Min(
                                Triangle(p, new Vector2(0.14f, -0.12f), new Vector2(-0.24f, 0.42f), new Vector2(0.10f, 0.42f)),
                                Triangle(p, new Vector2(-0.06f, 0.30f), new Vector2(0.28f, 0.30f), new Vector2(-0.12f, 0.94f)));
                            o = Over(o, Cut, Cov(d - 0.06f, aa));
                            o = Over(o, SunCol, Cov(d, aa));
                        }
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
            return Paint(Key(nameof(WindIcon), i, k), n, (p, aa) =>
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
