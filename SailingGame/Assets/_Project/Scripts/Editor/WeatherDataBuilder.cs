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
        static readonly (string id, string name)[] Times =
            { ("Dawn", "Dawn"), ("Morning", "Morning"), ("Day", "Day"), ("Evening", "Evening"), ("Sunset", "Sunset") };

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
            var times = Times.Select(t => LoadOrCreate<TimeOfDay>("Times", t.id, a => a.displayName = t.name)).ToArray();
            var temperate = LoadOrCreate<WeatherBiome>("Biomes", "Temperate", a => { a.displayName = "Temperate"; a.allowedStates = states; });
            var northern = LoadOrCreate<WeatherBiome>("Biomes", "Northern", a =>
            {
                a.displayName = "Northern";
                a.allowedStates = states.Where((s, i) => States[i].id != "Hurricane").ToArray();   // no hurricanes in the north
            });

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
