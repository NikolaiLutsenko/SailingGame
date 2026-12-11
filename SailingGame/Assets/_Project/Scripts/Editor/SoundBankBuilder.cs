using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using SailingGame.Audio;
using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Keeps the SoundBank in step with the WAVs in Assets/_Project/Audio/&lt;Group&gt;/&lt;id&gt;_NN.wav (copied there by
    /// Tools/Audio/review.py): rebuilt by itself whenever a WAV there is added, changed or removed, or from
    /// SailingGame → Audio → Rebuild Sound Bank. Settings tuned on the bank asset are kept; a new id starts from
    /// <see cref="Defaults"/>. Also sets import settings the first time a clip is imported:
    /// loops (id ends with _loop) compressed in memory, one-shots decompressed on load (no decode cost when they fire).
    /// </summary>
    public class SoundBankBuilder : AssetPostprocessor
    {
        const string Root = "Assets/_Project/Audio";
        const string ResourcesDir = Root + "/Resources";
        const string BankPath = ResourcesDir + "/" + SoundBank.ResourcePath + ".asset";
        static readonly Regex Take = new Regex(@"^(?<id>.+)_(?<n>\d\d)$");
        static bool pending;

        void OnPreprocessAudio()
        {
            if (!assetPath.StartsWith(Root + "/") || !assetImporter.importSettingsMissing) return;
            var imp = (AudioImporter)assetImporter;
            var s = imp.defaultSampleSettings;
            bool loop = Path.GetFileNameWithoutExtension(assetPath).Contains("_loop");
            s.compressionFormat = AudioCompressionFormat.Vorbis;
            s.quality = loop ? 0.6f : 0.75f;
            s.loadType = loop ? AudioClipLoadType.CompressedInMemory : AudioClipLoadType.DecompressOnLoad;
            s.preloadAudioData = true;
            imp.defaultSampleSettings = s;
            imp.loadInBackground = loop;
        }

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            bool Touches(string[] paths) => paths.Any(p => p.StartsWith(Root + "/") && p.EndsWith(".wav", System.StringComparison.OrdinalIgnoreCase));
            if (pending || !(Touches(imported) || Touches(deleted) || Touches(moved) || Touches(movedFrom))) return;
            pending = true;
            EditorApplication.delayCall += () => { pending = false; Rebuild(); };
        }

        [MenuItem("SailingGame/Audio/Rebuild Sound Bank")]
        public static void Rebuild()
        {
            var takes = new SortedDictionary<string, List<(string path, AudioClip clip)>>();
            foreach (var guid in AssetDatabase.FindAssets("t:AudioClip", new[] { Root }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var m = Take.Match(Path.GetFileNameWithoutExtension(path));
                if (!m.Success) continue;
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                if (clip == null) continue;
                string id = m.Groups["id"].Value;
                if (!takes.TryGetValue(id, out var list)) takes[id] = list = new List<(string, AudioClip)>();
                list.Add((path, clip));
            }

            if (!AssetDatabase.IsValidFolder(ResourcesDir)) AssetDatabase.CreateFolder(Root, "Resources");
            var bank = AssetDatabase.LoadAssetAtPath<SoundBank>(BankPath);
            if (bank == null)
            {
                bank = ScriptableObject.CreateInstance<SoundBank>();
                AssetDatabase.CreateAsset(bank, BankPath);
            }

            var byId = bank.entries.Where(e => e != null && !string.IsNullOrEmpty(e.id)).GroupBy(e => e.id).ToDictionary(g => g.Key, g => g.First());
            foreach (var kv in takes)
            {
                if (!byId.TryGetValue(kv.Key, out var e)) byId[kv.Key] = e = Defaults(kv.Key);
                e.clips = kv.Value.OrderBy(t => t.path).Select(t => t.clip).ToArray();
            }
            // ids whose files are all gone keep their settings, with no clips
            foreach (var e in byId.Values)
                if (!takes.ContainsKey(e.id)) e.clips = System.Array.Empty<AudioClip>();

            bank.entries = byId.Values.OrderBy(e => e.id).ToList();
            EditorUtility.SetDirty(bank);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Audio] Sound bank: {takes.Count} sounds, {takes.Sum(t => t.Value.Count)} clips — " +
                      string.Join(", ", takes.Select(t => $"{t.Key}×{t.Value.Count}")));
        }

        /// <summary>Starting settings for a new sound (then tuned on the bank asset).</summary>
        static SoundBank.Entry Defaults(string id)
        {
            var e = new SoundBank.Entry { id = id };
            void Set(float vol, float min, float max, int voices, float interval = 0.02f)
            {
                e.volume = vol; e.minDistance = min; e.maxDistance = max; e.maxVoices = voices; e.minInterval = interval;
            }

            switch (id)
            {
                case "cannon_fire_close": Set(1f, 25f, 900f, 10, 0.03f); e.pitch = new Vector2(0.9f, 1.08f); break;
                case "cannon_fire_distant": Set(0.9f, 220f, 3500f, 6, 0.08f); e.pitch = new Vector2(0.85f, 1.05f); break;
                case "cannon_broadside": Set(1f, 60f, 3500f, 2); break;
                case "cannon_reload":
                case "cannon_runout": Set(0.6f, 8f, 150f, 4); break;
                case "hit_hull":
                case "hit_gun": Set(1f, 18f, 700f, 6, 0.03f); break;
                case "hit_sail":
                case "hit_rigging": Set(0.8f, 14f, 500f, 5, 0.04f); break;
                case "hit_grape_deck": Set(0.9f, 16f, 500f, 3, 0.12f); break;
                case "splash_ball": Set(0.8f, 18f, 800f, 8, 0.03f); break;
                case "splash_debris": Set(0.6f, 12f, 400f, 4, 0.1f); break;
                case "ball_whistle":
                case "grape_whizz":
                case "chain_whirr": Set(0.7f, 6f, 120f, 4, 0.05f); break;
                case "mast_crack":
                case "mast_fall": Set(1f, 45f, 1800f, 3); break;
                case "ship_sinking": Set(1f, 70f, 2500f, 2); break;
                case "ship_collision": Set(1f, 40f, 1800f, 3, 0.3f); e.pitch = new Vector2(0.92f, 1.05f); break;
                case "hull_scrape_loop": Set(0.8f, 15f, 400f, 3); e.pitch = new Vector2(0.95f, 1.05f); break;
                case "ship_aground": Set(1f, 40f, 1800f, 3, 0.3f); e.pitch = new Vector2(0.92f, 1.05f); break;   // M16.6
                case "hull_ground_loop": Set(0.9f, 15f, 450f, 3); e.pitch = new Vector2(0.95f, 1.05f); break;    // keel on a shoal, M16.6
                case "fire_loop": Set(0.8f, 10f, 400f, 8); e.pitch = new Vector2(0.95f, 1.05f); break;
                case "fire_ignite":
                case "fire_out": Set(0.8f, 12f, 400f, 4, 0.1f); break;
                case "hull_creak_loop":
                case "hull_water_loop":
                case "pump_loop":
                case "repair_hammer_loop":
                case "repair_saw_loop":
                    Set(0.7f, 10f, 150f, 4); e.bus = SoundBus.Ambience; e.spatialBlend = 1f; e.pitch = new Vector2(0.97f, 1.03f); break;
                case "sea_loop":
                case "sea_rough_loop":      // M17.17: the sea and the wind by the wind's strength
                case "sea_storm_loop":
                case "wind_light_loop":
                case "wind_strong_loop":
                case "wind_storm_loop":
                case "rain_light_loop":     // M17.17: rain round the ear
                    Set(0.6f, 1f, 10f, 2); e.bus = SoundBus.Ambience; e.spatialBlend = 0f; e.pitch = Vector2.one; break;
                case "rain_heavy_loop": Set(0.8f, 1f, 10f, 2); e.bus = SoundBus.Ambience; e.spatialBlend = 0f; e.pitch = Vector2.one; break;
                case "thunder_close":       // M17.17: after a flash, as late as the sound takes (Lightning.Struck)
                case "thunder_far":
                    Set(1f, 1f, 10f, 3, 0.3f); e.bus = SoundBus.Ambience; e.spatialBlend = 0f; e.pitch = new Vector2(0.92f, 1.06f); break;
                case "gulls": Set(0.4f, 1f, 10f, 1, 4f); e.bus = SoundBus.Ambience; e.spatialBlend = 0f; break;
                case "captain_fire": Set(1f, 20f, 400f, 2, 0.5f); e.pitch = new Vector2(0.95f, 1.05f); break;
                case "captain_ready": Set(0.8f, 20f, 300f, 1, 1f); e.pitch = new Vector2(0.95f, 1.05f); break;
                case "crew_cheer": Set(0.9f, 1f, 10f, 1, 1f); e.spatialBlend = 0f; e.pitch = new Vector2(0.98f, 1.02f); break;
                case "order_quarters":
                case "order_make_sail":
                case "order_shorten_sail":
                case "order_repairs":
                case "order_firefight": Set(0.9f, 20f, 300f, 1, 1.5f); e.pitch = new Vector2(0.96f, 1.04f); break;
                // The player's men when her mast comes down (2026-12-11): near, not loud, once for masts falling together
                case "crew_sail_torn": Set(0.63f, 1f, 10f, 1, 8f); e.spatialBlend = 0.2f; e.pitch = Vector2.one; break;
                case "crew_orders":
                case "crew_wounded": Set(0.6f, 10f, 200f, 2, 1f); break;
                case "beat_to_quarters": Set(0.8f, 1f, 10f, 1, 2f); e.spatialBlend = 0f; e.pitch = Vector2.one; break;
                case "ui_click": Set(0.6f, 1f, 10f, 3, 0.03f); e.bus = SoundBus.UI; e.spatialBlend = 0f; break;
                default: Set(1f, 12f, 600f, 6); break;
            }
            return e;
        }
    }
}
