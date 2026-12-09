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
        static readonly (string id, string name, int beaufort, float lo, float hi, string[] clouds)[] States =
        {
            ("Calm",      "Near calm", 1,  1.5f, 2.5f, null),   // never quite still: ships must move (2026-12-08)
            ("Light",     "Light",     3,  2.5f, 6.5f, null),
            ("Fresh",     "Fresh",     5,  6.5f, 12f,  null),
            ("Strong",    "Strong",    7,  12f,  19f,  null),
            ("Storm",     "Storm",     9,  19f,  26f,  new[] { "Few", "Broken", "Overcast" }),
            ("Hurricane", "Hurricane", 11, 26f,  33f,  new[] { "Broken", "Overcast" }),
        };
        static readonly (string id, string name)[] Clouds =
            { ("Clear", "Clear"), ("Few", "Light clouds"), ("Broken", "Heavy clouds"), ("Overcast", "Overcast") };
        // Rain clouds (task E2R, 2026-12-09): a layer of its own; a random battle's weights 60 / 30 / 10. Thunderstorms
        // draw as showers until the cumulonimbus come
        static readonly (string id, string name, float weight, RainLook cells)[] Rains =
        {
            ("None",          "No rain",       60f, default),
            ("Showers",       "Showers",       30f, new RainLook { count = 6f, radius = new Vector2(1200f, 6500f), top = 5000f }),
            ("Thunderstorms", "Thunderstorms", 10f, new RainLook { count = 5f, radius = new Vector2(1500f, 7000f), top = 5500f }),
        };
        // The sun: dawn and sunset at a fixed low elevation; morning and evening at 40% of the noon one (the same moment of
        // the day at every latitude); morning air clearer, evening a little hazier (task C, 2026-12-08; more haze made
        // the low sun's glow and the whole evening too yellow)
        static readonly (string id, string name, TimeOfDay.Side side, float elevation, float noonShare, float turbidity)[] Times =
        {
            ("Dawn",    "Dawn",    TimeOfDay.Side.Morning, 3f, 0f,   2.2f),
            ("Morning", "Morning", TimeOfDay.Side.Morning, 0f, 0.4f, 2.2f),
            ("Day",     "Day",     TimeOfDay.Side.Noon,    0f, 0f,   2.5f),
            ("Evening", "Evening", TimeOfDay.Side.Evening, 0f, 0.4f, 2.7f),
            ("Sunset",  "Sunset",  TimeOfDay.Side.Evening, 4f, 0f,   2.8f),
        };
        // Real seas of the 1780s, mid-May (the sun's declination +15°)
        static readonly (string id, string name, string place, float latitude)[] Biomes =
        {
            ("Temperate", "Temperate", "Bay of Biscay / the Channel", 45f),
            ("Northern",  "Northern",  "Labrador Sea / Hudson Strait (La Pérouse, 1782)", 62f),
        };
        const float MidMay = 15f;

        // The colour grade each layer adds (task D, 2026-12-09): the hour only nudged (the sky already colours it), a
        // storm colder and duller, the north colder, heavier clouds greyer. Applied to new assets;
        // the assets made before got these by hand
        static readonly Dictionary<string, PostGrade> Grades = new Dictionary<string, PostGrade>
        {
            ["Dawn"] = G(temperature: 3f, saturation: -5f),
            ["Day"] = G(contrast: 3f),
            ["Evening"] = G(temperature: 4f),
            ["Sunset"] = G(temperature: 10f, saturation: 5f),
            ["Strong"] = G(temperature: -4f, saturation: -8f, contrast: -3f),
            ["Storm"] = G(temperature: -10f, saturation: -25f, contrast: -8f, exposure: -0.2f),
            ["Hurricane"] = G(temperature: -14f, saturation: -35f, contrast: -10f, exposure: -0.35f),
            ["Northern"] = G(temperature: -4f, saturation: -5f),
            // Cloudiness (2026-12-09, with the clouds): clear a touch crisper, the heavier the greyer and flatter
            ["Clear"] = G(saturation: 3f, contrast: 2f),
            ["Broken"] = G(temperature: -2f, saturation: -6f, contrast: -3f),
            ["Overcast"] = G(temperature: -4f, saturation: -14f, contrast: -8f),
        };

        static PostGrade G(float temperature = 0f, float saturation = 0f, float contrast = 0f, float exposure = 0f) =>
            new PostGrade { temperature = temperature, saturation = saturation, contrast = contrast, exposure = exposure };

        static PostGrade GradeOf(string id) => Grades.TryGetValue(id, out var g) ? g : default;

        // The clouds of each cloudiness level (task E2 step 1, 2026-12-09). Applied to new assets; the assets made before
        // got these by hand. Overcast is cumulus packed close until its own layer (step 3). Bases +750 m (2026-12-09, the
        // user: all the clouds 500–1000 m higher)
        static readonly Dictionary<string, CloudLook> Looks = new Dictionary<string, CloudLook>
        {
            ["Clear"] = L(0f, 1850f, 450f, 2000f, 0.20f, 0.18f, 0.16f, 0.02f, 70000f),
            ["Few"] = L(0.25f, 1850f, 450f, 1800f, 0.22f, 0.20f, 0.16f, 0.02f, 60000f),
            ["Broken"] = L(0.6f, 1750f, 750f, 2600f, 0.32f, 0.22f, 0.16f, 0.022f, 50000f),
            ["Overcast"] = L(0.88f, 1550f, 600f, 3000f, 0.12f, 0.12f, 0.12f, 0.03f, 35000f),
        };

        static CloudLook L(float coverage, float baseHeight, float thickness, float cellSize, float towers, float smallTowers,
                           float billows, float extinction, float haze) => new CloudLook
        {
            coverage = coverage, baseHeight = baseHeight, thickness = thickness, cellSize = cellSize, towers = towers,
            smallTowers = smallTowers, billows = billows, extinction = extinction, hazeDistance = haze,
        };

        [MenuItem("SailingGame/Weather/Rebuild Weather Data")]
        public static WeatherDatabase Rebuild()
        {
            GeneratedAssets.EnsureFolder(Root);
            var clouds = Clouds.Select((c, i) => LoadOrCreate<Cloudiness>("Clouds", c.id, a => { a.displayName = c.name; a.level = i; a.post = GradeOf(c.id); a.clouds = Looks.TryGetValue(c.id, out var l) ? l : CloudLook.Default; })).ToArray();
            var rain = Rains.Select((r, i) => LoadOrCreate<Rain>("Rain", r.id, a => { a.displayName = r.name; a.level = i; a.battleWeight = r.weight; a.cells = r.cells; })).ToArray();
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
                var a = LoadOrCreate<TimeOfDay>("Times", t.id, x => { x.displayName = t.name; x.post = GradeOf(t.id); });
                // The sun came later (task C): fill it in assets made before, once. Unfilled = no elevation, no share and
                // not noon (a filled one always has one of these)
                if (a.elevation == 0f && a.noonShare == 0f && a.side != TimeOfDay.Side.Noon)
                {
                    a.side = t.side; a.elevation = t.elevation; a.noonShare = t.noonShare; a.turbidity = t.turbidity;
                    EditorUtility.SetDirty(a);
                }
                return a;
            }).ToArray();
            WeatherBiome Biome(int i, WeatherState[] allowed)
            {
                var b = Biomes[i];
                var a = LoadOrCreate<WeatherBiome>("Biomes", b.id, x => { x.displayName = b.name; x.allowedStates = allowed; x.post = GradeOf(b.id); });
                if (string.IsNullOrEmpty(a.place))   // the place and the sun came later (task C)
                {
                    a.place = b.place; a.latitude = b.latitude; a.solarDeclination = MidMay;
                    EditorUtility.SetDirty(a);
                }
                return a;
            }
            var temperate = Biome(0, states);
            var northern = Biome(1, states.Where((s, i) => States[i].id != "Hurricane").ToArray());   // no hurricanes in the north

            var db = AssetDatabase.LoadAssetAtPath<WeatherDatabase>(DatabasePath);
            if (db == null)
            {
                db = ScriptableObject.CreateInstance<WeatherDatabase>();
                db.battleBiome = temperate;
                AssetDatabase.CreateAsset(db, DatabasePath);
            }
            db.biomes = new[] { temperate, northern };
            db.times = times;
            db.states = states;
            db.cloudiness = clouds;
            db.rain = rain;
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
