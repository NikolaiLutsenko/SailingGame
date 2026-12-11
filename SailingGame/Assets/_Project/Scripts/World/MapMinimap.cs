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

        /// <summary>RGBA pixels, row 0 = the south edge (as Texture2D rows go).</summary>
        public static Color32[] Pixels(MapData m, int px)
        {
            var result = new Color32[px * px];
            float step = m.size / px, e = m.cellSize;
            // rows in parallel (PLAN_Perf step 6: the two minimaps took 0.4 s on one thread); each row its own pixels
            System.Threading.Tasks.Parallel.For(0, px, y =>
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
                        switch (biome)
                        {
                            case Biome.Sand: r = 226; g = 208; b = 156; break;
                            case Biome.Grass: r = 140; g = 158; b = 84; break;
                            case Biome.Forest: r = 54; g = 94; b = 46; break;
                            case Biome.Rock: r = 138; g = 126; b = 112; break;
                            default: r = 104; g = 92; b = 82; break;   // cliff
                        }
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
                    }
                    result[y * px + x] = new Color32(B(r), B(g), B(b), 255);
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
