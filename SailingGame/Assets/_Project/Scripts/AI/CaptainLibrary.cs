using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace SailingGame.AI
{
    /// <summary>
    /// The game's captains: one JSON file each. Shipped with the game (and saved in the editor) in
    /// StreamingAssets/Captains (in git, goes with the build); saved in a built game next to the exe, in Captains/.
    /// Both are read. Also draws random captains for a battle (never saved unless the player saves one).
    /// MECHANICS.md M6.9.9–M6.9.10.
    /// </summary>
    public static class CaptainLibrary
    {
        static List<Captain> all;

        /// <summary>Every saved captain: the shipped ones first, then the player's, each by name.</summary>
        public static IReadOnlyList<Captain> All
        {
            get
            {
                if (all == null) Load();
                return all;
            }
        }

        static string PresetDir => Path.Combine(Application.streamingAssetsPath, "Captains");
        static string UserDir => Application.isEditor ? PresetDir : Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Captains");

        public static void Load()
        {
            all = new List<Captain>();
            var seen = new HashSet<string>();
            foreach (var dir in new[] { PresetDir, UserDir })
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var path in Directory.GetFiles(dir, "*.json"))
                {
                    string full = Path.GetFullPath(path);
                    if (!seen.Add(full)) continue;
                    try
                    {
                        var j = JsonUtility.FromJson<Captain.Json>(File.ReadAllText(path, Encoding.UTF8));
                        if (j == null) continue;
                        var c = Captain.FromJson(j);
                        c.saved = true;
                        c.file = full;
                        all.Add(c);
                    }
                    catch (System.Exception e) { Debug.LogWarning($"[Captains] cannot read {path}: {e.Message}"); }
                }
            }
            all.Sort((a, b) => a.preset != b.preset ? (a.preset ? -1 : 1) : string.CompareOrdinal(a.name, b.name));
            Debug.Log($"[Captains] {all.Count} captains ({PresetDir}{(UserDir != PresetDir ? ", " + UserDir : "")})");
        }

        /// <summary>Writes him to his file (a new one for a captain not saved yet); he joins the list. Returns false on failure.</summary>
        public static bool Save(Captain c, bool asNew)
        {
            try
            {
                if (asNew || string.IsNullOrEmpty(c.file) || c.preset && !Application.isEditor)
                {
                    Directory.CreateDirectory(UserDir);
                    c.file = Path.Combine(UserDir, $"captain_{System.DateTime.Now:yyyyMMdd_HHmmss}_{UnityEngine.Random.Range(0, 0xFFFF):x4}.json");
                    if (!Application.isEditor) c.preset = false;
                }
                File.WriteAllText(c.file, JsonUtility.ToJson(c.ToJson(), true), new UTF8Encoding(false));
                c.saved = true;
                c.generated = false;
                Debug.Log($"[Captains] saved {c.name} to {c.file}");
                Load();
                return true;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[Captains] cannot save {c.name}: {e.Message}");
                return false;
            }
        }

        /// <summary>Deletes a captain the player made (not one shipped with the game).</summary>
        public static bool Delete(Captain c)
        {
            if (c == null || c.preset || string.IsNullOrEmpty(c.file)) return false;
            try
            {
                if (File.Exists(c.file)) File.Delete(c.file);
                string meta = c.file + ".meta";
                if (File.Exists(meta)) File.Delete(meta);
                Debug.Log($"[Captains] deleted {c.name}");
                Load();
                return true;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[Captains] cannot delete {c.name}: {e.Message}");
                return false;
            }
        }

        /// <summary>The saved captain with the same file (after a reload), or null.</summary>
        public static Captain Same(Captain c)
        {
            if (c == null || string.IsNullOrEmpty(c.file)) return null;
            foreach (var x in All) if (x.file == c.file) return x;
            return null;
        }

        // ------------------------------------------------------------------ a random captain (M6.9.10)

        static readonly string[] Ranks = { "Капітан", "Капітан", "Капітан", "Шкіпер", "Коммодор" };
        static readonly string[] Nicknames =
        {
            "Сивий", "Одноокий", "Тихий", "Рудий", "Ворон", "Грім", "Кремінь", "Чайка", "Скеля", "Туман", "Блискавка",
            "Барракуда", "Якір", "Солоний", "Кит", "Бурун", "Шквал", "Мартин", "Лоцман", "Шрам", "Вугіль", "Риф",
        };

        // The draws of one captain, from one generator: the arena's bot seed (M20.10) gives the same captain for the same battle
        static float Value(System.Random r) => (float)r.NextDouble();
        static float Range(System.Random r, float a, float b) => a + (b - a) * (float)r.NextDouble();
        static int Range(System.Random r, int a, int b) => r.Next(a, b);

        static float Gauss(System.Random r)
        {
            float u1 = 1f - Value(r), u2 = Value(r);
            return Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Sin(2f * Mathf.PI * u2);
        }

        /// <summary>
        /// A new captain for one battle. 2026-12-10: built from the sliders, not from the saved captains — 30% around one of
        /// the saved (his axes + noise 0.2), 70% every axis at random with 3 of them pushed to the nearer end (a captain
        /// with a face, not a grey middle); 2–4 tricks drilled (likelier the more his axes lean to them, mastery 0.5..1),
        /// the rest barely (0..0.3); 0–2 habits that don't clash; a made-up name.
        /// </summary>
        public static Captain Random() => Random(new System.Random(UnityEngine.Random.Range(int.MinValue, int.MaxValue)));

        /// <summary>
        /// The same as <see cref="Random()"/>, every draw from <paramref name="r"/>: the same generator state gives the same
        /// captain. <paramref name="shippedOnly"/> (the arena's bot seed, M20.10): "around a saved one" only from the captains
        /// shipped with the game, by name — one saved by the player between two runs must not change the same seed's captains.
        /// Both draws of "around" are made even with no captain to take, so the rest never shifts.
        /// </summary>
        public static Captain Random(System.Random r, bool shippedOnly = false)
        {
            var c = new Captain { generated = true };
            IReadOnlyList<Captain> saved = All;
            if (shippedOnly)
            {
                var list = new List<Captain>();
                foreach (var x in All) if (x.preset) list.Add(x);
                list.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
                saved = list;
            }
            float aroundRoll = Value(r);
            int aroundAt = Range(r, 0, 1 << 30);
            Captain around = saved.Count > 0 && aroundRoll < 0.3f ? saved[aroundAt % saved.Count] : null;
            for (int i = 0; i < Captain.AxisCount; i++)
                c.axes[i] = around != null ? Mathf.Clamp01(around.axes[i] + 0.2f * Gauss(r)) : Value(r);
            if (around == null)
                for (int n = 0; n < 3; n++)
                {
                    int i = Range(r, 0, Captain.AxisCount);
                    c.axes[i] = c.axes[i] >= 0.5f ? Range(r, 0.82f, 1f) : Range(r, 0f, 0.18f);
                }

            int tricks = Range(r, 2, 5);
            var pool = new List<int>();
            for (int i = 0; i < Captain.TrickCount; i++) { pool.Add(i); c.tricks[i] = Mathf.Round(Range(r, 0f, 0.3f) * 20f) / 20f; }
            for (int n = 0; n < tricks && pool.Count > 0; n++)
            {
                float sum = 0f;
                foreach (int i in pool) sum += c.Lean((Trick)i);
                float at = Value(r) * sum;
                int pick = pool[pool.Count - 1];
                foreach (int i in pool) { at -= c.Lean((Trick)i); if (at <= 0f) { pick = i; break; } }
                pool.Remove(pick);
                c.tricks[pick] = Mathf.Round(Range(r, 0.5f, 1f) * 20f) / 20f;
            }

            int habits = Range(r, 0, 3);
            for (int n = 0, guard = 0; n < habits && guard < 30; guard++)
            {
                var h = (Habit)Range(r, 0, Captain.HabitCount);
                if (c.Has(h)) continue;
                bool clash = false;
                for (int k = 0; k < Captain.HabitCount; k++) if (c.habits[k] && Captain.Clash(h, (Habit)k)) clash = true;
                if (clash) continue;
                c.habits[(int)h] = true;
                n++;
            }
            c.name = $"{Ranks[Range(r, 0, Ranks.Length)]} {Nicknames[Range(r, 0, Nicknames.Length)]}";
            for (int i = 0; i < Captain.AxisCount; i++) c.axes[i] = Mathf.Round(c.axes[i] * 100f) / 100f;
            return c;
        }
    }
}
