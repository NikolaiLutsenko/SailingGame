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

        [MenuItem("SailingGame/Weather/Rebuild Weather Data")]
        public static WeatherDatabase Rebuild()
        {
            GeneratedAssets.EnsureFolder(Root);
            var clouds = Clouds.Select((c, i) => LoadOrCreate<Cloudiness>("Clouds", c.id, a => { a.displayName = c.name; a.level = i; })).ToArray();
            var states = States.Select(s => LoadOrCreate<WeatherState>("States", s.id, a =>
            {
                a.displayName = s.name;
                a.beaufort = s.beaufort;
                a.windSpeed = new Vector2(s.lo, s.hi);
                a.allowedCloudiness = s.clouds == null ? clouds : clouds.Where((c, i) => s.clouds.Contains(Clouds[i].id)).ToArray();
            })).ToArray();
            var times = Times.Select(t =>
            {
                var a = LoadOrCreate<TimeOfDay>("Times", t.id, x => x.displayName = t.name);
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
                var a = LoadOrCreate<WeatherBiome>("Biomes", b.id, x => { x.displayName = b.name; x.allowedStates = allowed; });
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
