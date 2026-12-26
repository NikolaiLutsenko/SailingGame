using System.Collections.Generic;
using System.Linq;
using SailingGame.Weather;
using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// The weather assets in Data/Weather: made once with the default values below (edit them there afterwards; a
    /// rebuild keeps edited assets and only adds missing ones and relinks the database).
    /// SailingGame → Weather → Rebuild Weather Data; the scene builder calls it too.
    /// </summary>
    public static class WeatherDataBuilder
    {
        const string Root = "Assets/_Project/Data/Weather";
        const string DatabasePath = Root + "/WeatherDatabase.asset";

        // Wind of every state starts as WindSystem's current values (drift ±8° / 240 s, gusts 20% / 12 s / 4°, puffs 35%)
        // The clouds each allows (2026-12-10, the user: a storm needs squall clouds, a hurricane heavy ones; the rest — any)
        static readonly (string id, string name, int beaufort, float lo, float hi, string[] clouds)[] States =
        {
            // Bands from 2026-12-10 (the user: the strong ones were unplayable): Beaufort 2–7, was 1–11 (12–33 m/s at the top)
            ("Calm",      "Near calm", 2,  1.5f, 3f,   null),   // never quite still: ships must move (2026-12-08)
            ("Light",     "Light",     3,  3f,   5.5f, null),
            ("Fresh",     "Fresh",     4,  5.5f, 8f,   null),
            ("Strong",    "Strong",    5,  8f,   11f,  null),
            ("Storm",     "Storm",     6,  11f,  14f,  new[] { "Squally", "Broken", "Overcast" }),
            ("Hurricane", "Hurricane", 7,  14f,  17f,  new[] { "Broken", "Overcast" }),
        };
        // Six levels from 2026-12-09 (the user, with the pre-battle weather ring)
        static readonly (string id, string name)[] Clouds =
        {
            ("Clear", "Clear"), ("Few", "Light clouds"), ("Scattered", "Medium clouds"), ("Squally", "Squall clouds"),
            ("Broken", "Heavy clouds"), ("Overcast", "Overcast"),
        };
        // The sun: dawn and sunset at a fixed low elevation; morning and evening at 40% of the noon one (the same moment of
        // the day at every latitude); morning air clearer, evening a little hazier (task C, 2026-12-08; more haze made
        // the low sun's glow and the whole evening too yellow)
        static readonly (string id, string name, TimeOfDay.Side side, float elevation, float noonShare, float turbidity)[] Times =
        {
            // First light and dusk: the sun as low as it goes; dawn and sunset still red but bright (2026-12-10, the user;
            // dawn 3° and sunset 4° before)
            ("FirstLight", "First light", TimeOfDay.Side.Morning, 1f, 0f, 2.2f),
            ("Dawn",    "Dawn",    TimeOfDay.Side.Morning, 6f, 0f,   2.2f),
            ("Morning", "Morning", TimeOfDay.Side.Morning, 0f, 0.4f, 2.2f),
            ("Day",     "Day",     TimeOfDay.Side.Noon,    0f, 0f,   2.5f),
            ("Evening", "Evening", TimeOfDay.Side.Evening, 0f, 0.4f, 2.7f),
            ("Sunset",  "Sunset",  TimeOfDay.Side.Evening, 6f, 0f,   2.8f),
            ("Dusk",    "Dusk",    TimeOfDay.Side.Evening, 1f, 0f,   2.8f),
            // The north's nights (M17.14): the sun at midnight, the light by NightOf
            ("NightDusk",         "Nightfall",     TimeOfDay.Side.Evening, 0f, 0f, 2.2f),
            ("NightDawn",         "Before dawn",   TimeOfDay.Side.Morning, 0f, 0f, 2.2f),
            ("NightMoon",         "Moonlit night", TimeOfDay.Side.Evening, 0f, 0f, 2.2f),
            ("NightFaintAurora",  "Faint aurora",  TimeOfDay.Side.Evening, 0f, 0f, 2.2f),
            ("NightBrightAurora", "Bright aurora", TimeOfDay.Side.Evening, 0f, 0f, 2.2f),
        };

        static NightLight NightOf(string id) => id switch
        {
            "NightMoon" => NightLight.Moon, "NightFaintAurora" => NightLight.FaintAurora, "NightBrightAurora" => NightLight.BrightAurora,
            "NightDusk" => NightLight.DuskMoon, "NightDawn" => NightLight.DawnMoon,
            _ => NightLight.None,
        };
        // Real seas of the 1780s, mid-May (the sun's declination +15°)
        static readonly (string id, string name, string place, float latitude)[] Biomes =
        {
            ("Temperate", "Temperate", "Bay of Biscay / the Channel", 45f),
            ("Northern",  "Northern",  "Labrador Sea / Hudson Strait (La Pérouse, 1782)", 62f),
            ("OpenSea",   "Open sea",  "The Atlantic off Ushant, no land in sight", 48f),   // M21.1.1: no map
        };
        const float MidMay = 15f;

        // The colour grade each layer adds (task D, 2026-12-09): the hour only nudged (the sky already colours it), a
        // storm colder and duller, the north colder, heavier clouds greyer. Applied to new assets;
        // the assets made before got these by hand
        static readonly Dictionary<string, PostGrade> Grades = new Dictionary<string, PostGrade>
        {
            ["FirstLight"] = G(temperature: -3f, saturation: -8f),   // the blue hour (2026-12-10, the user)
            ["Dawn"] = G(temperature: 3f, saturation: -5f),
            ["Morning"] = G(temperature: -1f, contrast: 2f),   // fresh and clear, apart from the evening (2026-12-10)
            ["Day"] = G(saturation: -6f),   // a high sun shows the sea's own deep blue: was contrast +3 (too blue / too cyan, 2026-12-10, the user)
            ["Evening"] = G(temperature: 4f),
            ["Sunset"] = G(temperature: 10f, saturation: 5f),
            ["Dusk"] = G(temperature: 6f, saturation: 5f),   // the sun at 1° is red enough by itself (2026-12-10)
            // The wind's grade softer with its bands (2026-12-10, the user: Storm 11–14, Hurricane 14–17 m/s now; Strong
            // 8–11 is an ordinary wind)
            ["Storm"] = G(temperature: -3f, saturation: -8f, contrast: -2f),
            ["Hurricane"] = G(temperature: -6f, saturation: -14f, contrast: -4f, exposure: -0.1f),
            ["Northern"] = G(temperature: -4f, saturation: -5f),
            // Cloudiness (2026-12-09, with the clouds): clear a touch crisper, the heavier the greyer and flatter
            ["Clear"] = G(saturation: 3f, contrast: 2f),
            ["Few"] = G(saturation: 2f),
            ["Squally"] = G(saturation: 6f, contrast: 10f),   // bright sun, dramatic clouds: contrast, a touch of colour (2026-12-10, the user)
            ["Broken"] = G(temperature: -2f, saturation: -6f, contrast: -3f),
            ["Overcast"] = G(temperature: -4f, saturation: -14f, contrast: -8f),
        };

        static PostGrade G(float temperature = 0f, float saturation = 0f, float contrast = 0f, float exposure = 0f) =>
            new PostGrade { temperature = temperature, saturation = saturation, contrast = contrast, exposure = exposure };

        static PostGrade GradeOf(string id) => Grades.TryGetValue(id, out var g) ? g : default;

        // The clouds of each cloudiness level (task E2 step 1, 2026-12-09). Applied to new assets; the assets made before
        // got these by hand. Overcast is cumulus packed close until its own layer (step 3). Bases +750 m (2026-12-09, the
        // user: all the clouds 500–1000 m higher)
        // Six levels and their cumulonimbus (storms / size / anvils) from 2026-12-09, the user's numbers
        static readonly Dictionary<string, CloudLook> Looks = new Dictionary<string, CloudLook>
        {
            ["Clear"] = L(0f, 1850f, 450f, 2000f, 0.20f, 0.18f, 0.16f, 0.02f, 70000f),
            ["Few"] = L(0.06f, 1850f, 450f, 1800f, 0.22f, 0.20f, 0.16f, 0.02f, 60000f),
            ["Scattered"] = L(0.2f, 1850f, 450f, 1800f, 0.22f, 0.20f, 0.16f, 0.02f, 60000f, 1f),
            ["Squally"] = L(0.4f, 1750f, 750f, 2600f, 0.32f, 0.22f, 0.16f, 0.022f, 50000f, 3f, 0.4f, 0.5f, 1f),
            ["Broken"] = L(0.6f, 1750f, 750f, 2600f, 0.32f, 0.22f, 0.16f, 0.022f, 50000f, 5f, 0.4f),
            ["Overcast"] = L(0.88f, 1550f, 600f, 3000f, 0.12f, 0.12f, 0.12f, 0.03f, 35000f, 8f, 0.4f),
        };

        static CloudLook L(float coverage, float baseHeight, float thickness, float cellSize, float towers, float smallTowers,
                           float billows, float extinction, float haze, float storms = 0f, float stormSize = 0f, float anvils = 0f, float sunKeep = 0f) => new CloudLook
        {
            coverage = coverage, baseHeight = baseHeight, thickness = thickness, cellSize = cellSize, towers = towers,
            smallTowers = smallTowers, billows = billows, extinction = extinction, hazeDistance = haze,
            storms = storms, stormSize = stormSize, anvils = anvils, sunKeep = sunKeep,
        };

        internal static WeatherDatabase Ensure()
        {
            const string record = "Library/WeatherDataBuild.txt";
            const string source = "Assets/_Project/Scripts/Editor/WeatherDataBuilder.cs";
            string inputs = Hash128.Compute(System.IO.File.ReadAllText(source)).ToString();
            var db = AssetDatabase.LoadAssetAtPath<WeatherDatabase>(DatabasePath);
            if (db != null && db.biomes != null && db.biomes.Length == Biomes.Length && db.biomes.All(b => b != null) &&
                db.states != null && db.states.Length == States.Length && db.states.All(state => state != null) &&
                db.times != null && db.times.Length == Times.Length && db.times.All(time => time != null) &&
                db.cloudiness != null && db.cloudiness.Length == Clouds.Length && db.cloudiness.All(cloud => cloud != null) &&
                System.IO.File.Exists(record) && System.IO.File.ReadAllText(record) == inputs)
                return db;

            db = Rebuild();
            System.IO.File.WriteAllText(record, inputs);
            Debug.Log("[WeatherBuild] Updated weather database");
            return db;
        }

        [MenuItem("SailingGame/Weather/Rebuild Weather Data")]
        public static WeatherDatabase Rebuild()
        {
            GeneratedAssets.EnsureFolder(Root);
            var clouds = Clouds.Select((c, i) => LoadOrCreate<Cloudiness>("Clouds", c.id, a => { a.displayName = c.name; a.level = i; a.post = GradeOf(c.id); a.clouds = Looks.TryGetValue(c.id, out var l) ? l : CloudLook.Default; })).ToArray();
            var states = States.Select(s => LoadOrCreate<WeatherState>("States", s.id, a =>
            {
                a.displayName = s.name;
                a.post = GradeOf(s.id);
                a.beaufort = s.beaufort;
                a.windSpeed = new Vector2(s.lo, s.hi);
                a.allowedCloudiness = s.clouds == null ? clouds : clouds.Where((c, i) => s.clouds.Contains(Clouds[i].id)).ToArray();
            })).ToArray();
            var times = Times.Select(t =>
            {
                var a = LoadOrCreate<TimeOfDay>("Times", t.id, x => { x.displayName = t.name; x.post = GradeOf(t.id); x.night = NightOf(t.id); x.side = t.side; x.turbidity = t.turbidity; });
                // The sun came later (task C): fill it in assets made before, once. Unfilled = no elevation, no share and
                // not noon (a filled one always has one of these)
                if (a.elevation == 0f && a.noonShare == 0f && a.side != TimeOfDay.Side.Noon && !a.IsNight)
                {
                    a.side = t.side; a.elevation = t.elevation; a.noonShare = t.noonShare; a.turbidity = t.turbidity;
                    EditorUtility.SetDirty(a);
                }
                return a;
            }).ToArray();
            WeatherBiome Biome(int i, WeatherState[] allowed)
            {
                var b = Biomes[i];
                var a = LoadOrCreate<WeatherBiome>("Biomes", b.id, x => { x.displayName = b.name; x.allowedStates = allowed; x.post = GradeOf(b.id); x.snow = x.nights = b.id == "Northern"; x.openSea = b.id == "OpenSea"; });
                if (string.IsNullOrEmpty(a.place))   // the place and the sun came later (task C)
                {
                    a.place = b.place; a.latitude = b.latitude; a.solarDeclination = MidMay;
                    EditorUtility.SetDirty(a);
                }
                return a;
            }
            var temperate = Biome(0, states);
            var northern = Biome(1, states.Where((s, i) => States[i].id != "Hurricane").ToArray());   // no hurricanes in the north
            var openSea = Biome(2, states);

            var db = AssetDatabase.LoadAssetAtPath<WeatherDatabase>(DatabasePath);
            if (db == null)
            {
                db = ScriptableObject.CreateInstance<WeatherDatabase>();
                db.battleBiome = temperate;
                AssetDatabase.CreateAsset(db, DatabasePath);
            }
            db.biomes = new[] { temperate, northern, openSea };
            db.times = times;
            db.states = states;
            db.cloudiness = clouds;
            if (db.battleBiome == null) db.battleBiome = temperate;
            EditorUtility.SetDirty(db);
            AssetDatabase.SaveAssets();
            return db;
        }

        /// <summary>The asset at Data/Weather/&lt;folder&gt;/&lt;id&gt;; made with <paramref name="init"/> if it is not there.</summary>
        static T LoadOrCreate<T>(string folder, string id, System.Action<T> init) where T : ScriptableObject
        {
            string dir = $"{Root}/{folder}";
            GeneratedAssets.EnsureFolder(dir);
            string path = $"{dir}/{id}.asset";
            var a = AssetDatabase.LoadAssetAtPath<T>(path);
            if (a != null) return a;
            a = ScriptableObject.CreateInstance<T>();
            init(a);
            AssetDatabase.CreateAsset(a, path);
            return a;
        }
    }
}
