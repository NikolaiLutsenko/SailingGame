using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SailingGame.World;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The player's last maps (MECHANICS.md M19.38, #393): up to <see cref="Max"/> maps battles were fought on, for the new
    /// battle window's list. A map is its seed and kind (islands or ice), a small picture and the player's name for it.
    /// The chosen ones (★) are always on top, in the player's order; the rest follow, the last played first, and the oldest
    /// of them gives way to a new map. The chosen maps are also kept whole on disk (IslandMap.GameCache.cs), so they are
    /// read, not made. In the player's own folder (Maps in persistentDataPath), not beside the game as QuickStart's slots.
    /// The arena, batch and -capture* runs neither read nor write it.
    /// </summary>
    public static class MapHistory
    {
        [Serializable]
        public class Entry
        {
            public int seed;
            public bool ice;
            public int theme;
            public string biome, name = "";
            public long played;      // DateTime ticks
            public bool pinned;
            public string code;      // IslandMap.MapCode the picture was made by

            public string Key => KeyOf(seed, ice);
            /// <summary>The map code has changed since the picture: the seed may give another map now.</summary>
            public bool Stale => code != IslandMap.MapCode;
        }

        [Serializable]
        class Store
        {
            public bool topFirst;            // the next map: the list's top one, not a random one
            public bool keepFiles = true;    // the chosen maps whole on disk
            public Entry[] maps = new Entry[0];
        }

        public const int Max = 10, MaxName = 30;

        static Store store;
        static DateTime readAt;
        static bool? ignored;
        static string root;
        /// <summary>The chosen maps' keys while their files are kept: read by the worker that has written a file.</summary>
        static volatile HashSet<string> keptKeys = new HashSet<string>();
        static readonly object fileLock = new object();
        static long keptBytes;

        static string ListPath => Path.Combine(root, "maps.json");
        static string PicturesDir => Path.Combine(root, "Pictures");
        static string FilesDir => Path.Combine(root, "Files");

        static bool Ignored => ignored ??= Application.isBatchMode ||
            Array.Exists(Environment.GetCommandLineArgs(), a => a.StartsWith("-arena") || a.StartsWith("-capture"));

        public static string KeyOf(int seed, bool ice) => (ice ? "ice_" : "isl_") + seed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Begin()
        {
            store = null;
            ignored = null;
            readAt = default;
            root = Path.GetFullPath(Path.Combine(Application.persistentDataPath, "Maps"));
            if (Ignored) return;
            IslandMap.KeptDir = (seed, ice) => keptKeys.Contains(KeyOf(seed, ice)) ? FilesDir : null;
            IslandMap.KeptWritten = Written;
            IslandMap.NextDefault = () => Default;
            Refresh();
            Prune();
        }

        // ------------------------------------------------------------------ the list

        public static IReadOnlyList<Entry> Maps => store != null ? store.maps : Array.Empty<Entry>();
        /// <summary>Bytes the chosen maps' files take.</summary>
        public static long KeptBytes => Interlocked.Read(ref keptBytes);

        public static Entry Find(int seed, bool ice) => Find(KeyOf(seed, ice));

        static Entry Find(string key)
        {
            foreach (var e in Maps) if (e.Key == key) return e;
            return null;
        }

        /// <summary>The map the next battle begins with unless the player picks one: the list's top; null — a random one.</summary>
        public static (int seed, bool ice)? Default =>
            store != null && store.topFirst && store.maps.Length > 0 ? (store.maps[0].seed, store.maps[0].ice) : ((int, bool)?)null;

        public static bool TopFirst
        {
            get => store != null && store.topFirst;
            set => Change(s => s.topFirst = value);
        }

        /// <summary>The settings' box: the chosen maps whole on disk. Off: their files go at once.</summary>
        public static bool KeepFiles
        {
            get => store == null || store.keepFiles;
            set => Change(s => s.keepFiles = value);
        }

        /// <summary>Reads the list again if another copy of the game has written it. False: it could not be read now.</summary>
        public static bool Refresh()
        {
            if (Ignored) return false;
            try
            {
                if (!File.Exists(ListPath)) { store ??= new Store(); return true; }
                var at = File.GetLastWriteTimeUtc(ListPath);
                if (store != null && at == readAt) return true;
                string json = File.ReadAllText(ListPath);
                Store read = null;
                try { read = JsonUtility.FromJson<Store>(json); }
                catch (ArgumentException e)
                {
                    Debug.LogWarning($"[Maps] {ListPath} is damaged, a new list is begun (the old one: maps.bad.json): {e.Message}");
                    File.Copy(ListPath, Path.Combine(root, "maps.bad.json"), true);
                }
                store = read ?? new Store();
                store.maps = Array.FindAll(store.maps ?? new Entry[0], e => e != null && e.seed != 0);
                readAt = at;
                Keep();
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Maps] {ListPath} not read: {e.Message}");
                return false;
            }
        }

        /// <summary>One change of the list, made on what is on disk now and written whole.</summary>
        static void Change(Action<Store> change)
        {
            if (Ignored) return;
            bool known = Refresh();
            store ??= new Store();
            change(store);
            Order();
            Keep();
            if (known) Write();   // a list that could not be read is not written over
            Prune();
        }

        /// <summary>The chosen ones first in their order, the rest by the last play; past <see cref="Max"/> the last go.</summary>
        static void Order()
        {
            var list = new List<Entry>();
            foreach (var e in store.maps) if (e.pinned) list.Add(e);
            var rest = new List<Entry>();
            foreach (var e in store.maps) if (!e.pinned) rest.Add(e);
            rest.Sort((a, b) => b.played.CompareTo(a.played));
            foreach (var e in rest) if (list.Count < Max) list.Add(e);
            store.maps = list.ToArray();
        }

        static void Keep()
        {
            var keys = new HashSet<string>();
            if (store.keepFiles) foreach (var e in store.maps) if (e.pinned) keys.Add(e.Key);
            keptKeys = keys;
        }

        static void Write()
        {
            string tmp = $"{ListPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                Directory.CreateDirectory(root);
                File.WriteAllText(tmp, JsonUtility.ToJson(store, true));
                Put(tmp, ListPath);
                readAt = File.GetLastWriteTimeUtc(ListPath);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Maps] {ListPath} not written: {e.Message}");
                Drop(tmp);
            }
        }

        static void Put(string tmp, string path)
        {
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        static void Drop(string file)
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }

        // ------------------------------------------------------------------ what the player does

        /// <summary>A battle has begun on this map.</summary>
        public static void Played(int seed, bool ice, int theme, string biome, Color32[] picture)
        {
            if (Ignored || seed == 0) return;
            string key = KeyOf(seed, ice);
            var known = Find(key);
            if (known == null || known.Stale || !File.Exists(PicturePath(key))) SavePicture(key, picture);
            Change(s =>
            {
                var e = Find(key);
                if (e == null)
                {
                    e = new Entry { seed = seed, ice = ice };
                    Array.Resize(ref s.maps, s.maps.Length + 1);
                    s.maps[s.maps.Length - 1] = e;
                }
                e.theme = theme;
                e.biome = biome;
                e.played = DateTime.Now.Ticks;
                e.code = IslandMap.MapCode;
            });
        }

        /// <summary>A map of an older version has been made anew: its picture as it is now.</summary>
        public static void Redrawn(string key, int theme, Color32[] picture)
        {
            if (Ignored) return;
            SavePicture(key, picture);
            Change(s => { var e = Find(key); if (e != null) { e.theme = theme; e.code = IslandMap.MapCode; } });
        }

        public static void Pin(string key, bool on) => Change(s =>
        {
            var e = Find(key);
            if (e == null || e.pinned == on) return;
            e.pinned = on;
            if (on) ToEnd(s, e);   // the last of the chosen
        });

        /// <summary>The player's name for a map; a named map is chosen, so that it does not go by itself. Empty: no name.</summary>
        public static void Rename(string key, string name) => Change(s =>
        {
            var e = Find(key);
            if (e == null) return;
            name = (name ?? "").Trim();
            if (name.Length > MaxName) name = name.Substring(0, MaxName);
            e.name = name;
            if (name.Length > 0 && !e.pinned) { e.pinned = true; ToEnd(s, e); }
        });

        public static void Delete(string key) => Change(s => s.maps = Array.FindAll(s.maps, e => e.Key != key));

        /// <summary>A chosen map to this place among the chosen.</summary>
        public static void Move(string key, int to) => Change(s =>
        {
            var pinned = new List<Entry>(Array.FindAll(s.maps, x => x.pinned));
            int from = pinned.FindIndex(x => x.Key == key);
            if (from < 0) return;
            var e = pinned[from];
            pinned.RemoveAt(from);
            pinned.Insert(Mathf.Clamp(to, 0, pinned.Count), e);
            pinned.AddRange(Array.FindAll(s.maps, x => !x.pinned));
            s.maps = pinned.ToArray();
        });

        static void ToEnd(Store s, Entry e)
        {
            var list = new List<Entry>(s.maps);
            list.Remove(e);
            list.Add(e);
            s.maps = list.ToArray();
        }

        // ------------------------------------------------------------------ the pictures

        static string PicturePath(string key) => Path.Combine(PicturesDir, key + ".png");

        static void SavePicture(string key, Color32[] px)
        {
            const int n = IslandMap.MinimapSize;
            if (px == null || px.Length != n * n) return;
            string path = PicturePath(key), tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false);
            try
            {
                t.SetPixels32(px);
                Directory.CreateDirectory(PicturesDir);
                File.WriteAllBytes(tmp, t.EncodeToPNG());
                Put(tmp, path);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Maps] picture {key} not written: {e.Message}");
                Drop(tmp);
            }
            finally { UnityEngine.Object.Destroy(t); }
        }

        /// <summary>The map's picture with mips (it is shown small in the list), or null. The caller destroys it.</summary>
        public static Texture2D LoadPicture(string key)
        {
            try
            {
                string path = PicturePath(key);
                if (!File.Exists(path)) return null;
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, true)
                    { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave };
                if (t.LoadImage(File.ReadAllBytes(path))) return t;
                UnityEngine.Object.Destroy(t);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning($"[Maps] picture {key} not read: {e.Message}"); }
            return null;
        }

        // ------------------------------------------------------------------ the files

        /// <summary>Worker thread: a map file is written — the same map's files by other settings or another version go.</summary>
        static void Written(string path)
        {
            if (Path.GetDirectoryName(path) != FilesDir) return;
            string key = FileKey(path);
            lock (fileLock)
            {
                foreach (var f in Directory.GetFiles(FilesDir, key + "_*.map"))
                    if (f != path) Drop(f);
            }
            PruneFiles();   // the star may have been taken off meanwhile
        }

        /// <summary>"isl_404_0123….map" → "isl_404".</summary>
        static string FileKey(string path)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            int cut = name.LastIndexOf('_');
            return cut > 0 ? name.Substring(0, cut) : name;
        }

        static void Prune()
        {
            if (store == null) return;
            PruneFiles();
            try
            {
                if (!Directory.Exists(PicturesDir)) return;
                foreach (var f in new DirectoryInfo(PicturesDir).GetFiles())
                    if (f.Extension == ".tmp" ? Old(f) : f.Extension == ".png" && Find(Path.GetFileNameWithoutExtension(f.Name)) == null) Drop(f.FullName);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning($"[Maps] pictures not pruned: {e.Message}"); }
        }

        static bool Old(FileInfo f) => DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromHours(1);

        /// <summary>Any thread: the files of maps not chosen go; counts what is left.</summary>
        static void PruneFiles()
        {
            lock (fileLock)
            {
                long total = 0;
                try
                {
                    var keep = keptKeys;
                    if (Directory.Exists(FilesDir))
                        foreach (var f in new DirectoryInfo(FilesDir).GetFiles())
                        {
                            if (f.Extension == ".tmp") { if (Old(f)) Drop(f.FullName); }   // of a game that ended while writing
                            else if (f.Extension == ".map")
                            {
                                if (keep.Contains(FileKey(f.Name))) total += f.Length;
                                else Drop(f.FullName);
                            }
                        }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Debug.LogWarning($"[Maps] files not pruned: {e.Message}"); }
                Interlocked.Exchange(ref keptBytes, total);
            }
        }
    }
}
