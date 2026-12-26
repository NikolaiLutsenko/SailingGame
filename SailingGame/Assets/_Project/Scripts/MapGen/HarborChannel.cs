using System;

namespace SailingGame.MapGen
{
    /// <summary>Local harbor works on a completed island map, before its terrain and navigation grids are made.</summary>
    public readonly struct HarborChannel
    {
        public const float HalfWidth = 142f, Near = 3f, ApproachLength = 1250f, RequiredDepth = 9.5f;
        const float BedDepth = 10.8f, Shoulder = 80f;
        const float BendStart = 180f, BendEnd = 1000f;

        readonly float x, z, sin, cos, exitOffset;

        public HarborChannel(float x, float z, float yaw, float exitOffset)
        {
            this.x = x;
            this.z = z;
            this.exitOffset = exitOffset;
            float angle = yaw * (float)Math.PI / 180f;
            sin = (float)Math.Sin(angle);
            cos = (float)Math.Cos(angle);
        }

        public static float CenterOffset(float along, float exitOffset) => exitOffset * MapMath.Smoothstep(BendStart, BendEnd, along);
        public static float MaxCenterSlope(float exitOffset) => 1.5f * Math.Abs(exitOffset) / (BendEnd - BendStart);

        /// <summary>Lower shallow water only. The far edge blends into a reach of naturally deep water.</summary>
        public bool TryDredge(MapData map, out float end, out double volume)
        {
            float step = map.cellSize;
            float padding = step * (Math.Abs(sin) + Math.Abs(cos));
            float width = HalfWidth + padding * (1f + MaxCenterSlope(exitOffset)), near = Near - padding;
            float far = ApproachLength + padding;
            end = Near;
            volume = 0;
            // Scan all vertices of cells touching the route. Its outer end must reach naturally deep water.
            for (int j = 0; j < map.resolution; j++)
                for (int i = 0; i < map.resolution; i++)
                {
                    Local(map.WorldX(i), map.WorldZ(j), out float across, out float along);
                    if (along < near || along > far || Math.Abs(across - CenterOffset(along, exitOffset)) > width) continue;
                    if (map.At(i, j) > -BedDepth)
                        end = Math.Max(end, along + padding);
                }
            if (end + Shoulder >= ApproachLength)
                return false;

            for (int j = 0; j < map.resolution; j++)
                for (int i = 0; i < map.resolution; i++)
                {
                    int k = j * map.resolution + i;
                    float h = map.height[k];
                    if (h >= 0f || h <= -BedDepth) continue;
                    Local(map.WorldX(i), map.WorldZ(j), out float across, out float along);
                    float dx = Math.Max(0f, Math.Abs(across - CenterOffset(along, exitOffset)) - width);
                    float dz = Math.Max(0f, Math.Max(near - along, along - end));
                    float distance = (float)Math.Sqrt(dx * dx + dz * dz);
                    if (distance >= Shoulder) continue;
                    float cut = h + BedDepth;
                    // Soften the join where the existing floor already nearly reaches the dredged grade.
                    if (cut < 1f) cut = cut * cut * (2f - cut);
                    cut *= (1f - MapMath.Smoothstep(0f, Shoulder, distance)) * MapMath.Smoothstep(0f, 1.5f, -h);
                    map.height[k] = h - cut;
                    volume += cut * (double)step * step;
                    if (map.biome[k] == (byte)Biome.Reef && map.height[k] < -3f)
                        map.biome[k] = (byte)Biome.SeabedSand;
                }
            return true;
        }

        void Local(float worldX, float worldZ, out float across, out float along)
        {
            float dx = worldX - x, dz = worldZ - z;
            across = dx * cos - dz * sin;
            along = dx * sin + dz * cos;
        }
    }
}
