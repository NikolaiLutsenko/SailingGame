using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>
    /// Droplet hydraulic erosion (the well-known particle method, own implementation): each droplet starts on land,
    /// runs downhill, picks up soil on steep fast stretches and drops it where it slows down. A droplet that reaches
    /// the sea stops there and its load is carried off.
    /// Heights are scaled to "erosion units" (h / heightScale) so the classic constants work at any cell size.
    /// </summary>
    public static class HydraulicErosion
    {
        [Serializable]
        public class Params
        {
            public float inertia = 0.05f;
            public float capacity = 4f;
            public float minCapacity = 0.01f;
            public float erodeSpeed = 0.15f;
            public float depositSpeed = 0.25f;
            public float evaporate = 0.015f;
            public float gravity = 4f;
            public int lifetime = 40;
            public int radius = 3;
            /// <summary>Meters per erosion unit = cellSize × this.</summary>
            public float heightScalePerCell = 30f;
            /// <summary>Droplets stop (and their load is carried off) this deep under the sea, m.</summary>
            public float seaStop = 0.2f;
        }

        public static void Run(float[] h, int res, float cellSize, float dropletsPerLandCell, ulong seed, Params p)
        {
            float scale = cellSize * p.heightScalePerCell;
            float inv = 1f / scale;
            float seaStop = -p.seaStop * inv;

            var land = new List<int>();
            for (int i = 0; i < h.Length; i++)
                if (h[i] > 0.5f) land.Add(i);
            if (land.Count == 0) return;
            for (int i = 0; i < h.Length; i++) h[i] *= inv;

            // erosion brush: offsets within the radius and normalized weights
            int rad = Math.Max(1, p.radius);
            var bOff = new List<int>(); var bDx = new List<int>(); var bDy = new List<int>(); var bW = new List<float>();
            float wSum = 0f;
            for (int dy = -rad; dy <= rad; dy++)
                for (int dx = -rad; dx <= rad; dx++)
                {
                    float d = (float)Math.Sqrt(dx * dx + dy * dy);
                    if (d > rad) continue;
                    float w = 1f - d / rad;
                    bDx.Add(dx); bDy.Add(dy); bW.Add(w); wSum += w;
                }
            for (int i = 0; i < bW.Count; i++) bW[i] /= wSum;

            var rng = new MapRandom(seed);
            int droplets = (int)(land.Count * dropletsPerLandCell);
            for (int n = 0; n < droplets; n++)
            {
                int start = land[rng.Range(0, land.Count)];
                float posX = start % res + rng.NextFloat();
                float posY = start / res + rng.NextFloat();
                float dirX = 0f, dirY = 0f, speed = 1f, water = 1f, sediment = 0f;

                for (int life = 0; life < p.lifetime; life++)
                {
                    int nodeX = (int)posX, nodeY = (int)posY;
                    float offX = posX - nodeX, offY = posY - nodeY;
                    float height = Sample(h, res, posX, posY, out float gx, out float gy);

                    dirX = dirX * p.inertia - gx * (1f - p.inertia);
                    dirY = dirY * p.inertia - gy * (1f - p.inertia);
                    float len = (float)Math.Sqrt(dirX * dirX + dirY * dirY);
                    if (len < 1e-6f) break;
                    dirX /= len; dirY /= len;
                    posX += dirX; posY += dirY;
                    if (posX < 1f || posY < 1f || posX >= res - 2 || posY >= res - 2) break;

                    float newHeight = Sample(h, res, posX, posY, out _, out _);
                    float deltaH = newHeight - height;
                    float cap = Math.Max(-deltaH * speed * water * p.capacity, p.minCapacity);

                    if (sediment > cap || deltaH > 0f)
                    {
                        float amount = deltaH > 0f ? Math.Min(deltaH, sediment) : (sediment - cap) * p.depositSpeed;
                        sediment -= amount;
                        Deposit(h, res, nodeX, nodeY, offX, offY, amount);
                    }
                    else
                    {
                        float amount = Math.Min((cap - sediment) * p.erodeSpeed, -deltaH);
                        for (int b = 0; b < bW.Count; b++)
                        {
                            int cx = nodeX + bDx[b], cy = nodeY + bDy[b];
                            if (cx < 0 || cy < 0 || cx >= res || cy >= res) continue;
                            int idx = cy * res + cx;
                            float take = amount * bW[b];
                            if (h[idx] < take) take = Math.Max(0f, h[idx]);   // never dig a land cell below sea level
                            h[idx] -= take;
                            sediment += take;
                        }
                    }

                    speed = (float)Math.Sqrt(Math.Max(0f, speed * speed - deltaH * p.gravity));
                    water *= 1f - p.evaporate;

                    // reached the sea: the load is carried off (dumping it at one point grew sand spikes off every
                    // low coast); beaches come from the biome mask instead
                    if (newHeight < seaStop) break;
                }
            }

            for (int i = 0; i < h.Length; i++) h[i] *= scale;
        }

        static float Sample(float[] h, int res, float x, float y, out float gx, out float gy)
        {
            int cx = (int)x, cy = (int)y;
            float fx = x - cx, fy = y - cy;
            int i = cy * res + cx;
            float nw = h[i], ne = h[i + 1], sw = h[i + res], se = h[i + res + 1];
            gx = (ne - nw) * (1f - fy) + (se - sw) * fy;
            gy = (sw - nw) * (1f - fx) + (se - ne) * fx;
            return nw * (1f - fx) * (1f - fy) + ne * fx * (1f - fy) + sw * (1f - fx) * fy + se * fx * fy;
        }

        static void Deposit(float[] h, int res, int cx, int cy, float fx, float fy, float amount)
        {
            if (amount <= 0f || cx < 0 || cy < 0 || cx >= res - 1 || cy >= res - 1) return;
            int i = cy * res + cx;
            h[i] += amount * (1f - fx) * (1f - fy);
            h[i + 1] += amount * fx * (1f - fy);
            h[i + res] += amount * (1f - fx) * fy;
            h[i + res + 1] += amount * fx * fy;
        }
    }
}
