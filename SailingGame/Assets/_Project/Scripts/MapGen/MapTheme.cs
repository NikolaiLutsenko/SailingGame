using System;

namespace SailingGame.MapGen
{
    /// <summary>
    /// What kind of islands a map has. User decisions 2026-12-09: sandy only; sandy + forest; forest + mountains —
    /// and then "everything can be on one map": Mixed, the most common.
    /// </summary>
    public enum MapTheme { SandyCays = 0, SandForest = 1, ForestMountains = 2, Mixed = 3, Ice = 4 }

    /// <summary>
    /// Everything a theme changes: which archetypes, how high, how many reefs and corals. Sand, forest and rock lines
    /// belong to each island (its archetype), not to the theme, so one map can hold a sandy cay and a rocky peak.
    /// </summary>
    [Serializable]
    public class ThemeProfile
    {
        public string name;
        /// <summary>Chance of each archetype, indexed by <see cref="IslandArchetype"/> (Sandbank is placed separately).</summary>
        public float[] archetypeWeights = new float[8];
        /// <summary>Archetypes the big island of a MainIsland map can be.</summary>
        public IslandArchetype[] mainArchetypes = { IslandArchetype.Mountain };
        public int islandMin = 5, islandMax = 10;
        public int sandbankMin = 1, sandbankMax = 4;
        /// <summary>Multiplies the heights of Mountain, Ridge, Crescent and Hills.</summary>
        public float heightScale = 1f;
        /// <summary>Added to every island's cliffiness (− more beaches, + more cliffs).</summary>
        public float cliffBias;
        /// <summary>Chance that an island gets a fringing reef off its beaches.</summary>
        public float reefChance;
        /// <summary>0…1: how many coral heads and coral walls grow on shallow ground (lagoons, banks, shelves).</summary>
        public float coral;
        /// <summary>How many flat "frigate banks" (top 4–6 m deep) and shallow necks between islands a map gets.</summary>
        public int passBankMin = 1, passBankMax = 3;

        static float[] W(float mountain, float ridge, float crescent, float cay, float skerries, float atoll, float hills)
            => new[] { mountain, ridge, crescent, cay, skerries, 0f, atoll, hills };

        public static ThemeProfile[] Defaults() => new[]
        {
            new ThemeProfile
            {
                name = "Sandy cays",
                archetypeWeights = W(0f, 0f, 0f, 1f, 0f, 0.35f, 0f),
                mainArchetypes = new[] { IslandArchetype.Atoll },
                islandMin = 10, islandMax = 15, sandbankMin = 3, sandbankMax = 6,
                heightScale = 1f, cliffBias = -0.6f, reefChance = 0.75f, coral = 0.95f,
            },
            new ThemeProfile
            {
                name = "Sand and forest",
                archetypeWeights = W(0f, 0.3f, 0.45f, 0.6f, 0f, 0f, 1f),
                mainArchetypes = new[] { IslandArchetype.Hills, IslandArchetype.Crescent },
                islandMin = 9, islandMax = 13, sandbankMin = 2, sandbankMax = 5,
                heightScale = 0.55f, cliffBias = -0.3f, reefChance = 0.35f, coral = 0.65f,
            },
            new ThemeProfile
            {
                name = "Forest and mountains",
                // v12 (2026-12-10, the user: "I have never seen a volcano"): mountains 1 → 1.8 — 30 maps had 7 mountains
                archetypeWeights = W(1.8f, 0.8f, 0.6f, 0f, 0.5f, 0f, 0.35f),
                mainArchetypes = new[] { IslandArchetype.Mountain, IslandArchetype.Ridge, IslandArchetype.Crescent },
                islandMin = 8, islandMax = 12, sandbankMin = 1, sandbankMax = 3,
                heightScale = 1.25f, cliffBias = 0.2f, reefChance = 0.05f, coral = 0.1f,
            },
            new ThemeProfile
            {
                name = "Mixed",
                archetypeWeights = W(1.2f, 0.6f, 0.6f, 1.1f, 0.5f, 0.2f, 0.9f),   // v12: mountains 0.7 → 1.2
                // v11: the mountain twice (the user: "I no longer see real mountains")
                mainArchetypes = new[] { IslandArchetype.Mountain, IslandArchetype.Mountain, IslandArchetype.Ridge,
                                         IslandArchetype.Crescent, IslandArchetype.Hills },
                islandMin = 9, islandMax = 14, sandbankMin = 2, sandbankMax = 5,
                heightScale = 1f, cliffBias = 0f, reefChance = 0.45f, coral = 0.75f,
            },
        };
    }
}
