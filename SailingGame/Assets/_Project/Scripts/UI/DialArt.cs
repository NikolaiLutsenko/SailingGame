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
    }
}
