using System.Collections.Generic;
using SailingGame.UI.Toolkit;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// A line of the career's map, x, z in world m, drawn in dashes that lie still on the sheet (MECHANICS.md M22.19, #401). As the map
    /// comes nearer a dash grows, then parts in two, so that none jumps; only what is on the screen is drawn.
    /// </summary>
    sealed class CareerLine
    {
        readonly Vector2[] at, left;   // left: to the left of the way along it
        readonly float[] along;        // m from its start
        readonly bool closed;
        readonly float total;
        static readonly List<Vector2> dash = new List<Vector2>();
        static readonly List<float> press = new List<float>();

        /// <param name="between">so many points more between every two, on a curve</param>
        public CareerLine(List<(float x, float z)> points, bool closed, int between = 0)
        {
            this.closed = closed;
            int n = points.Count, parts = between + 1, last = closed ? n : n - 1;
            at = new Vector2[last * parts + 1];
            for (int k = 0; k < last; k++)
                for (int q = 0; q < parts; q++)
                {
                    Vector2 a = P(k - 1), b = P(k), c = P(k + 1), d = P(k + 2);
                    float t = (float)q / parts;
                    at[k * parts + q] = 0.5f * (2f * b + (c - a) * t + (2f * a - 5f * b + 4f * c - d) * (t * t) + (3f * b - a - 3f * c + d) * (t * t * t));
                }
            at[at.Length - 1] = P(last);
            left = new Vector2[at.Length];
            along = new float[at.Length];
            for (int k = 0; k < at.Length; k++)
            {
                if (k > 0) along[k] = along[k - 1] + (at[k] - at[k - 1]).magnitude;
                Vector2 to = at[k + 1 < at.Length ? k + 1 : closed ? 1 : k], back = at[k > 0 ? k - 1 : closed ? at.Length - 2 : 0], d = (to - back).normalized;
                left[k] = new Vector2(-d.y, d.x);
            }
            total = along[along.Length - 1];

            Vector2 P(int k)
            {
                k = closed ? (k + n) % n : Mathf.Clamp(k, 0, n - 1);
                return new Vector2(points[k].x, points[k].z);
            }
        }

        public static CareerLine Circle(float x, float z, float radius)
        {
            const int Sides = 72;
            var round = new List<(float x, float z)>();
            for (int k = 0; k < Sides; k++) { float a = k * 2f * Mathf.PI / Sides; round.Add((x + radius * Mathf.Cos(a), z + radius * Mathf.Sin(a))); }
            return new CareerLine(round, true, 1);
        }

        /// <param name="mid">of the world, on the screen, px</param>
        /// <param name="zoom">px per m</param>
        /// <param name="aside">so far to the left of the line, px</param>
        /// <param name="period">a dash and the gap after it, px, at least; it grows to twice as much. 0: a whole line</param>
        /// <param name="share">the dash's part of it</param>
        public void Draw(HudShape ink, Vector2 mid, float zoom, float aside, float period, float share, float wide, Color c)
        {
            if (total <= 0f || c.a <= 0f) return;
            // a whole number of periods, twice as many at every doubling of the zoom
            float step = total, apart = 0f;
            if (period > 0f)
            {
                float fit = total * zoom / period;
                if (fit < 1f) period = 0f;
                else
                {
                    float power = Mathf.Log(fit, 2f);
                    step = total / Mathf.Pow(2f, Mathf.Floor(power));
                    apart = Mathf.SmoothStep(0f, 1f, power - Mathf.Floor(power));
                }
            }
            // in a period: a dash, and its second half that goes off to become one of its own
            float half = share * 0.5f, second = Mathf.Lerp(half, 0.5f, apart);
            dash.Clear(); press.Clear();
            var a = On(0);
            for (int k = 0; k + 1 < at.Length; k++)
            {
                var b = On(k + 1);
                float s0 = along[k], s1 = along[k + 1], length = s1 - s0;
                var from = a;
                a = b;
                if (length <= 0f) continue;
                if (!Seen(from, b)) { End(); continue; }
                if (period <= 0f) { Piece(s0, s1); continue; }
                for (int q = Mathf.FloorToInt(s0 / step); q * step < s1; q++)
                {
                    float start = q * step;
                    if (second - half < 0.01f) Part(start, start + share * step);
                    else { Part(start, start + half * step); Part(start + second * step, start + (second + half) * step); }
                }

                void Part(float p0, float p1)
                {
                    if (p1 <= s0 || p0 >= s1) return;
                    if (p0 > s0) End();
                    Piece(Mathf.Max(p0, s0), Mathf.Min(p1, s1));
                    if (p1 < s1) End();
                }
                void Piece(float p0, float p1)
                {
                    if (dash.Count == 0) Add(p0);
                    Add(p1);
                }
                void Add(float s)
                {
                    dash.Add(Vector2.LerpUnclamped(from, b, (s - s0) / length));
                    press.Add(0.72f + 0.28f * Mathf.PerlinNoise(s * 0.0011f, total * 0.01f));   // the hand does not press evenly
                }
            }
            End();

            Vector2 On(int k) => new Vector2(mid.x + at[k].x * zoom + left[k].x * aside, mid.y - at[k].y * zoom - left[k].y * aside);
            static bool Seen(Vector2 p, Vector2 q) => Mathf.Max(p.x, q.x) > -20f && Mathf.Max(p.y, q.y) > -20f && Mathf.Min(p.x, q.x) < Screen.width + 20f && Mathf.Min(p.y, q.y) < Screen.height + 20f;
            void End() { if (dash.Count > 1) ink.Line(dash, press, wide, c); dash.Clear(); press.Clear(); }
        }
    }
}
