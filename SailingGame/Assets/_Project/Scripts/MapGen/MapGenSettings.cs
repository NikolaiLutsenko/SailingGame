using System;

namespace SailingGame.MapGen
{
    /// <summary>
    /// All map-generator parameters. Defaults are tuned by Claude (PLAN_MapGen.md); the scale comes from the ships:
    /// cannon range 400 m, drafts 3.1 m (frigate) … 7.8 m (four-decker).
    /// </summary>
    [Serializable]
    public class MapGenSettings
    {
        // ---- Map ----
        /// <summary>
        /// v6 (user 2026-12-09: "the shape is beautiful, but the scale should be 3× larger, horizontally and
        /// vertically"): the map is generated in generator units with everything below, then scaled: every distance
        /// ×worldScale, land heights ×worldScale; water depths stay as they are (they are set by the ships' drafts),
        /// so the shallows get worldScale times wider and gentler. Start search (startSeparation, startOpenRadius) is
        /// in game meters.
        /// </summary>
        public float worldScale = 2.7f;
        /// <summary>Side of the square map, generator units (× worldScale = meters in the game). Origin is the map center.
        /// v6: 5200 (was 6000): the islands stand closer, the same number on a smaller sea. v7: 4160 (−20%, user
        /// 2026-12-09: "the maps can be cut by another 20%") — 11.2 km in the game. v12: 3744 (−10%, the user 2026-12-10) — 10.1 km.</summary>
        public float mapSize = 3744f;
        /// <summary>Grid step of the height field, meters.</summary>
        public float cellSize = 6f;
        /// <summary>No island bound circle reaches closer than this to the map edge, meters.</summary>
        public float edgeMargin = 150f;
        /// <summary>
        /// Optional open water around the map center, m (0 = islands may stand anywhere; user decision 2026-12-09).
        /// Battle starts are found by <see cref="MapData.FindStarts"/> instead.
        /// </summary>
        public float clearZoneRadius = 0f;
        /// <summary>Enemy starts this far from the player, m (MECHANICS.md: 550 m).</summary>
        public float startSeparation = 550f;
        /// <summary>Each start point wants at least this much water deeper than <see cref="startMinDepth"/> around it, m.</summary>
        public float startOpenRadius = 260f;
        public float startMinDepth = 12f;
        /// <summary>
        /// A piece of land smaller than this becomes sea (v5, user 2026-12-09: "some islands are far too small"), m².
        /// 20 000 m² ≈ a 140 × 140 m islet.
        /// </summary>
        /// v6: 40 000 units² = 36 ha in the game (≈ 600 × 600 m) — about seven of the v5 islets the user showed (4–6 ha).
        public float minIslandArea = 40000f;
        /// <summary>v6 (user: "the largest islands bigger too, but not everywhere"): chance that a Scattered or Chain map
        /// gets one island this much larger.</summary>
        public float bigIslandChance = 0.5f;
        public float bigIslandScale = 1.25f;   // v7: was 1.5 (islands are ×islandSizeScale now)
        /// <summary>v7 (user 2026-12-09: "fewer islands, but bigger" → chose "3–4 islands, ×2"): islands on a map (banks
        /// and skerry groups come on top, as the theme says). 0 = the theme's own count.</summary>
        public int islandCountMin = 3, islandCountMax = 4;
        /// <summary>v7: every island (not banks, skerries) × this in size; the main / big island's extra scale comes on top.</summary>
        public float islandSizeScale = 2f;
        /// <summary>v7: extra scale of the main island on a "main island" map (was 1.6 when islands were ×1).</summary>
        public float mainIslandScale = 1.25f;
        /// <summary>v11: the largest bound radius an island may have, generator units (× 2.7 m); a bigger one is rolled
        /// again smaller. 1450 ≈ 3.9 km.</summary>
        public float maxIslandBound = 1305f;   // v12: −10% with the map (1450 ≈ 3.9 km → ≈ 3.5 km)
        /// <summary>Minimum gap between two islands' bound circles, meters (a frigate must be able to turn in it).</summary>
        /// v6: 130 (× 2.7 ≈ 350 m; was 200 → 600 m at ×3).
        public float minChannel = 130f;
        /// <summary>v6: land above this height (game m) rises only at <see cref="peakSoften"/> — the ×worldScale peaks
        /// grew into unreal Alps (user 2026-12-09).</summary>
        /// v11 (2026-12-09, the user: "the islands went flat"): 300 m / 0.4 → 420 m / 0.5.
        public float peakKnee = 420f;
        public float peakSoften = 0.5f;

        // ---- Islands ----
        /// <summary>Relative chance of each theme, in <see cref="MapTheme"/> order (sandy; sand + forest; forest + mountains; mixed).</summary>
        public float[] themeWeights = { 0.6f, 1f, 1f, 2.5f };
        public ThemeProfile[] themes = ThemeProfile.Defaults();
        /// <summary>Relative chance of each map style, in <see cref="MapStyle"/> order (Scattered, Chain, MainIsland).</summary>
        public float[] styleWeights = { 1f, 1f, 1f };
        /// <summary>v16: share of the maps (not the sandy ones) that are a Coast — a mountain range along one edge of the
        /// map and islands off it — or a Strait: two such coasts on opposite edges. Drawn apart from styleWeights, so
        /// the other maps keep the style they had.</summary>
        public float coastChance = 0.13f, straitChance = 0.08f;

        // ---- Sea floor ----
        /// <summary>Mean depth of the open sea, meters.</summary>
        public float seabedDepth = 48f;
        /// <summary>Large-scale variation of the open-sea depth, ± meters.</summary>
        public float seabedVariation = 14f;

        // ---- Erosion ----
        public bool erosion = true;
        /// <summary>Droplets per land cell.</summary>
        public float erosionDroplets = 0.6f;
        public HydraulicErosion.Params erosionParams = new HydraulicErosion.Params();

        /// <summary>
        /// A copy for a smaller map: the side × <paramref name="side"/> (0.5 = a quarter of the area), the islands' cap
        /// with it and 2–3 islands (the main menu's background, MECHANICS.md M11.8). The arrays are shared, read only.
        /// </summary>
        public MapGenSettings Scaled(float side)
        {
            var c = (MapGenSettings)MemberwiseClone();
            c.mapSize = mapSize * side;
            c.maxIslandBound = maxIslandBound * side;
            c.islandCountMin = 2;
            c.islandCountMax = 3;
            return c;
        }

        /// <summary>A copy for one island of the career world (M22.8): the grid's side and the smallest islet kept, units².</summary>
        internal MapGenSettings ForIsland(float side, float smallest)
        {
            var c = (MapGenSettings)MemberwiseClone();
            c.mapSize = side;
            c.minIslandArea = smallest;
            return c;
        }
    }

    public enum MapStyle { Scattered = 0, Chain = 1, MainIsland = 2, Coast = 3, Strait = 4 }
}
