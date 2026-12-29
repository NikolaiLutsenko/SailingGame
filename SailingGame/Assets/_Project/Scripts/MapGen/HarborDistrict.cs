using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>The geometry and local earthworks for a harbor trial. Coordinates in a plan are world metres.</summary>
    [Serializable]
    public sealed class HarborDistrict
    {
        internal const float DigDepth = 10.8f;
        const float Shoulder = 64f, BankHeight = 2.55f;
        /// <summary>Among the career's shoals the fairway's sides are long and uneven: a trench was seen through the water (the user, 2026-12-28).</summary>
        const float LongShoulder = 170f;

        [Serializable]
        public class Area
        {
            public float x, z, yaw, width, length;

            public (float x, float z) Point(float across, float forward)
            {
                float angle = yaw * ((float)Math.PI / 180f);
                float cos = (float)Math.Cos(angle), sin = (float)Math.Sin(angle);
                return (x + across * cos + forward * sin, z - across * sin + forward * cos);
            }
        }

        [Serializable]
        public sealed class Pier : Area
        {
            public bool timber, decorative, smallStone;
            public float fill;
            public int landing, wing, stores;
        }

        [Serializable]
        public sealed class TimberRun : Area
        {
            public float startHeight, endHeight;
            public bool walkway, landing;
        }

        [Serializable]
        public sealed class Mooring : Area
        {
            public float requiredDepth;
            public int shipClass; // 0 small craft, 1 Richard, 2 Victory, 3 Trinidad
            public bool central;
        }

        [Serializable]
        public sealed class TimberLayout
        {
            public TimberRun[] runs;
            public Mooring[] moorings;
        }

        public int portId;
        public Pier[] piers;
        public Area[] navigation;
        public Area[] joins;
        public Area town;
        public float townHeight;
        /// <summary>How deep it is dug, m; 0: <see cref="DigDepth"/>.</summary>
        public float depth;
        /// <summary>By the port's size (<see cref="HarborPlanner"/>), among the world's own shoals.</summary>
        public bool shoals;
        public TimberLayout timberLayout;

        float Dug => depth > 0f ? depth : DigDepth;
        internal float RequiredDepth => HarborChannel.RequiredDepth * (Dug / DigDepth);

        public IEnumerable<Area> Berths()
        {
            if (timberLayout != null) return timberLayout.moorings;
            return GradeBerths();
        }

        IEnumerable<Area> GradeBerths()
        {
            foreach (var pier in piers)
            {
                if (pier.decorative) continue;
                if (pier.timber)
                {
                    yield return At(pier, -12, 70, 14, 60);
                    yield return At(pier, 12, 70, 14, 60);
                }
                else if (pier.smallStone) yield return At(pier, 0, 9, 60, 14);
                else yield return At(pier, 0, 15, 92, 24);
            }
        }

        public static Area At(Area reference, float across, float forward, float width, float length)
        {
            var (x, z) = reference.Point(across, forward);
            return new Area { x = x, z = z, yaw = reference.yaw, width = width, length = length };
        }

        sealed class Grade
        {
            public readonly float x, z, sin, cos, halfWidth, halfLength, shoulder, elevation;
            public readonly bool water, bank;
            readonly bool uneven;
            readonly float mx, mz;

            public Grade(Area area, float mx, float mz, float shoulder, float elevation, bool water, bool bank = false, bool uneven = false)
            {
                this.mx = mx;
                this.mz = mz;
                this.uneven = uneven;
                x = area.x - mx;
                z = area.z - mz;
                float yaw = area.yaw * (float)Math.PI / 180f;
                sin = (float)Math.Sin(yaw);
                cos = (float)Math.Cos(yaw);
                halfWidth = area.width * .5f;
                halfLength = area.length * .5f;
                this.shoulder = shoulder;
                this.elevation = elevation;
                this.water = water;
                this.bank = bank;
            }

            public float Weight(float px, float pz, float padding)
            {
                float dx = px - x, dz = pz - z;
                float across = Math.Abs(dx * cos - dz * sin);
                float along = dx * sin + dz * cos;
                float u = Math.Max(0f, across - halfWidth - padding);
                float front = halfLength;
                if (bank)
                {
                    // The engineered edge follows the quay. Beyond its ends the fill curves back inland.
                    front -= 2f * halfLength * MapMath.Smoothstep(0f, shoulder, u);
                    if (along >= front) return 0;
                }
                float v = Math.Max(0f, Math.Abs(along) - halfLength - padding);
                float off = (float)Math.Sqrt(u * u + v * v);
                if (uneven && off > 0f && off < shoulder * 2f) off *= 1.25f + 0.5f * Noise2D.Fbm(0x5A0D5UL, (px + mx) / 120f, (pz + mz) / 120f, 2);
                float weight = 1f - MapMath.Smoothstep(0f, shoulder, off);
                return bank ? weight * MapMath.Smoothstep(0f, 5f, front - along) : weight;
            }
        }

        List<Grade> Earthworks(float mx, float mz)
        {
            var work = new List<Grade>();
            if (town != null && town.width > 0 && town.length > 0)
                work.Add(new Grade(town, mx, mz, 42f, townHeight, false));
            foreach (var pier in piers)
                if (!pier.timber && !pier.decorative && pier.fill > 2f)
                {
                    var bank = At(pier, 0, -(pier.fill + 2f) * .5f, pier.smallStone ? 66f : 100f, pier.fill - 2f);
                    work.Add(new Grade(bank, mx, mz, 34f, BankHeight, false, true));
                }
            if (joins != null)
                foreach (var join in joins)
                    if (join.length > 2f)
                    {
                        var bank = At(join, 0, -(join.length + 2f) * .5f, join.width, join.length - 2f);
                        work.Add(new Grade(bank, mx, mz, 23f, BankHeight, false, true));
                    }
            foreach (var area in navigation) work.Add(new Grade(area, mx, mz, shoals ? LongShoulder : Shoulder, -Dug, true, uneven: shoals));
            foreach (var berth in GradeBerths()) work.Add(new Grade(berth, mx, mz, 28f, -Dug, true));
            return work;
        }

        static float GradeHeight(Grade grade, float h, float x, float z, float pad)
        {
            if ((grade.water && (h >= 0 || h <= grade.elevation)) || (grade.bank && h >= grade.elevation)) return h;
            return h + (grade.elevation - h) * grade.Weight(x, z, grade.water ? pad : 0f);
        }

        /// <summary>Check all grid cells meeting a required water area, including vertices needed for interpolation.</summary>
        public float MinimumDepth(float mx, float mz, float origin, float step, int resolution, Func<int, int, float> height)
        {
            float depth = float.PositiveInfinity;
            foreach (var area in navigation) depth = Math.Min(depth, In(area));
            foreach (var berth in GradeBerths()) depth = Math.Min(depth, In(berth));
            return depth;

            float In(Area area)
            {
                var box = new Grade(area, mx, mz, 1f, 0f, true);
                float sx = box.halfWidth * Math.Abs(box.cos) + box.halfLength * Math.Abs(box.sin) + step * 1.5f;
                float sz = box.halfWidth * Math.Abs(box.sin) + box.halfLength * Math.Abs(box.cos) + step * 1.5f;
                int x0 = (int)Math.Floor((box.x - sx - origin) / step), x1 = (int)Math.Ceiling((box.x + sx - origin) / step);
                int z0 = (int)Math.Floor((box.z - sz - origin) / step), z1 = (int)Math.Ceiling((box.z + sz - origin) / step);
                if (x0 < 0 || z0 < 0 || x1 >= resolution || z1 >= resolution) return 0f;
                float result = float.PositiveInfinity;
                for (int j = z0; j <= z1; j++)
                    for (int i = x0; i <= x1; i++)
                    {
                        float x = origin + i * step, z = origin + j * step;
                        if (box.Weight(x, z, step * 1.42f) >= 1f) result = Math.Min(result, -height(i, j));
                    }
                return result;
            }
        }

        public bool CanGrade(float mx, float mz, float origin, float step, int resolution, Func<int, int, float> height)
        {
            var work = Earthworks(mx, mz);
            return MinimumDepth(mx, mz, origin, step, resolution, (i, j) =>
            {
                float x = origin + i * step, z = origin + j * step, h = height(i, j);
                foreach (var grade in work) h = GradeHeight(grade, h, x, z, 2.8f * step);
                return h;
            }) >= HarborChannel.RequiredDepth * (Dug / DigDepth);
        }

        /// <summary>Grade on the terrain grid before navigational, water and rendering data are baked.</summary>
        public void GradeTerrain(MapData map, float[,] heights, float minHeight, float span, float mx, float mz,
                                 Func<int, int, bool> done = null)   // done (row, column): dug already, its height stays (#375)
        {
            var work = Earthworks(mx, mz);

            int resolution = heights.GetLength(0);
            float step = map.size / (resolution - 1);
            foreach (var grade in work)
            {
                float pad = grade.water ? 2.8f * step : 0f;
                float sx = grade.halfWidth * Math.Abs(grade.cos) + grade.halfLength * Math.Abs(grade.sin) + grade.shoulder + pad;
                float sz = grade.halfWidth * Math.Abs(grade.sin) + grade.halfLength * Math.Abs(grade.cos) + grade.shoulder + pad;
                int Start(float v) => Math.Max(0, (int)Math.Floor((v - map.origin) / step));
                int End(float v) => Math.Min(resolution - 1, (int)Math.Ceiling((v - map.origin) / step));
                int startX = Start(grade.x - sx), endX = End(grade.x + sx);
                System.Threading.Tasks.Parallel.For(Start(grade.z - sz), End(grade.z + sz) + 1, MapThreads.Options, z =>
                {
                    for (int x = startX; x <= endX; x++)
                    {
                        if (done != null && done(z, x)) continue;
                        float h = heights[z, x] * span + minHeight;
                        float target = GradeHeight(grade, h, map.origin + x * step, map.origin + z * step, pad);
                        if (h != target) heights[z, x] = (target - minHeight) / span;
                    }
                });
            }

            // Keep the coarse coast, seabed materials and minimap aligned with the graded terrain.
            System.Threading.Tasks.Parallel.For(0, map.resolution, MapThreads.Options, z =>
            {
                for (int x = 0; x < map.resolution; x++)
                {
                    float wx = map.WorldX(x), wz = map.WorldZ(z);
                    bool graded = false;
                    foreach (var grade in work)
                        if (grade.Weight(wx, wz, 0f) > 0) { graded = true; break; }
                    if (!graded) continue;
                    int i = z * map.resolution + x;
                    int fx = Math.Min(resolution - 1, (int)Math.Round(x * map.cellSize / step));
                    int fz = Math.Min(resolution - 1, (int)Math.Round(z * map.cellSize / step));
                    float h = heights[fz, fx] * span + minHeight;
                    if (h >= 0 && map.height[i] < 0) map.biome[i] = (byte)Biome.Sand;
                    if (h < -3 && map.biome[i] == (byte)Biome.Reef) map.biome[i] = (byte)Biome.SeabedSand;
                    map.height[i] = h;
                }
            });
        }

        /// <summary>Soft local attenuation of coastal breakers, baked in scene metres.</summary>
        public static byte[] BakeSurfMask(IEnumerable<HarborDistrict> districts, float mx, float mz,
                                         out float x0, out float z0, out int resolution, out float step)
        {
            step = 2f;
            var areas = new List<Grade>();
            foreach (var district in districts)
            {
                foreach (var pier in district.piers)
                {
                    if (district.timberLayout != null && pier.timber) continue;
                    if (pier.decorative && pier.landing == 3) continue;
                    float width = pier.timber ? (pier.decorative ? 20f : 30f) : (pier.smallStone ? 68f : 104f);
                    areas.Add(new Grade(At(pier, 0, 19f, width, 64f), mx, mz, 28f, 0f, false));
                }
                if (district.timberLayout != null)
                    foreach (var run in district.timberLayout.runs)
                        areas.Add(new Grade(run, mx, mz, 18f, 0f, false));
                if (district.joins != null)
                    foreach (var join in district.joins)
                        areas.Add(new Grade(At(join, 0, 19f, join.width, 64f), mx, mz, 28f, 0f, false));
            }

            x0 = z0 = float.PositiveInfinity;
            float x1 = float.NegativeInfinity, z1 = float.NegativeInfinity;
            foreach (var area in areas)
            {
                float sx = area.halfWidth * Math.Abs(area.cos) + area.halfLength * Math.Abs(area.sin) + area.shoulder + step;
                float sz = area.halfWidth * Math.Abs(area.sin) + area.halfLength * Math.Abs(area.cos) + area.shoulder + step;
                x0 = Math.Min(x0, area.x - sx); x1 = Math.Max(x1, area.x + sx);
                z0 = Math.Min(z0, area.z - sz); z1 = Math.Max(z1, area.z + sz);
            }
            float size = Math.Max(x1 - x0, z1 - z0);
            step = Math.Max(step, size / 1021f);
            x0 -= step; z0 -= step;
            resolution = (int)Math.Ceiling(size / step) + 3;
            var mask = new byte[resolution * resolution];
            foreach (var area in areas)
            {
                float radius = area.halfWidth + area.halfLength + area.shoulder;
                int startX = Math.Max(0, (int)((area.x - radius - x0) / step));
                int endX = Math.Min(resolution - 1, (int)Math.Ceiling((area.x + radius - x0) / step));
                int startZ = Math.Max(0, (int)((area.z - radius - z0) / step));
                int endZ = Math.Min(resolution - 1, (int)Math.Ceiling((area.z + radius - z0) / step));
                for (int j = startZ; j <= endZ; j++)
                    for (int i = startX; i <= endX; i++)
                    {
                        int k = j * resolution + i;
                        mask[k] = Math.Max(mask[k], (byte)Math.Round(area.Weight(x0 + i * step, z0 + j * step, 0f) * 255f));
                    }
            }
            return mask;
        }
    }
}
