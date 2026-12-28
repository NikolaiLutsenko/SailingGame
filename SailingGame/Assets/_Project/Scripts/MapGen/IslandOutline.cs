using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>
    /// The coast of an island without its terrain (MECHANICS.md M22): <see cref="Island.LandMask"/> on a coarse grid about the
    /// island's center, its zero line as closed rings, and the places fit for a port. Meters from the center.
    /// </summary>
    static class IslandOutline
    {
        internal const float None = -1e9f;
        const float OffshoreMargin = 1300f;   // water kept round the island: the anchorages lie there

        /// <param name="ports">where ports are wanted, x, z from the center: their sites come first, in this order (none fit: one whose score is <see cref="None"/>);
        /// null: the best places of the coast</param>
        public static void Trace(IslandPassport p, Island isl, WorldSettings s, List<(float x, float z)> ports = null)
        {
            float scale = s.terrain.worldScale;
            float half = isl.BoundRadius * scale + OffshoreMargin;
            int res = Math.Max(120, Math.Min(isl.foot != null ? 420 : 260, (int)(2f * half / 40f)));
            float cell = 2f * half / (res - 1);
            int n = res * res;
            var m = new float[n];
            var cliff = new float[n];
            for (int j = 1; j < res - 1; j++)
                for (int i = 1; i < res - 1; i++)
                {
                    // only the sign matters away from the coast
                    float x = (i * cell - half) / scale, z = (j * cell - half) / scale;
                    int sure = isl.Surely(x, z, 3f * cell / scale);
                    m[j * res + i] = sure != 0 ? sure : isl.LandMask(x, z, out cliff[j * res + i]);
                }
            for (int q = 0; q < res; q++) m[q] = m[n - 1 - q] = m[q * res] = m[q * res + res - 1] = -1f;

            // the terrain generator sinks these too
            float least = isl.type == IslandArchetype.Atoll ? s.atollIsletArea : s.terrain.minIslandArea * scale * scale;
            DropSmallLand(m, res, least / (cell * cell));
            p.outline = Rings(m, res, cell, half);
            p.sites = isl.foot != null && ports == null ? new PortSite[0] : Sites(m, cliff, res, cell, half, isl, s, ports);
        }

        internal static void DropSmallLand(float[] m, int res, float minCells)
        {
            var seen = new bool[m.Length];
            var piece = new List<int>();
            for (int start = 0; start < m.Length; start++)
            {
                if (seen[start] || m[start] < 0f) continue;
                piece.Clear(); piece.Add(start); seen[start] = true;
                for (int q = 0; q < piece.Count; q++)   // no land on the grid's rim: the neighbours always exist
                {
                    int k = piece[q];
                    Visit(k - 1); Visit(k + 1); Visit(k - res); Visit(k + res);
                }
                if (piece.Count < minCells) foreach (int k in piece) m[k] = -0.01f - m[k];
            }
            void Visit(int k)
            {
                if (seen[k] || m[k] < 0f) return;
                seen[k] = true; piece.Add(k);
            }
        }

        /// <summary>Marching squares: every crossing of a grid edge starts exactly one segment, land on its left.</summary>
        internal static float[][] Rings(float[] m, int res, float cell, float half)
        {
            var next = new int[m.Length * 2];   // edge 2k: from k to k + 1; edge 2k + 1: from k to k + res
            for (int e = 0; e < next.Length; e++) next[e] = -1;
            var corner = new int[4];
            var edge = new int[4];
            for (int j = 0; j < res - 1; j++)
                for (int i = 0; i < res - 1; i++)
                {
                    int k = j * res + i;
                    corner[0] = k; corner[1] = k + 1; corner[2] = k + res + 1; corner[3] = k + res;
                    edge[0] = 2 * k; edge[1] = 2 * (k + 1) + 1; edge[2] = 2 * (k + res); edge[3] = 2 * k + 1;
                    for (int c = 0; c < 4; c++)
                    {
                        if (m[corner[c]] < 0f || m[corner[(c + 1) & 3]] >= 0f) continue;   // leaves the land here
                        int b = c;
                        while (m[corner[b]] >= 0f) b = (b + 3) & 3;                          // and came onto it there
                        next[edge[c]] = edge[b];
                    }
                }
            var rings = new List<float[]>();
            var pts = new List<float>();
            for (int start = 0; start < next.Length; start++)
            {
                if (next[start] < 0) continue;
                pts.Clear();
                for (int e = start; next[e] >= 0;)
                {
                    int k = e >> 1, o = (e & 1) == 0 ? k + 1 : k + res;
                    float t = m[k] / (m[k] - m[o]);
                    pts.Add((k % res + ((e & 1) == 0 ? t : 0f)) * cell - half);
                    pts.Add((k / res + ((e & 1) == 0 ? 0f : t)) * cell - half);
                    int to = next[e];
                    next[e] = -1;
                    e = to;
                }
                if (pts.Count >= 12) rings.Add(pts.ToArray());   // under six points: a puddle of one cell
            }
            return rings.ToArray();
        }

        static PortSite[] Sites(float[] m, float[] cliff, int res, float cell, float half, Island isl, WorldSettings s, List<(float x, float z)> ports)
        {
            if (isl.type == IslandArchetype.Cay || isl.type == IslandArchetype.Atoll) return new PortSite[0];
            float scale = s.terrain.worldScale;
            int n = m.Length;
            var land = new bool[n];
            for (int k = 0; k < n; k++) land[k] = m[k] >= 0f;
            var off = new float[n];
            var near = new int[n];
            DistanceField.Compute(land, res, off, near);

            // deep water joined to the open sea by deep water, a ship's turning room from every shore
            var deep = new bool[n];
            for (int k = 0; k < n; k++)
            {
                if (land[k] || near[k] < 0 || off[k] * cell < 100f + cell) continue;
                isl.Shelf(cliff[near[k]], out float w, out float d, out float drop, out float curve);
                deep[k] = -Island.SeaFloor(off[k] * cell / scale, w, d, drop, curve) >= s.anchorDepth;
            }
            var open = new bool[n];
            var queue = new List<int> { 0 };
            open[0] = true;
            for (int q = 0; q < queue.Count; q++)
            {
                int k = queue[q], i = k % res, j = k / res;
                if (i > 0) Visit(k - 1);
                if (i < res - 1) Visit(k + 1);
                if (j > 0) Visit(k - res);
                if (j < res - 1) Visit(k + res);
            }
            void Visit(int k)
            {
                if (open[k] || !deep[k]) return;
                open[k] = true; queue.Add(k);
            }
            var toDeep = new float[n];
            var anchor = new int[n];
            DistanceField.Compute(open, res, toDeep, anchor);

            var found = new List<PortSite>();
            for (int j = 1; j < res - 1; j++)
                for (int i = 1; i < res - 1; i++)
                {
                    int k = j * res + i;
                    if (!land[k] || (land[k - 1] && land[k + 1] && land[k - res] && land[k + res])) continue;
                    float reach = toDeep[k] * cell;
                    if (anchor[k] < 0 || reach > 900f || cliff[k] > 0.6f) continue;
                    // the way out to the anchorage is water, not a spit of land
                    int ai = anchor[k] % res, aj = anchor[k] / res, steps = Math.Max(2, (int)toDeep[k]);
                    bool blocked = false;
                    for (int q = 1; q <= steps && !blocked; q++)
                    {
                        float t = q / (float)steps;
                        blocked = t * toDeep[k] > 1.5f && land[(int)Math.Round(j + (aj - j) * t) * res + (int)Math.Round(i + (ai - i) * t)];
                    }
                    if (blocked) continue;
                    var site = new PortSite { x = i * cell - half, z = j * cell - half, anchorX = ai * cell - half, anchorZ = aj * cell - half };
                    site.shelter = Shelter(land, res, i + (ai - i) * 0.5f, j + (aj - j) * 0.5f, 2000f / cell);
                    site.score = 1.6f * site.shelter - reach / 1000f - 0.6f * cliff[k] - 0.25f * isl.Windward(site.x / scale, site.z / scale);
                    found.Add(site);
                }
            found.Sort((a, b) => a.score != b.score ? b.score.CompareTo(a.score) : a.x != b.x ? a.x.CompareTo(b.x) : a.z.CompareTo(b.z));
            var best = new List<PortSite>();
            if (ports != null)
            {
                foreach (var (px, pz) in ports)
                {
                    float least = float.MaxValue;
                    PortSite at = default;
                    foreach (var f in found)
                    {
                        float d = (float)Math.Sqrt(Sq(f.x - px) + Sq(f.z - pz)) / 1000f, v = d - f.score;
                        bool taken = false;
                        foreach (var b in best) taken |= b.score > None && Sq(b.x - f.x) + Sq(b.z - f.z) < Sq(2500f);
                        if (d < 4f && v < least && !taken) { least = v; at = f; }
                    }
                    best.Add(least < float.MaxValue ? at : new PortSite { score = None });
                }
                return best.ToArray();
            }
            foreach (var f in found)
            {
                bool close = false;
                foreach (var b in best) close |= Sq(b.x - f.x) + Sq(b.z - f.z) < Sq(2500f);
                if (!close) best.Add(f);
                if (best.Count == 6) break;
            }
            return best.ToArray();
        }

        static float Shelter(bool[] land, int res, float ci, float cj, float reach)
        {
            const int rays = 24;
            int hit = 0;
            for (int a = 0; a < rays; a++)
            {
                float dx = (float)Math.Cos(a * 6.2831853f / rays), dz = (float)Math.Sin(a * 6.2831853f / rays);
                for (float r = 1f; r <= reach; r += 1f)
                {
                    int i = (int)Math.Round(ci + dx * r), j = (int)Math.Round(cj + dz * r);
                    if (i < 0 || j < 0 || i >= res || j >= res) break;
                    if (land[j * res + i]) { hit++; break; }
                }
            }
            return hit / (float)rays;
        }

        static float Sq(float v) => v * v;
    }
}
