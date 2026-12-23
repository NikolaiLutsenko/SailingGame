namespace SailingGame.MapGen
{
    /// <summary>
    /// Deterministic hashing for the map generator. Every subsystem draws from its own stream
    /// (Hash(seed, stream, index)), so changing how one part uses random numbers does not shift the others.
    /// Pure C#, no UnityEngine: the same code runs in Unity and in Tools/MapGenPreview.
    /// </summary>
    public static class MapHash
    {
        /// <summary>SplitMix64 finalizer: a good 64-bit avalanche.</summary>
        public static ulong Mix(ulong x)
        {
            x ^= x >> 30; x *= 0xBF58476D1CE4E5B9UL;
            x ^= x >> 27; x *= 0x94D049BB133111EBUL;
            x ^= x >> 31;
            return x;
        }

        public static ulong Hash(ulong a, ulong b) => Mix(a ^ Mix(b + 0x9E3779B97F4A7C15UL));
        public static ulong Hash(ulong a, ulong b, ulong c) => Hash(Hash(a, b), c);
    }

    /// <summary>Random stream ids: one per generator subsystem. Never renumber (seeds would change).</summary>
    public static class MapStream
    {
        public const ulong Layout = 1;     // map style, island count, archetypes, positions
        public const ulong Shape = 2;      // per-island shape parameters (index = island id)
        public const ulong Noise = 3;      // per-island noise fields (index = island id)
        public const ulong Seabed = 4;
        public const ulong Erosion = 5;
        public const ulong Biome = 6;
        public const ulong Reef = 7;
        public const ulong Relief = 8;     // v8: RockRelief (towers, terraces, cliffs)
        public const ulong World = 9;      // #301: the career world (WorldGenerator)
    }

    /// <summary>SplitMix64 generator. A struct: pass by ref.</summary>
    public struct MapRandom
    {
        ulong state;

        public MapRandom(ulong seed) { state = MapHash.Mix(seed ^ 0x6A09E667F3BCC909UL); }

        public ulong NextULong()
        {
            state += 0x9E3779B97F4A7C15UL;
            return MapHash.Mix(state);
        }

        /// <summary>Uniform in [0, 1).</summary>
        public float NextFloat() => (NextULong() >> 40) * (1f / 16777216f);

        public float Range(float min, float max) => min + (max - min) * NextFloat();

        /// <summary>Uniform int in [min, maxExclusive).</summary>
        public int Range(int min, int maxExclusive)
        {
            if (maxExclusive <= min) return min;
            return min + (int)(NextULong() % (ulong)(maxExclusive - min));
        }

        public bool Chance(float p) => NextFloat() < p;

        public float Sign() => NextFloat() < 0.5f ? -1f : 1f;

        /// <summary>Index picked with probability proportional to its weight (weights ≥ 0).</summary>
        public int PickWeighted(float[] weights)
        {
            float total = 0f;
            for (int i = 0; i < weights.Length; i++) total += weights[i] > 0f ? weights[i] : 0f;
            if (total <= 0f) return 0;
            float r = NextFloat() * total;
            for (int i = 0; i < weights.Length; i++)
            {
                float w = weights[i] > 0f ? weights[i] : 0f;
                if (r < w) return i;
                r -= w;
            }
            return weights.Length - 1;
        }
    }
}
