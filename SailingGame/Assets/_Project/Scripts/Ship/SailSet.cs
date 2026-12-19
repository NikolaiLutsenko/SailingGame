using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// The look of a ship's canvas (MECHANICS.md -> M2.4): what sails of the 17th-18th century differed by. They had no
    /// painted devices (those are medieval); they differed by the canvas itself: its tone (new canvas light, old grey-brown),
    /// stains (water, mildew, salt, sun bleaching), cloths the sailmaker replaced with new, lighter ones, and patches.
    /// No country: any ship can carry any set. Looks only (thrust and damage don't change).
    /// At the start of every battle the player's side and the enemy draw two different sets (<see cref="DrawForBattle"/>).
    /// </summary>
    public class SailSet
    {
        public string name;
        /// <summary>Canvas colour (linear-ish albedo, like the material's _Color).</summary>
        public Color canvas;
        /// <summary>Weathering map in Resources/SailSets (made by Tools/Textures/generate_sails.py), or null.</summary>
        public string weatherMap;
        /// <summary>How strongly the map shows (0 = not at all).</summary>
        public float weather;
        /// <summary>Metres of canvas per tile of the map.</summary>
        public float weatherScale = 7f;
        /// <summary>Tone difference between the cloths (± this share).</summary>
        public float clothTone;
        /// <summary>Share of cloths replaced with new canvas.</summary>
        public float newCloths;
        /// <summary>Share of sewn-on patches (per cloth, per ~1.1 m of its height).</summary>
        public float patches;

        public static readonly SailSet[] All =
        {
            new SailSet { name = "New canvas", canvas = new Color(0.90f, 0.87f, 0.79f), weatherMap = "Weather_Light",
                          weather = 0.35f, clothTone = 0.025f, newCloths = 0f, patches = 0f },
            new SailSet { name = "Seasoned", canvas = new Color(0.86f, 0.81f, 0.70f), weatherMap = "Weather_Stained",
                          weather = 0.55f, clothTone = 0.035f, newCloths = 0.07f, patches = 0.02f },
            new SailSet { name = "Sun-bleached", canvas = new Color(0.91f, 0.89f, 0.83f), weatherMap = "Weather_Bleached",
                          weather = 0.45f, clothTone = 0.03f, newCloths = 0.04f, patches = 0.01f },
            new SailSet { name = "Old hemp", canvas = new Color(0.80f, 0.74f, 0.62f), weatherMap = "Weather_Stained",
                          weather = 0.65f, weatherScale = 9f, clothTone = 0.05f, newCloths = 0.12f, patches = 0.04f },
            new SailSet { name = "Weather-worn", canvas = new Color(0.74f, 0.71f, 0.64f), weatherMap = "Weather_Old",
                          weather = 0.6f, clothTone = 0.055f, newCloths = 0.15f, patches = 0.06f },
            new SailSet { name = "Patched", canvas = new Color(0.83f, 0.78f, 0.67f), weatherMap = "Weather_Old",
                          weather = 0.45f, weatherScale = 8f, clothTone = 0.05f, newCloths = 0.25f, patches = 0.10f },
        };

        static readonly int ColorId = Shader.PropertyToID("_Color");
        static readonly int WeatherTexId = Shader.PropertyToID("_WeatherTex");
        static readonly int WeatherScaleId = Shader.PropertyToID("_WeatherScale");
        static readonly int WeatherStrengthId = Shader.PropertyToID("_WeatherStrength");
        static readonly int PanelVarId = Shader.PropertyToID("_PanelVar");
        static readonly int NewClothsId = Shader.PropertyToID("_NewCloths");
        static readonly int PatchesId = Shader.PropertyToID("_Patches");
        static readonly int SetSeedId = Shader.PropertyToID("_SetSeed");
        static readonly int WeaveTexId = Shader.PropertyToID("_WeaveTex");
        static Texture2D weave;
        static bool weaveLoaded;

        /// <summary>Writes the set into a canvas material; seed makes two ships of one set differ in detail.</summary>
        public void ApplyTo(Material m, float seed)
        {
            if (m == null) return;
            m.SetColor(ColorId, canvas);
            var tex = string.IsNullOrEmpty(weatherMap) ? null : Resources.Load<Texture2D>("SailSets/" + weatherMap);
            if (tex == null && !string.IsNullOrEmpty(weatherMap))
                Debug.LogWarning($"[Sails] no weathering map Resources/SailSets/{weatherMap}");
            m.SetTexture(WeatherTexId, tex != null ? tex : Texture2D.grayTexture);
            m.SetFloat(WeatherScaleId, weatherScale);
            m.SetFloat(WeatherStrengthId, tex != null ? weather : 0f);
            m.SetFloat(PanelVarId, clothTone);
            m.SetFloat(NewClothsId, newCloths);
            m.SetFloat(PatchesId, patches);
            m.SetFloat(SetSeedId, seed);
            // The sailcloth itself (hand-woven flax, plain weave), the same for every set
            if (!weaveLoaded) { weave = Resources.Load<Texture2D>("SailSets/Sailcloth_Weave"); weaveLoaded = true; }
            if (weave != null) m.SetTexture(WeaveTexId, weave);
        }

        /// <summary>The sets drawn for the battle now running: the player's side and the enemy's (always different).</summary>
        public static SailSet PlayerSet { get; private set; }
        public static SailSet EnemySet { get; private set; }
        /// <summary>The next battle's sets by name instead of a draw (the quick start, M11.9); cleared once used.</summary>
        public static (string player, string enemy)? Next;

        /// <summary>
        /// Draws two different sets at random, one for each side, and puts them on every ship by her team
        /// (team 0 = the player's side). Called by BattleManager.Begin after the ships are placed.
        /// </summary>
        public static void DrawForBattle()
        {
            int a = Random.Range(0, All.Length);
            int b = (a + Random.Range(1, All.Length)) % All.Length;
            // the quick start's saved sets (M11.9), used once
            if (Next.HasValue)
            {
                int na = System.Array.FindIndex(All, s => s.name == Next.Value.player), nb = System.Array.FindIndex(All, s => s.name == Next.Value.enemy);
                if (na >= 0 && nb >= 0) { a = na; b = nb; }
                Next = null;
            }
            PlayerSet = All[a];
            EnemySet = All[b];
            long bakeStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            int bakedSails = 0;
            long bakedBytes = 0;
            foreach (var t in ShipTeam.All)
            {
                if (t == null) continue;
                var sails = t.GetComponent<ShipSails>();
                if (sails == null) continue;
                sails.ApplySet(t.team == ShipTeam.PlayerTeam ? PlayerSet : EnemySet);
                bakedSails += sails.BakedSailCount;
                bakedBytes += sails.BakedSailBytes;
            }
            Debug.Log($"[Sails] player's side: {PlayerSet.name}, enemy: {EnemySet.name}");
            if (bakedSails > 0)
            {
                double submitMs = 1000.0 * (System.Diagnostics.Stopwatch.GetTimestamp() - bakeStarted) / System.Diagnostics.Stopwatch.Frequency;
                Debug.Log($"[SailBake] {bakedSails} canvas bakes, {bakedBytes / (1024.0 * 1024):F1} MiB including mips, submitted in {submitMs:F1} ms");
            }
        }
    }
}
