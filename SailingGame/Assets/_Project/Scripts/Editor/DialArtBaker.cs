using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SailingGame.UI;
using SailingGame.Weather;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Paints the pictures of the weather dials (DialArt) for every biome and the pad's wheel ahead and keeps them in one asset of the build:
    /// painted in the game they stopped it for 2–4 s. Runs before every build (PerfBuild); paints again only when DialArt's
    /// code or the weather's data ask for other pictures. MECHANICS.md M17.4.
    /// </summary>
    public static class DialArtBaker
    {
        const string AssetPath = "Assets/_Project/Shaders/Resources/" + DialArtBaked.ResourceName + ".asset";
        const string CodePath = "Assets/_Project/Scripts/UI/DialArt.cs";
        const string DatabasePath = "Assets/_Project/Data/Weather/WeatherDatabase.asset";

        public static void Ensure()
        {
            var db = AssetDatabase.LoadAssetAtPath<WeatherDatabase>(DatabasePath);
            if (db == null) { Debug.LogWarning($"[DialArt] no {DatabasePath}: the dials will be painted in the game"); return; }
            void All()
            {
                new WeatherDials().Prepare(db, db.battleBiome);
                foreach (var b in db.biomes) if (b != null) new WeatherDials().Prepare(db, b);
                PadWheel.AskPictures();
            }
            string stamp = Hash128.Compute(File.ReadAllText(CodePath)).ToString();
            var keys = DialArt.Asked(All);
            var old = AssetDatabase.LoadAssetAtPath<DialArtBaked>(AssetPath);
            if (old != null && old.stamp == stamp && keys.SetEquals(old.keys) && System.Array.TrueForAll(old.pictures, t => t != null)) return;

            var watch = Stopwatch.StartNew();
            var painted = DialArt.Painted(All);
            long ms = watch.ElapsedMilliseconds;
            AssetDatabase.DeleteAsset(AssetPath);
            var baked = ScriptableObject.CreateInstance<DialArtBaked>();
            baked.stamp = stamp;
            baked.keys = new List<string>(painted.Keys).ToArray();
            baked.pictures = new List<Texture2D>(painted.Values).ToArray();
            AssetDatabase.CreateAsset(baked, AssetPath);
            long bytes = 0;
            for (int i = 0; i < baked.pictures.Length; i++)
            {
                var t = baked.pictures[i];
                t.name = baked.keys[i].Split(' ')[0];
                t.hideFlags = HideFlags.None;
                bytes += t.width * t.height * 4;
                AssetDatabase.AddObjectToAsset(t, baked);
                // the game only draws them: no second copy in ordinary memory
                var so = new SerializedObject(t);
                var readable = so.FindProperty("m_IsReadable");
                if (readable != null) { readable.boolValue = false; so.ApplyModifiedPropertiesWithoutUndo(); }
            }
            EditorUtility.SetDirty(baked);
            AssetDatabase.SaveAssets();
            Debug.Log($"[DialArt] {baked.keys.Length} pictures painted in {ms} ms, {bytes >> 20} MB");
        }
    }
}
