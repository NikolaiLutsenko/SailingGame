using System;
using SailingGame.MapGen;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// A small picture of a map for the pre-battle window: land by biome with relief shading, water by depth (the same
    /// depth bands as Tools/MapGenPreview), the sea floor showing through the shallows. North is up. Uses no Unity API
    /// but <see cref="Color32"/> and <see cref="Vector2"/>, so it runs on the map's worker thread.
    /// </summary>
    public static class MapMinimap
    {
        // Depth bands: what each means for the ships (PLAN_MapGen.md, depth scale)
        static readonly (float depth, float r, float g, float b)[] WaterBands =
        {
            (3.5f, 168f, 214f, 196f),   // even a frigate grounds
            (8.5f, 112f, 190f, 194f),   // frigates pass, ships of the line ground
            (20f, 62f, 150f, 184f),     // navigable for all
        };


        /// <summary>
        /// The colour of the land at a point (0…255 each, before shading). v16: blended between the four map cells
        /// round the point, so the borders of forest, grass and sand are smooth lines instead of 16 m squares.
        /// False if none of the four cells is land.
        /// </summary>
        public static bool LandColor(MapData m, float wx, float wz, out float r, out float g, out float b)
        {
            float fx = Math.Clamp((wx - m.origin) / m.cellSize, 0f, m.resolution - 1.001f);
            float fz = Math.Clamp((wz - m.origin) / m.cellSize, 0f, m.resolution - 1.001f);
            int i = (int)fx, j = (int)fz;
            float tx = fx - i, tz = fz - j;
            // smoother than bilinear: the border keeps to the middle between the cells
            tx = tx * tx * (3f - 2f * tx); tz = tz * tz * (3f - 2f * tz);
            r = g = b = 0f;
            float sum = 0f;
            var moist = m.Moisture;
            for (int q = 0; q < 4; q++)
            {
                int k = (j + (q >> 1)) * m.resolution + i + (q & 1);
                float w = ((q & 1) == 0 ? 1f - tx : tx) * ((q >> 1) == 0 ? 1f - tz : tz);
                float cr, cg, cb;
                // M19.29: dry land is straw grass and open olive woods, wet land is dark forest
                float mo = moist != null ? moist[k] : 0.5f;
                float dry = Math.Clamp((0.5f - mo) * 2.2f, 0f, 1f), wet = Math.Clamp((mo - 0.5f) * 2.2f, 0f, 1f);
                switch ((Biome)m.biome[k])
                {
                    case Biome.Sand: cr = 226; cg = 208; cb = 156; break;
                    case Biome.Grass:
                        cr = 140 + 50 * dry - 22 * wet; cg = 158 + 6 * dry - 8 * wet; cb = 84 + 14 * dry - 14 * wet; break;
                    case Biome.Forest:
                        cr = 54 + 84 * dry - 14 * wet; cg = 94 + 42 * dry - 12 * wet; cb = 46 + 30 * dry - 6 * wet; break;
                    case Biome.Rock: cr = 138; cg = 126; cb = 112; break;
                    case Biome.Cliff: cr = 104; cg = 92; cb = 82; break;
                    default: continue;   // a sea cell
                }
                r += cr * w; g += cg * w; b += cb * w; sum += w;
            }
            if (sum <= 1e-4f) return false;
            r /= sum; g /= sum; b /= sum;
            return true;
        }

        /// <summary>RGBA pixels, row 0 = the south edge (as Texture2D rows go).</summary>
        /// <param name="danger">v16: water shallower than this is hatched and outlined in red — where the player's ship
        /// grounds (ShipCollisions.SafeDepth); 0 = no marking</param>
        public static Color32[] Pixels(MapData m, int px, float danger = 0f)
        {
            int hatch = Math.Max(4, px / 90);
            _ = m.Moisture;   // made here, before the rows run in parallel
            var result = new Color32[px * px];
            float step = m.size / px, e = m.cellSize;
            // rows in parallel (PLAN_Perf step 6: the two minimaps took 0.4 s on one thread); each row its own pixels
            System.Threading.Tasks.Parallel.For(0, px, SailingGame.MapGen.MapThreads.Options, y =>
            {
                float z = m.origin + (y + 0.5f) * step;
                for (int x = 0; x < px; x++)
                {
                    float wx = m.origin + (x + 0.5f) * step;
                    float h = m.Sample(wx, z);
                    float gx = (m.Sample(wx + e, z) - m.Sample(wx - e, z)) / (2f * e);
                    float gz = (m.Sample(wx, z + e) - m.Sample(wx, z - e)) / (2f * e);
                    // light from the north-west, relief exaggerated so heights read on a small map
                    float nx = -gx * 2f, nz = -gz * 2f;
                    float inv = 1f / MathF.Sqrt(nx * nx + 1f + nz * nz);
                    float lit = (nx * -0.58f + 0.57f + nz * 0.58f) * inv;
                    float shade = 0.35f + 0.95f * MathF.Max(0f, lit);

                    int ci = Math.Clamp((int)((wx - m.origin) / m.cellSize + 0.5f), 0, m.resolution - 1);
                    int cj = Math.Clamp((int)((z - m.origin) / m.cellSize + 0.5f), 0, m.resolution - 1);
                    var biome = (Biome)m.biome[cj * m.resolution + ci];

                    float r, g, b;
                    if (h >= 0f)
                    {
                        if (!LandColor(m, wx, z, out r, out g, out b)) { r = 226; g = 208; b = 156; }
                        float t = MathF.Min(1f, h / 220f);
                        r = (r + 40 * t) * shade; g = (g + 18 * t) * shade; b = (b + 10 * t) * shade;
                        if (h < 0.4f) { r = 70; g = 62; b = 50; }   // waterline
                    }
                    else
                    {
                        float d = -h;
                        r = g = b = -1;
                        foreach (var band in WaterBands)
                            if (d < band.depth) { r = band.r; g = band.g; b = band.b; break; }
                        if (r < 0)
                        {
                            float t = MathF.Min(1f, (d - 20f) / 45f);
                            r = 34 - 22 * t; g = 118 - 58 * t; b = 168 - 62 * t;
                        }
                        if (biome == Biome.Reef) { r = r * 0.3f + 214 * 0.7f; g = g * 0.3f + 112 * 0.7f; b = b * 0.3f + 104 * 0.7f; }
                        else
                        {
                            float vis = 0.12f + 0.38f * MathF.Exp(-d / 9f);
                            (float br, float bg, float bb) = biome switch
                            {
                                Biome.SeabedSand => (236f, 222f, 168f),
                                Biome.SeabedRock => (60f, 58f, 62f),
                                Biome.SeabedMud => (96f, 92f, 52f),
                                _ => (r, g, b),
                            };
                            r += (br - r) * vis; g += (bg - g) * vis; b += (bb - b) * vis;
                        }
                        float ws = 0.88f + 0.12f * MathF.Min(1.2f, shade);
                        r *= ws; g *= ws; b *= ws;
                        if (danger > 0f && d < danger)
                        {
                            // where this ship grounds: red hatching, and a red line along the edge of the safe water
                            bool edge = -m.Sample(wx + step, z) >= danger || -m.Sample(wx - step, z) >= danger
                                     || -m.Sample(wx, z + step) >= danger || -m.Sample(wx, z - step) >= danger;
                            float a = edge ? 0.85f : (x + y) % hatch == 0 ? 0.45f : 0.08f;
                            r += (196f - r) * a; g += (52f - g) * a; b += (44f - b) * a;
                        }
                    }
                    // the career's window lies on the coarse chart of the world (Far): its edge runs into it
                    float rim = m.world ? MathF.Min(1f, Math.Min(Math.Min(x, px - 1 - x), Math.Min(y, px - 1 - y)) / (px * 0.08f)) : 1f;
                    result[y * px + x] = new Color32(B(r), B(g), B(b), B(255f * rim * rim * (3f - 2f * rim)));
                }
            });
            return result;
        }

        public const int FarSize = 512;

        /// <summary>The career's world past the window, coarse: the islands by their models' heights, their shoals by the distance
        /// to the shore (as FarShoal, FarIslands.hlsl). <paramref name="land"/>: FarLand.LandMap, height and distance.</summary>
        public static Color32[] Far(float[] land, int n, float side)
        {
            int by = n / FarSize;
            float texel = side / n;
            var result = new Color32[FarSize * FarSize];
            float H(int i, int j) => land[(Math.Clamp(j, 0, n - 1) * n + Math.Clamp(i, 0, n - 1)) * 2];
            System.Threading.Tasks.Parallel.For(0, FarSize, SailingGame.MapGen.MapThreads.Options, y =>
            {
                for (int x = 0; x < FarSize; x++)
                {
                    float r = 0f, g = 0f, b = 0f;
                    for (int q = 0; q < by * by; q++)
                    {
                        int i = x * by + q % by, j = y * by + q / by;
                        float h = H(i, j), cr, cg, cb;
                        if (h > 0f)
                        {
                            float nx = -(H(i + 1, j) - H(i - 1, j)) / texel, nz = -(H(i, j + 1) - H(i, j - 1)) / texel;
                            float shade = 0.35f + 0.95f * MathF.Max(0f, (nx * -0.58f + 0.57f + nz * 0.58f) / MathF.Sqrt(nx * nx + 1f + nz * nz));
                            float t = MathF.Min(1f, h / 220f), wood = Math.Clamp((h - 3f) / 9f, 0f, 1f);
                            cr = (226f + (84f - 226f) * wood + 40f * t) * shade; cg = (208f + (116f - 208f) * wood + 18f * t) * shade; cb = (156f + (60f - 156f) * wood + 10f * t) * shade;
                        }
                        else
                        {
                            float d = MathF.Min(2f + land[(j * n + i) * 2 + 1] * 0.05f, 50f), t = Math.Clamp((d - 20f) / 45f, 0f, 1f);   // 50 m: the world's floor
                            (cr, cg, cb) = (34f - 22f * t, 118f - 58f * t, 168f - 62f * t);
                            foreach (var band in WaterBands)
                                if (d < band.depth) { (cr, cg, cb) = (band.r, band.g, band.b); break; }
                            // the floor seen through, as in Pixels: sand, deeper mud
                            float vis = 0.12f + 0.38f * MathF.Exp(-d / 9f), mud = Math.Clamp((d - 12f) / 12f, 0f, 1f);
                            cr = 0.987f * (cr + (236f - 140f * mud - cr) * vis);
                            cg = 0.987f * (cg + (222f - 130f * mud - cg) * vis);
                            cb = 0.987f * (cb + (168f - 116f * mud - cb) * vis);
                        }
                        r += cr; g += cg; b += cb;
                    }
                    float k = 1f / (by * by);
                    result[y * FarSize + x] = new Color32(B(r * k), B(g * k), B(b * k), 255);
                }
            });
            return result;
        }

        /// <summary>The northern map (M21): the sea, the floes by how thick they lie, the icebergs white with a dark rim — the giants in their true outlines, the rest as dots.</summary>
        public static Color32[] Ice(MapData m, int px)
        {
            var ice = m.ice;
            var result = new Color32[px * px];
            for (int y = 0; y < px; y++)
                for (int x = 0; x < px; x++)
                {
                    float d = ice.density[y * ice.res / px * ice.res + x * ice.res / px] / 255f;
                    result[y * px + x] = new Color32(B(14 + 136 * d), B(62 + 110 * d), B(104 + 82 * d), 255);
                }
            float k = px / ice.size;
            // the large floes (M21.8) in their outlines
            for (int y = 0; y < px; y++)
                for (int x = 0; x < px; x++)
                    if (ice.FloeAt(m.origin + (x + 0.5f) / k, m.origin + (y + 0.5f) / k, 0f)) result[y * px + x] = new Color32(204, 218, 228, 255);
            // at least a pixel and a bit, so that the small ones are seen; the rims first, the ice over all of them
            for (int pass = 0; pass < 2; pass++)
                foreach (var b in ice.bergs)
                {
                    float rim = pass == 0 ? 0.9f : 0f, r = MathF.Max(b.Radius * k, 0.7f) + rim;
                    float cx = (b.x - m.origin) * k - 0.5f, cy = (b.z - m.origin) * k - 0.5f;
                    var c = pass == 0 ? new Color32(16, 46, 78, 255) : new Color32(250, 253, 255, 255);
                    var outline = b.shape >= IceMap.OrdinaryShapes ? Outline(b, k) : null;
                    for (int y = Math.Max(0, (int)(cy - r)); y <= Math.Min(px - 1, (int)(cy + r) + 1); y++)
                        for (int x = Math.Max(0, (int)(cx - r)); x <= Math.Min(px - 1, (int)(cx + r) + 1); x++)
                            if ((x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r && (outline == null || Within(outline, x - cx, y - cy, rim)))
                                result[y * px + x] = c;
                }
            return result;
        }

        /// <summary>
        /// The floes past the northern map's edge as one colour (issue #25, M21.5): there they lie everywhere, thickness
        /// 0.55 + 0.4 × the mirrored edge (World/IceField.FloesAt), so — the mean over the outer 500 m, coloured as <see cref="Ice"/>.
        /// </summary>
        public static Color32 IceBeyond(MapData m)
        {
            var ice = m.ice;
            int band = Math.Clamp((int)MathF.Ceiling(500f / MathF.Max(ice.cell, 1f)), 1, ice.res / 2);
            double sum = 0;
            int n = 0;
            for (int y = 0; y < ice.res; y++)
                for (int x = 0; x < ice.res; x++)
                {
                    if (x >= band && x < ice.res - band && y >= band && y < ice.res - band) continue;
                    sum += ice.density[y * ice.res + x];
                    n++;
                }
            float d = 0.55f + 0.4f * (n > 0 ? (float)(sum / n) / 255f : 0.5f);
            return new Color32(B(14 + 136 * d), B(62 + 110 * d), B(104 + 82 * d), 255);
        }

        /// <summary>A berg's waterline on the map, pixels from its centre (turned as World/IceField turns it).</summary>
        static Vector2[] Outline(IceMap.Berg b, float k)
        {
            var line = BergForge.All[b.shape].waterline;
            var result = new Vector2[line.Count];
            float yaw = b.yaw * (MathF.PI / 180f), cos = MathF.Cos(yaw), sin = MathF.Sin(yaw);
            for (int i = 0; i < result.Length; i++)
            {
                float x = line[i].X * b.rx * k, z = line[i].Z * b.rz * k;
                result[i] = new Vector2(x * cos + z * sin, z * cos - x * sin);
            }
            return result;
        }

        /// <summary>Is the point inside the outline or no farther from it than the rim.</summary>
        static bool Within(Vector2[] line, float x, float y, float rim)
        {
            bool inside = false;
            for (int i = 0, j = line.Length - 1; i < line.Length; j = i++)
            {
                float ax = line[j].x - x, ay = line[j].y - y, bx = line[i].x - x, by = line[i].y - y;
                if (ay > 0f != by > 0f && ax + (bx - ax) * ay / (ay - by) > 0f) inside = !inside;
                if (rim <= 0f) continue;
                float ex = bx - ax, ey = by - ay;
                float t = Math.Clamp(-(ax * ex + ay * ey) / MathF.Max(ex * ex + ey * ey, 1e-9f), 0f, 1f);
                float qx = ax + ex * t, qy = ay + ey * t;
                if (qx * qx + qy * qy <= rim * rim) return true;
            }
            return inside;
        }

        static byte B(float v) => (byte)Math.Clamp((int)(v + 0.5f), 0, 255);
    }
}
