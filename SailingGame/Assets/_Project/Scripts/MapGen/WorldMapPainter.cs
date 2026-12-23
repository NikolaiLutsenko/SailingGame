using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The career world as an old sea chart (MECHANICS.md M22.7): worn paper, brown ink coasts with hatched water, small
    /// mountains, trees and palms, a compass rose with its lines, a frame. Painted once into a picture; names, ports and
    /// the ship are drawn over it live. Pure numbers, any thread.
    /// </summary>
    public static class WorldMapPainter
    {
        /// <summary>How far from a coast its colours reach. All sizes here are for a sheet of 4096 px; a finer one takes them × <see cref="Sheet.pen"/>.</summary>
        const int Reach = 20;
        const int Noise = 1024;
        /// <summary>The frame's width, share of the side.</summary>
        const float Margin = 0.0145f;

        /// <summary>The compass rose's middle, world m, and its radius, m: its letters are written over the picture.</summary>
        public struct Rose { public float x, z, radius; }

        sealed class Sheet
        {
            public int n;
            public float k, half;          // world m → px
            public float pen;              // px of this sheet in one of a sheet of 4096
            public byte[] rgb, land, dist; // land: 2 = the mainland; dist: from the coast × 8 / pen, 255 = far
            public float X(float world) => world * k + half;

            public void Blend(int x, int y, float r, float g, float b, float a)
            {
                if (x < 0 || y < 0 || x >= n || y >= n || a <= 0f) return;
                if (a > 1f) a = 1f;
                int q = (y * n + x) * 3;
                rgb[q] = (byte)(rgb[q] + (r - rgb[q]) * a);
                rgb[q + 1] = (byte)(rgb[q + 1] + (g - rgb[q + 1]) * a);
                rgb[q + 2] = (byte)(rgb[q + 2] + (b - rgb[q + 2]) * a);
            }

            public void Ink(int x, int y, float a) => Blend(x, y, 74f, 47f, 27f, a);

            /// <summary>A stroke of the pen, smooth at its edges.</summary>
            public void Line(float x0, float y0, float x1, float y1, float width, float a, bool seaOnly = false)
            {
                float r = width * 0.5f * pen, dx = x1 - x0, dy = y1 - y0, len2 = dx * dx + dy * dy;
                int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(dx), Math.Abs(dy))));
                bool steep = Math.Abs(dy) > Math.Abs(dx);
                int across = (int)Math.Ceiling(r * 1.5f + 1f);
                int from = (int)Math.Floor((steep ? Math.Min(y0, y1) : Math.Min(x0, x1)) - r - 1f), to = from + steps + 2 * across + 1;
                for (int m = from; m <= to; m++)
                {
                    float t = steep ? (m - y0) / (dy == 0f ? 1f : dy) : (m - x0) / (dx == 0f ? 1f : dx);
                    t = t < 0f ? 0f : t > 1f ? 1f : t;
                    int mid = (int)Math.Round(steep ? x0 + dx * t : y0 + dy * t);
                    for (int c = mid - across; c <= mid + across; c++)
                    {
                        int px = steep ? c : m, py = steep ? m : c;
                        if (px < 0 || py < 0 || px >= n || py >= n || (seaOnly && land[py * n + px] != 0)) continue;
                        float s = len2 > 0f ? ((px - x0) * dx + (py - y0) * dy) / len2 : 0f;
                        s = s < 0f ? 0f : s > 1f ? 1f : s;
                        float ex = px - x0 - dx * s, ey = py - y0 - dy * s;
                        float d = r + 0.5f - (float)Math.Sqrt(ex * ex + ey * ey);
                        if (d > 0f) Ink(px, py, a * Math.Min(1f, d));
                    }
                }
            }
        }

        /// <summary>RGB, 3 bytes a pixel, <paramref name="n"/> × n, row 0 = south (as Unity's textures).</summary>
        public static byte[] Paint(WorldData w, int n, out Rose rose)
        {
            var s = new Sheet { n = n, pen = n / 4096f, k = n / w.size, half = n * 0.5f, rgb = new byte[n * n * 3], land = new byte[n * n], dist = new byte[n * n] };
            Parallel.ForEach(WorldRaster.Lands(w), rings => WorldRaster.Fill(rings, w.size, n, s.land, 1));   // no two overlap
            WorldRaster.Fill(new[] { w.mainland }, w.size, n, s.land, 2);
            Coasts(w, s);
            Colours(w, s);
            rose = FindRose(w);
            DrawRose(s, rose);
            for (int i = 0; i < w.islands.Count; i++) Pictures(s, w.islands[i], MapHash.Hash((ulong)(uint)w.seed, (ulong)i));
            MainlandPictures(w, s);
            Frame(s);
            return s.rgb;
        }

        /// <summary>Distance to the nearest coast for the pixels near one.</summary>
        static void Coasts(WorldData w, Sheet s)
        {
            int n = s.n;
            float reach = Reach * s.pen, unit = 8f / s.pen;
            const int strips = 32;
            Parallel.For(0, strips, q =>
            {
                int top = n * q / strips, end = n * (q + 1) / strips;
                for (int i = top * n; i < end * n; i++) s.dist[i] = 255;
                foreach (var rings in WorldRaster.Lands(w))
                    foreach (var r in rings)
                        for (int a = 0; a < r.Length; a += 2)
                        {
                            int b = a + 2 < r.Length ? a + 2 : 0;
                            float y0 = s.X(r[a + 1]) - 0.5f, y1 = s.X(r[b + 1]) - 0.5f;
                            int ya = Math.Max(top, (int)(Math.Min(y0, y1) - reach)), yb = Math.Min(end - 1, (int)(Math.Max(y0, y1) + reach));
                            if (ya > yb) continue;
                            float x0 = s.X(r[a]) - 0.5f, x1 = s.X(r[b]) - 0.5f, dx = x1 - x0, dy = y1 - y0, len2 = Math.Max(1e-6f, dx * dx + dy * dy);
                            int xa = Math.Max(0, (int)(Math.Min(x0, x1) - reach)), xb = Math.Min(n - 1, (int)(Math.Max(x0, x1) + reach));
                            for (int y = ya; y <= yb; y++)
                                for (int x = xa; x <= xb; x++)
                                {
                                    float t = ((x - x0) * dx + (y - y0) * dy) / len2;
                                    t = t < 0f ? 0f : t > 1f ? 1f : t;
                                    float ex = x - x0 - dx * t, ey = y - y0 - dy * t, d2 = ex * ex + ey * ey;
                                    if (d2 >= reach * reach) continue;
                                    byte d = (byte)((float)Math.Sqrt(d2) * unit);
                                    if (d < s.dist[y * n + x]) s.dist[y * n + x] = d;
                                }
                        }
            });
        }

        /// <summary>Smooth noise that repeats, 0…255.</summary>
        static byte[] MakeNoise(ulong seed)
        {
            var t = new byte[Noise * Noise];
            Parallel.For(0, Noise, y =>
            {
                for (int x = 0; x < Noise; x++)
                {
                    float v = 0f, amp = 0.5f;
                    for (int cell = 256; cell >= 8; cell /= 2, amp *= 0.6f) v += amp * Value(x, y, cell);
                    t[y * Noise + x] = (byte)Math.Max(0f, Math.Min(255f, v * 210f));
                }
            });
            return t;

            float Value(int x, int y, int cell)
            {
                int m = Noise / cell, i = x / cell, j = y / cell;
                float u = (x % cell) / (float)cell, v = (y % cell) / (float)cell;
                u = u * u * (3f - 2f * u); v = v * v * (3f - 2f * v);
                float H(int a, int b) => (MapHash.Hash(seed ^ (ulong)cell, (ulong)((b % m) * m + a % m)) >> 40) / 16777216f;
                float p = H(i, j) + (H(i + 1, j) - H(i, j)) * u, q = H(i, j + 1) + (H(i + 1, j + 1) - H(i, j + 1)) * u;
                return p + (q - p) * v;
            }
        }

        static void Colours(WorldData w, Sheet s)
        {
            int n = s.n, margin = (int)(n * Margin);
            var noise = MakeNoise(MapHash.Hash((ulong)(uint)w.seed, 0x9A9E5UL));
            Parallel.For(0, n, y =>
            {
                int v = (int)(y / s.pen);   // the paper and the hatching as on a sheet of 4096
                uint grain = (uint)y * 2654435761u + 12345u;
                for (int x = 0; x < n; x++)
                {
                    int i = y * n + x, h = (int)(x / s.pen);
                    grain ^= grain << 13; grain ^= grain >> 17; grain ^= grain << 5;
                    float fine = noise[(v & Noise - 1) * Noise + (h & Noise - 1)] / 255f - 0.5f;
                    float wide = noise[((v >> 2) + 311 & Noise - 1) * Noise + ((h >> 2) + 97 & Noise - 1)] / 255f - 0.5f;
                    float light = 1f + fine * 0.10f + wide * 0.22f + ((grain & 255) / 255f - 0.5f) * 0.035f;
                    // darker and browner to the sheet's edges
                    float edge = Math.Min(Math.Min(x, n - 1 - x), Math.Min(y, n - 1 - y)) / (n * 0.06f) + wide * 0.8f;
                    float worn = edge < 1f ? (1f - Math.Max(0f, edge)) * 0.3f : 0f;
                    float d = s.dist[i] / 8f;
                    // outside the frame bare paper: the mainland goes on past it
                    bool sheet = x >= margin && y >= margin && x < n - margin && y < n - margin;
                    bool near = sheet && s.dist[i] != 255;
                    float r, g, b;
                    if (!sheet || s.land[i] != 0)
                    {
                        r = 236f; g = 214f; b = 168f;
                        float wash = near ? Math.Max(0f, 1f - d / 9f) * 0.45f : 0f;   // a wash of brown inside the coast
                        r += (186f - r) * wash; g += (142f - g) * wash; b += (86f - b) * wash;
                    }
                    else
                    {
                        r = 208f; g = 196f; b = 160f;
                        float wash = near ? (1f - d / Reach) * 0.42f : 0f;
                        r += (140f - r) * wash; g += (158f - g) * wash; b += (142f - b) * wash;
                    }
                    light *= 1f - worn;
                    r *= light; g *= light * (1f - worn * 0.25f); b *= light * (1f - worn * 0.6f);
                    float ink = 0f;
                    if (near)
                    {
                        ink = Math.Min(1f, Math.Max(0f, (1.3f - d) * s.pen + 0.5f)) * 0.9f;
                        // the water hatched along the coast, each line its own length
                        if (s.land[i] == 0 && v % 5 == 0)
                        {
                            float length = 5f + 12f * noise[(v * 37 & Noise - 1) * Noise + (h >> 3 & Noise - 1)] / 255f;
                            ink = Math.Max(ink, d < length ? 0.38f * Math.Min(1f, (length - d) * 0.5f) : 0f);
                        }
                    }
                    r += (74f - r) * ink; g += (47f - g) * ink; b += (27f - b) * ink;
                    int q = i * 3;
                    s.rgb[q] = B(r); s.rgb[q + 1] = B(g); s.rgb[q + 2] = B(b);
                }
            });
        }

        static byte B(float v) => (byte)(v < 0f ? 0f : v > 255f ? 255f : v);

        // ------------------------------------------------------------------ the pictures on the land

        static void Pictures(Sheet s, IslandPassport isl, ulong seed)
        {
            bool sandy = isl.type == IslandArchetype.Cay || isl.type == IslandArchetype.Atoll || isl.type == IslandArchetype.Skerries;
            bool high = !sandy && (isl.type == IslandArchetype.Mountain || isl.type == IslandArchetype.Ridge || isl.volcano || isl.peak > 260f);
            var r = new MapRandom(seed);
            float size = 1f + Math.Min(0.6f, isl.peak / 1600f);
            if (isl.volcano) Mountain(s, s.X(isl.x), s.X(isl.z) - 8f * s.pen, 15f * size * s.pen, r, true);
            Scatter(s, isl.x, isl.z, isl.radius, r, sandy ? 11f : high ? 20f : 16f, (x, y, d) =>
            {
                if (isl.volcano && Math.Abs(x - s.X(isl.x)) < 26f * s.pen && Math.Abs(y - s.X(isl.z)) < 20f * s.pen) return;
                if (sandy) { if (d > 2.5f && r.Range(0f, 1f) < 0.55f) Palm(s, x, y, r); }
                else if (high && d > 9f && r.Range(0f, 1f) < 0.8f) Mountain(s, x, y, r.Range(9f, 13f) * size * s.pen, r, false);
                else if (d > 5f && r.Range(0f, 1f) < 0.6f) Tree(s, x, y, r);
            });
        }

        static void MainlandPictures(WorldData w, Sheet s)
        {
            var r = new MapRandom(MapHash.Hash((ulong)(uint)w.seed, 0x3A1DUL));
            Scatter(s, 0f, 0f, w.size * 0.5f, r, 40f, (x, y, d) =>
            {
                if (s.land[(int)y * s.n + (int)x] != 2 || d < 7f) return;
                if (d > 19f && r.Range(0f, 1f) < 0.45f) Mountain(s, x, y, r.Range(13f, 21f) * s.pen, r, false);
                else if (r.Range(0f, 1f) < 0.6f) Tree(s, x, y, r);
            });
        }

        /// <summary>Points over the land within a circle, from north to south: what is nearer covers what is behind.</summary>
        static void Scatter(Sheet s, float wx, float wz, float radius, MapRandom r, float step, Action<float, float, float> put)
        {
            r = new MapRandom(r.NextULong());   // its own numbers: the caller goes on with a copy of the same ones
            float cx = s.X(wx), cy = s.X(wz), reach = radius * s.k;
            step *= s.pen;
            bool odd = false;
            for (float y = cy + reach; y >= cy - reach; y -= step * 0.7f)
            {
                odd = !odd;
                for (float x = cx - reach + (odd ? step * 0.5f : 0f); x <= cx + reach; x += step)
                {
                    float px = x + r.Range(-0.3f, 0.3f) * step, py = y + r.Range(-0.2f, 0.2f) * step;
                    int i = (int)px, j = (int)py;
                    if (i < 0 || j < 0 || i >= s.n || j >= s.n || s.land[j * s.n + i] == 0) continue;
                    int edge = (int)(s.n * Margin + 22 * s.pen);   // whole pictures only, inside the frame
                    if (i < edge || j < edge || i >= s.n - edge || j >= s.n - edge) continue;
                    put(px, py, s.dist[j * s.n + i] == 255 ? Reach : s.dist[j * s.n + i] / 8f);
                }
            }
        }

        /// <summary>A hill drawn as on old charts: two slopes, the right one in shade; a volcano has a flat top and smoke.</summary>
        static void Mountain(Sheet s, float x, float y, float h, MapRandom r, bool volcano)
        {
            float half = h * r.Range(0.62f, 0.8f), top = volcano ? h * 0.16f : 0f, lean = volcano ? 0f : r.Range(-0.12f, 0.12f) * h;
            float px = x + lean, py = y + h;
            for (int j = 0; j <= (int)h; j++)   // the paper inside: hides what is behind
            {
                float t = j / h, l = x - half + (px - top - x + half) * t, e = x + half + (px + top - x - half) * t, m = x + (px - x) * t;
                for (int i = (int)Math.Ceiling(l); i <= e; i++)
                    if (i > m) s.Blend(i, (int)y + j, 178f, 140f, 92f, 0.85f); else s.Blend(i, (int)y + j, 238f, 217f, 174f, 0.9f);
            }
            float bend = h * 0.07f;
            s.Line(x - half, y, (x - half + px - top) * 0.5f + bend, (y + py) * 0.5f - bend, 1.5f, 0.85f);
            s.Line((x - half + px - top) * 0.5f + bend, (y + py) * 0.5f - bend, px - top, py, 1.5f, 0.85f);
            s.Line(px + top, py, (x + half + px + top) * 0.5f - bend, (y + py) * 0.5f - bend, 1.8f, 0.95f);
            s.Line((x + half + px + top) * 0.5f - bend, (y + py) * 0.5f - bend, x + half, y, 1.8f, 0.95f);
            for (int q = 1; q <= 2; q++)
            {
                float t = q / 3f;
                s.Line(px + top + half * t * 0.55f, py - h * (0.2f + t * 0.5f), px + half * t * 0.75f, y + h * 0.1f, 1f, 0.5f);
            }
            if (!volcano) return;
            s.Line(px - top, py, px + top, py - s.pen, 1.5f, 0.9f);
            float sx = px, sy = py + 2f * s.pen;
            for (int q = 0; q < 4; q++)
            {
                float nx = sx + (q % 2 == 0 ? 3f : -1.5f) * s.pen, ny = sy + 4f * s.pen;
                s.Line(sx, sy, nx, ny, 2.2f + q * 0.7f, 0.42f - q * 0.07f);
                sx = nx; sy = ny;
            }
        }

        static void Tree(Sheet s, float x, float y, MapRandom r)
        {
            float p = s.pen, a = r.Range(2.2f, 3.2f) * p, line = 0.9f * p;
            int box = (int)Math.Ceiling(4f * p), up = (int)(5f * p);
            for (int j = -box; j <= box; j++)
                for (int i = -box; i <= box; i++)
                {
                    float d = (float)Math.Sqrt(i * i + j * j);
                    if (d <= a + 0.5f) s.Blend((int)x + i, (int)y + up + j, 142f, 138f, 84f, 0.75f * Math.Min(1f, a + 0.5f - d));
                    if (Math.Abs(d - a) < line) s.Ink((int)x + i, (int)y + up + j, (i > 0 || j < 0 ? 0.75f : 0.4f) * Math.Min(1f, (line - Math.Abs(d - a)) / 0.9f));
                }
            s.Line(x, y, x, y + 5f * p - a, 1.2f, 0.8f);
        }

        static void Palm(Sheet s, float x, float y, MapRandom r)
        {
            float p = s.pen, tx = x + r.Range(-2f, 2f) * p, ty = y + 6f * p;
            s.Line(x, y, tx, ty, 1.2f, 0.8f);
            s.Line(tx, ty, tx - 3.4f * p, ty - 0.6f * p, 1.2f, 0.75f);
            s.Line(tx, ty, tx + 3.4f * p, ty - 0.6f * p, 1.2f, 0.75f);
            s.Line(tx, ty, tx - 2f * p, ty + 2.4f * p, 1.2f, 0.75f);
            s.Line(tx, ty, tx + 2f * p, ty + 2.4f * p, 1.2f, 0.75f);
        }

        // ------------------------------------------------------------------ the rose and the frame

        /// <summary>Where the sea is widest.</summary>
        static Rose FindRose(WorldData w)
        {
            var best = new Rose();
            float half = w.size * 0.5f;
            for (int j = 1; j < 50; j++)
                for (int i = 1; i < 50; i++)
                {
                    float x = (i / 50f - 0.5f) * w.size, z = (j / 50f - 0.5f) * w.size;
                    float room = Math.Min(half - Math.Abs(x), half - Math.Abs(z)) - w.size * 0.03f;
                    foreach (var isl in w.islands) room = Math.Min(room, Dist(isl.x - x, isl.z - z) - isl.radius);
                    for (int a = 0; a < w.mainland.Length && room > best.radius; a += 2) room = Math.Min(room, Dist(w.mainland[a] - x, w.mainland[a + 1] - z));
                    if (room > best.radius && !Inside(w.mainland, x, z)) best = new Rose { x = x, z = z, radius = room };
                }
            best.radius = Math.Min(best.radius * 0.72f, w.size * 0.05f);
            return best;
        }

        static float Dist(float x, float z) => (float)Math.Sqrt(x * x + z * z);

        static bool Inside(float[] ring, float x, float z)
        {
            bool inside = false;
            for (int a = 0, b = ring.Length - 2; a < ring.Length; b = a, a += 2)
                if (ring[a + 1] > z != ring[b + 1] > z && x < ring[a] + (ring[b] - ring[a]) * (z - ring[a + 1]) / (ring[b + 1] - ring[a + 1])) inside = !inside;
            return inside;
        }

        static void DrawRose(Sheet s, Rose rose)
        {
            float cx = s.X(rose.x), cy = s.X(rose.z), R = rose.radius * s.k;
            if (R < 12f * s.pen) return;
            for (int q = 0; q < 32; q++)   // the lines of the winds over the whole sea
            {
                double a = q * Math.PI / 16;
                float dx = (float)Math.Sin(a), dy = (float)Math.Cos(a);
                s.Line(cx + dx * R, cy + dy * R, cx + dx * s.n * 1.5f, cy + dy * s.n * 1.5f, 1.4f, q % 4 == 0 ? 0.24f : 0.13f, true);
            }
            foreach (var (share, width) in new[] { (1f, 2f), (0.94f, 1.2f), (0.55f, 1.2f), (0.3f, 1.5f) })
                for (int q = 0; q < 96; q++)
                {
                    double a = q * Math.PI / 48, b = (q + 1) * Math.PI / 48;
                    s.Line(cx + (float)Math.Sin(a) * R * share, cy + (float)Math.Cos(a) * R * share, cx + (float)Math.Sin(b) * R * share, cy + (float)Math.Cos(b) * R * share, width, 0.7f);
                }
            for (int q = 0; q < 72; q++)
            {
                double a = q * Math.PI / 36;
                float dx = (float)Math.Sin(a), dy = (float)Math.Cos(a);
                s.Line(cx + dx * R * 0.94f, cy + dy * R * 0.94f, cx + dx * R, cy + dy * R, 1.2f, 0.7f);
            }
            for (int pass = 0; pass < 3; pass++)   // sixteen points, the main four on top
                for (int q = 0; q < 16; q++)
                {
                    if ((q % 4 == 0 ? 2 : q % 2 == 0 ? 1 : 0) != pass) continue;
                    double a = q * Math.PI / 8;
                    float length = R * (pass == 2 ? 0.92f : pass == 1 ? 0.7f : 0.5f), wide = R * (pass == 2 ? 0.13f : 0.1f);
                    Point(s, cx, cy, (float)Math.Sin(a), (float)Math.Cos(a), length, wide);
                }
        }

        /// <summary>One ray of the star: its left half light, its right half dark.</summary>
        static void Point(Sheet s, float cx, float cy, float dx, float dy, float length, float wide)
        {
            float waist = wide * 1.25f;   // the ray is widest here
            int box = (int)length + 2;
            for (int j = -box; j <= box; j++)
                for (int i = -box; i <= box; i++)
                {
                    float along = i * dx + j * dy, side = i * dy - j * dx;
                    if (along < 0f || along > length) continue;
                    float room = along < waist ? wide * along / waist : wide * (length - along) / (length - waist);
                    float over = room - Math.Abs(side) + 0.5f;
                    if (over <= 0f) continue;
                    float a = Math.Min(1f, over);
                    if (side > 0f) s.Blend((int)cx + i, (int)cy + j, 96f, 56f, 32f, a); else s.Blend((int)cx + i, (int)cy + j, 232f, 210f, 166f, a);
                }
            float tx = cx + dx * length, ty = cy + dy * length, bx = cx + dx * waist, by = cy + dy * waist;
            s.Line(tx, ty, bx - dy * wide, by + dx * wide, 1.2f, 0.85f);
            s.Line(tx, ty, bx + dy * wide, by - dx * wide, 1.2f, 0.85f);
            s.Line(cx, cy, tx, ty, 1f, 0.7f);
        }

        static void Frame(Sheet s)
        {
            int n = s.n;
            float a = n * 0.008f, b = n * 0.0125f, c = n * Margin;
            foreach (var (at, width) in new[] { (a, 3f), (b, 2f), (c, 1.4f) })
            {
                float e = n - 1 - at;
                s.Line(at, at, e, at, width, 0.85f); s.Line(at, e, e, e, width, 0.85f);
                s.Line(at, at, at, e, width, 0.85f); s.Line(e, at, e, e, width, 0.85f);
            }
            float step = (n - 2 * a) / 40f;   // every 5 km another colour, as the degrees of a chart
            for (int q = 0; q < 40; q += 2)
                for (int t = (int)(a + q * step); t < a + (q + 1) * step; t++)
                    for (int d = (int)a; d < b; d++)
                    {
                        s.Ink(t, d, 0.7f); s.Ink(t, n - 1 - d, 0.7f);
                        s.Ink(d, t, 0.7f); s.Ink(n - 1 - d, t, 0.7f);
                    }
        }
    }
}
