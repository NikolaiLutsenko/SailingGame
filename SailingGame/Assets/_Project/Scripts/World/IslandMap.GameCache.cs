using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using SailingGame.MapGen;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SailingGame.World
{
    /// <summary>
    /// The game's map cache (MECHANICS.md M11.9, issue 40): the whole map as the worker made it — heights, ground, flora,
    /// water, shadows, minimaps, or the ice — kept on disk by its seed, so a test battle (QuickStart's slots) does not
    /// build it again. Read back it is the same map to the bit. On only when QuickStart sets <see cref="GameCacheDir"/>;
    /// never in the arena (its own cache, IslandMap.Cache.cs) or without pictures.
    ///
    /// The key holds everything the map is made of: the generator's version, a hash of the map code (MapGen and World,
    /// <see cref="CodeHash"/>), the shape of every stored class (<see cref="Schema"/>), the generator's and the flora's
    /// settings and the grid sizes. Any change there and the old file is simply not found: the map is made and written anew.
    /// Every field of <c>Built</c> but the float layer weights (the shader reads the packed control) goes in, each in its
    /// own Deflate chunk, packed and unpacked on all cores.
    /// </summary>
    public partial class IslandMap
    {
        /// <summary>Folder of the game's map files (QuickStart/maps beside the game); null = no cache.</summary>
        public static string GameCacheDir;
        /// <summary>The folder this map (seed, ice) is kept in by the player's choice (UI/MapHistory, #393); null: not kept.
        /// It goes before <see cref="GameCacheDir"/>.</summary>
        public static Func<int, bool, string> KeptDir;
        /// <summary>A map file has been written (its path). Called on the worker.</summary>
        public static Action<string> KeptWritten;

        /// <summary>What a map is made by, but for its seed and settings: another code — the same seed may give another map.</summary>
        public static string MapCode => $"{MapData.GeneratorVersion}-{CodeTag}";

        const int GameCacheFormat = 2;   // 2: a window of the world is kept lean (IslandMap.Lean.cs)
        static readonly byte[] GameMagic = Encoding.ASCII.GetBytes("SGMAPG\r\n");

        /// <summary>The file for this map, or null when the cache is off. Main thread (JsonUtility).</summary>
        string GameCachePath(int s, bool ice, MapGenSettings st, int hr, int ar, int blur, IslandFlora.Settings? fs)
        {
            pendingGameName = null;
            if (GameCacheDir == null && KeptDir == null) return null;
            string key = MapKey(st, hr, ar, blur, fs);
            if (key == null) return null;
            ulong h = Fnv(Encoding.UTF8.GetBytes(key), 0, -1);
            pendingGameName = $"{(ice ? "ice" : "isl")}_{s}_{h:x16}.map";
            string dir = KeptDir?.Invoke(s, ice) ?? GameCacheDir;
            return dir != null ? Path.Combine(dir, pendingGameName) : null;
        }

        /// <summary>Everything but the seed that a stored map is made of; null when maps are not to be stored.</summary>
        string MapKey(MapGenSettings st, int hr, int ar, int blur, IslandFlora.Settings? fs)
        {
            if (LogicOnly || KeepFine || SailingGame.Core.Looks.Off) return null;
            string code = CodeHash;
            if (code == null) return null;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            var key = new StringBuilder();
            key.Append(MapData.GeneratorVersion).Append('|').Append(GameCacheFormat).Append('|').Append(code).Append('|').Append(Schema)
               .Append('|').Append(JsonUtility.ToJson(st)).Append('|').Append(hr).Append(',').Append(ar).Append(',').Append(blur)
               .Append(',').Append(noEco).Append(',').Append(NoFlora);
            if (fs.HasValue) key.Append('|').Append(fs.Value.tree.ToString("R", ci)).Append(',').Append(fs.Value.bush.ToString("R", ci)).Append(',').Append(fs.Value.rock.ToString("R", ci))
                                .Append(',').Append(fs.Value.forest.ToString("R", ci));   // the forest's density (settings)
            return key.ToString();
        }

        /// <summary>The map file's seed (QuickStart keeps the files of its slots and drops the rest); 0 if not a map file.</summary>
        public static int GameCacheSeed(string file)
        {
            var parts = Path.GetFileNameWithoutExtension(file).Split('_');
            return parts.Length == 3 && int.TryParse(parts[1], out int s) ? s : 0;
        }

        /// <summary>The cache file of the map being made (null: the cache is off); written once a battle takes the map.</summary>
        string pendingGameFile;
        /// <summary>The name its file has or would have; null when maps are not to be stored.</summary>
        string pendingGameName;

        /// <summary>The player has just chosen this map to be kept (#393): if it is the next battle's, it is written now, or
        /// once a battle takes it when it is still being made.</summary>
        public void KeepNext(int s, bool ice)
        {
            string dir = KeptDir?.Invoke(s, ice);
            if (dir == null || pending == null || pendingGameName == null || nextOpen || pendingSeed != s || nextIce != ice) return;
            string path = Path.Combine(dir, pendingGameName);
            if (pending.Status == TaskStatus.RanToCompletion) Store(path, pending.Result, s);
            else pendingGameFile = path;
        }

        /// <summary>Worker thread: the map from its file, or made — written later, when a battle takes it (<see cref="SaveTaken"/>).</summary>
        static Built BuildGameCached(string path, int seed, Func<Built> make, BuildProgress p)
        {
            var t = Stopwatch.StartNew();
            string why = "none yet";
            Built b = null;
            if (File.Exists(path))
            {
                try { b = ReadGameCache(path, seed); if (b == null) why = "bad file"; }
                catch (Exception e) { why = "bad file, " + e.GetType().Name + ": " + e.Message; }
                if (b == null)   // out of the way, or the map made anew would not be written
                    try { File.Delete(path); }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
            if (b != null)
            {
                b.stages = $"read from the map cache in {t.ElapsedMilliseconds} ms ({Path.GetFileName(path)}; made in {b.seconds:F2} s when it was built)";
                b.seconds = (float)t.Elapsed.TotalSeconds;
                PlaceUsed(path);
                p.Step("", 1f);
                return b;
            }
            b = make();
            b.stages += $" cache ({why}): written when a battle takes it";
            return b;
        }

        /// <summary>
        /// Main thread: the map just taken for a battle goes into the cache, on a worker, not waited for (issue 108) — a map
        /// made ahead and never fought on is never written. One read from the cache is not written again.
        /// </summary>
        void SaveTaken(Built b, int seed)
        {
            string path = pendingGameFile;
            pendingGameFile = pendingGameName = null;
            Store(path, b, seed);
        }

        static void Store(string path, Built b, int seed)
        {
            if (path == null || b == null || File.Exists(path)) return;
            Task.Run(() =>
            {
                SailingGame.MapGen.MapThreads.InBackground();   // written as the battle begins: a few cores (issue 124)
                try
                {
                    Debug.Log($"[Map] seed {seed}: cache {WriteGameCache(path, seed, b)}");
                    if (placesDir != null && Path.GetDirectoryName(path) == placesDir) TrimPlaces(placesDir);
                    KeptWritten?.Invoke(path);
                }
                catch (Exception e) { Debug.LogWarning($"[Map] seed {seed}: cache not written: {e.GetType().Name}: {e.Message}"); }
            });
        }

        // ------------------------------------------------------------------ the file

        /// <summary>The fields of Built that go in: all but the float layer weights (alpha; rebuilt from control if ever wanted).</summary>
        static FieldInfo[] GameFields => gameFields ??= Array.FindAll(MapBlob.Fields(typeof(Built)), f => f.Name != nameof(Built.alpha));
        static FieldInfo[] gameFields;

        static string WriteGameCache(string path, int seed, Built b)
        {
            var t = Stopwatch.StartNew();
            var fields = GameFields;
            var chunks = new byte[fields.Length][];
            bool lean = Lean(b);
            Parallel.For(0, fields.Length, SailingGame.MapGen.MapThreads.Options, i =>
            {
                if (lean && LeanWrite(b, fields[i].Name, out chunks[i])) return;
                using (var ms = new MemoryStream())
                {
                    using (var z = new DeflateStream(ms, System.IO.Compression.CompressionLevel.Fastest, true))
                    using (var w = new BinaryWriter(z))
                        MapBlob.Write(w, fields[i].GetValue(b), fields[i].FieldType);
                    chunks[i] = ms.ToArray();
                }
            });
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = $"{path}.{Process.GetCurrentProcess().Id}.{Guid.NewGuid():N}.tmp";
            long total = 0;
            try
            {
                using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                using (var w = new BinaryWriter(f))
                {
                    w.Write(GameMagic); w.Write(GameCacheFormat); w.Write(seed); w.Write(fields.Length);
                    for (int i = 0; i < fields.Length; i++)
                    {
                        w.Write(fields[i].Name); w.Write(chunks[i].Length); w.Write(Fnv(chunks[i], 0, chunks[i].Length));
                        total += chunks[i].Length;
                    }
                    foreach (var c in chunks) w.Write(c);
                }
            }
            catch (IOException)   // no room on the disk: not even the part of it
            {
                try { File.Delete(tmp); } catch (IOException) { }
                throw;
            }
            try { File.Delete(path); } catch (IOException) { }
            try { File.Move(tmp, path); }   // whole or not at all: a reader never sees a half-written file
            catch (IOException)
            {
                try { File.Delete(tmp); } catch (IOException) { }
                return File.Exists(path) ? "written by another copy first" : "not written (the move failed)";
            }
            return $"written, {total / 1048576f:F0} MB in {t.ElapsedMilliseconds} ms ({Path.GetFileName(path)})";
        }

        static Built ReadGameCache(string path, int seed, bool ownSeed = true)
        {
            byte[] all = File.ReadAllBytes(path);
            var fields = GameFields;
            var names = new string[fields.Length];
            var at = new int[fields.Length];
            var len = new int[fields.Length];
            var hash = new ulong[fields.Length];
            using (var r = new BinaryReader(new MemoryStream(all, false)))
            {
                var magic = r.ReadBytes(GameMagic.Length);
                for (int i = 0; i < GameMagic.Length; i++) if (magic.Length != GameMagic.Length || magic[i] != GameMagic[i]) return null;
                if (r.ReadInt32() != GameCacheFormat || r.ReadInt32() != seed || r.ReadInt32() != fields.Length) return null;
                for (int i = 0; i < fields.Length; i++) { names[i] = r.ReadString(); len[i] = r.ReadInt32(); hash[i] = r.ReadUInt64(); }
                long pos = r.BaseStream.Position;
                for (int i = 0; i < fields.Length; i++)
                {
                    if (names[i] != fields[i].Name || len[i] < 0 || pos + len[i] > all.Length) return null;
                    at[i] = (int)pos; pos += len[i];
                }
                if (pos != all.Length) return null;
            }
            var values = new object[fields.Length];
            var leanAt = new List<int>();   // read after the rest: they are made from it
            bool ok = true;
            Parallel.For(0, fields.Length, SailingGame.MapGen.MapThreads.Options, i =>
            {
                if (Fnv(all, at[i], len[i]) != hash[i]) { ok = false; return; }
                if (IsLean(all, at[i], len[i])) { lock (leanAt) leanAt.Add(i); return; }
                using (var z = new DeflateStream(new MemoryStream(all, at[i], len[i], false), CompressionMode.Decompress))
                using (var r = new BinaryReader(new BufferedStream(z, 1 << 20)))
                    values[i] = MapBlob.Read(r, fields[i].FieldType);
            });
            if (!ok) return null;
            var b = new Built();
            for (int i = 0; i < fields.Length; i++) fields[i].SetValue(b, values[i]);
            if (leanAt.Count > 0) LeanRead(b, all, leanAt.ConvertAll(i => (fields[i].Name, at[i], len[i])));
            if (b.map == null || (ownSeed && b.map.seed != seed)) return null;
            return b;
        }

        /// <summary>The classes that go in, field by field: another field or type and old files are not found.</summary>
        static string Schema => schema ??= MapBlob.Schema(typeof(Built));
        static string schema;

        // ------------------------------------------------------------------ the map code's hash

        /// <summary>
        /// A hash of the code that makes a map (Scripts/MapGen and Scripts/World, not the capture tools): in the editor from
        /// the files, in the build from MapCodeHash.txt that the build wrote into the game's data folder (MapCodeHashBuild).
        /// Null without it: then no cache, a map from a changed generator is never taken for the old one.
        /// </summary>
        public static string CodeHash
        {
            get
            {
                if (codeHashDone) return codeHash;
                codeHashDone = true;
                try
                {
                    if (Application.isEditor) codeHash = HashMapCode(Path.Combine(Application.dataPath, "_Project", "Scripts"));
                    else
                    {
                        string f = Path.Combine(Application.dataPath, CodeHashFile);
                        codeHash = File.Exists(f) ? File.ReadAllText(f).Trim() : null;
                    }
                }
                catch (Exception e) { Debug.LogWarning($"[Map] map code hash: {e.Message}"); }
                if (string.IsNullOrEmpty(codeHash)) { codeHash = null; Debug.LogWarning($"[Map] no {CodeHashFile}: the map cache is off"); }
                return codeHash;
            }
        }
        static string codeHash;
        static bool codeHashDone;

        public const string CodeHashFile = "MapCodeHash.txt";

        /// <summary>Files that only show a map or say when one is made; nothing of theirs is in a file. A constant the making
        /// reads does not belong in them (#375: a line of the log had spoilt all of the world's islands).</summary>
        static readonly HashSet<string> ShowOnly = new HashSet<string>
        {
            "IslandMap.Stream.cs", "IslandMap.Ahead.cs", "FarIslands.cs", "FarEdge.cs", "FarLand.cs", "LandTiles.cs", "LandCells.cs", "LandGround.cs", "LandSkin.cs", "LandShade.cs", "GroundBake.cs", "FloraImpostors.cs", "IslandFlora.Gather.cs",
        };

        /// <summary>FNV-1a over the map code's files (name and text, line ends ignored), as hex. Also the build's (MapCodeHashBuild).</summary>
        public static string HashMapCode(string scriptsDir)
        {
            var files = new List<string>();
            foreach (var dir in new[] { "MapGen", "World" })
            {
                string d = Path.Combine(scriptsDir, dir);
                if (!Directory.Exists(d)) continue;
                foreach (var f in Directory.GetFiles(d, "*.cs"))
                    if (!f.EndsWith("Capture.cs", StringComparison.Ordinal) && !ShowOnly.Contains(Path.GetFileName(f))) files.Add(f);
            }
            if (files.Count == 0) return null;
            files.Sort(StringComparer.Ordinal);
            ulong h = 14695981039346656037UL;
            foreach (var f in files)
            {
                var bytes = Encoding.UTF8.GetBytes(Path.GetFileName(f) + "\n" + File.ReadAllText(f).Replace("\r", ""));
                foreach (var x in bytes) { h ^= x; h *= 1099511628211UL; }
            }
            return h.ToString("x16");
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetGameCacheStatics()
        {
            GameCacheDir = placesDir = null;
            KeptDir = null; KeptWritten = null; NextDefault = null;
            codeHash = null; codeHashDone = false;
        }

        /// <summary>
        /// The editor's check (MapCacheCheck): a map made, written, read back and compared byte for byte, field by field;
        /// the times and the file's size. Main thread.
        /// </summary>
        public static string GameCacheSelfTest(int seed, bool ice, string dir)
        {
            var report = new StringBuilder();
            var t = Stopwatch.StartNew();
            var st = new MapGenSettings();
            Built made = ice ? BuildIce(seed, st.mapSize * st.worldScale, new BuildProgress())
                             : Build(seed, st, 4097, 1024, 3, new IslandFlora.Settings { tree = 1f, bush = 1f, rock = 1f, forest = 1f }, new BuildProgress());
            report.Append($"seed {seed} {(ice ? "ice" : "islands")}: made in {t.ElapsedMilliseconds} ms; ");
            string path = Path.Combine(dir, $"selftest_{seed}{(ice ? "_ice" : "")}.map");
            report.Append(WriteGameCache(path, seed, made)).Append("; ");
            t.Restart();
            var read = ReadGameCache(path, seed);
            report.Append($"read in {t.ElapsedMilliseconds} ms; ");
            if (read == null) return report.Append("READ FAILED").ToString();
            int same = 0;
            var differ = new List<string>();
            foreach (var f in GameFields)
            {
                if (Equal(f.GetValue(made), f.GetValue(read), f.FieldType)) same++;
                else differ.Add(f.Name);
            }
            report.Append(differ.Count == 0 ? $"all {same} fields identical" : $"{same} identical, DIFFER: {string.Join(", ", differ)}");
            if (!ice && made.control != null)
            {
                var a = AlphaFromControl(made.control);
                report.Append($"; alpha from control {a.GetLength(0)}² × {a.GetLength(2)}");
            }
            try { File.Delete(path); } catch (IOException) { }
            return report.ToString();
        }

        static bool Equal(object a, object b, Type t)
        {
            byte[] Bytes(object v)
            {
                using (var ms = new MemoryStream())
                {
                    using (var w = new BinaryWriter(ms, Encoding.UTF8, true)) MapBlob.Write(w, v, t);
                    return ms.ToArray();
                }
            }
            var x = Bytes(a); var y = Bytes(b);
            return x.Length == y.Length && Fnv(x, 0, x.Length) == Fnv(y, 0, y.Length);
        }

        /// <summary>The float layer weights from the packed control (a cached map has none): only the legacy terrain path wants them.</summary>
        static float[,,] AlphaFromControl(byte[] control)
        {
            int ar = ControlRes(control);
            var a = new float[ar, ar, LayerCount];
            int plane = ar * ar * 4;
            for (int z = 0; z < ar; z++)
                for (int x = 0; x < ar; x++)
                    for (int l = 0; l < LayerCount; l++)
                        a[z, x, l] = control[(l >> 2) * plane + (z * ar + x) * 4 + (l & 3)] / 255f;
            return a;
        }

        static int ControlRes(byte[] control) => (int)Math.Round(Math.Sqrt(control.Length / (ControlSlices * 4.0)));
    }

    /// <summary>
    /// Any object graph of plain classes and structs to bytes and back, by reflection: every instance field (public or
    /// not, in declaration order) but locks and delegates. Arrays and lists of plain structs go as their bytes, split into
    /// byte planes so that smooth numbers pack well. What it cannot store it throws on: the cache is then off for that map.
    /// Thread-safe.
    /// </summary>
    static class MapBlob
    {
        static readonly Dictionary<Type, FieldInfo[]> fields = new Dictionary<Type, FieldInfo[]>();
        static readonly Dictionary<Type, bool> plain = new Dictionary<Type, bool>();
        static readonly Dictionary<Type, (MethodInfo to, MethodInfo from)> bulk = new Dictionary<Type, (MethodInfo, MethodInfo)>();

        public static FieldInfo[] Fields(Type t)
        {
            lock (fields)
            {
                if (fields.TryGetValue(t, out var f)) return f;
                var list = new List<FieldInfo>();
                foreach (var x in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    if (x.FieldType != typeof(object) && !typeof(Delegate).IsAssignableFrom(x.FieldType)) list.Add(x);
                list.Sort((a, b) => a.MetadataToken.CompareTo(b.MetadataToken));
                return fields[t] = list.ToArray();
            }
        }

        /// <summary>No references inside: stored as raw bytes.</summary>
        static bool Plain(Type t)
        {
            if (t.IsPrimitive || t.IsEnum) return true;
            if (!t.IsValueType) return false;
            lock (plain) { if (plain.TryGetValue(t, out bool p)) return p; }
            bool all = true;
            foreach (var f in Fields(t)) if (!Plain(f.FieldType)) { all = false; break; }
            lock (plain) plain[t] = all;
            return all;
        }

        public static string Schema(Type root)
        {
            var sb = new StringBuilder();
            var seen = new HashSet<Type>();
            void Walk(Type t)
            {
                if (t.IsPrimitive || t.IsEnum || t == typeof(string) || !seen.Add(t)) return;
                if (t.IsArray) { Walk(t.GetElementType()); return; }
                if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>)) { Walk(t.GetGenericArguments()[0]); return; }
                sb.Append(t.FullName).Append('{');
                foreach (var f in Fields(t)) sb.Append(f.Name).Append(':').Append(f.FieldType.FullName).Append(';');
                sb.Append('}');
                foreach (var f in Fields(t)) Walk(f.FieldType);
            }
            Walk(root);
            ulong h = 14695981039346656037UL;
            foreach (var c in Encoding.UTF8.GetBytes(sb.ToString())) { h ^= c; h *= 1099511628211UL; }
            return h.ToString("x16");
        }

        public static void Write(BinaryWriter w, object v, Type t)
        {
            if (t.IsEnum) { w.Write(Convert.ToInt64(v)); return; }
            if (t.IsPrimitive) { WritePrimitive(w, v, t); return; }
            if (!t.IsValueType)
            {
                w.Write(v != null);
                if (v == null) return;
            }
            if (t == typeof(string)) { w.Write((string)v); return; }
            if (t.IsArray)
            {
                var a = (Array)v;
                var e = t.GetElementType();
                w.Write(a.Rank);
                for (int d = 0; d < a.Rank; d++) w.Write(a.GetLength(d));
                if (Plain(e)) { WriteBytes(w, ToBytes(a, e), a.Length); return; }
                if (a.Rank != 1) throw new NotSupportedException($"{t}: arrays of more than one rank of {e}");
                for (int i = 0; i < a.Length; i++) Write(w, a.GetValue(i), e);
                return;
            }
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            {
                var e = t.GetGenericArguments()[0];
                var list = (IList)v;
                w.Write(list.Count);
                if (Plain(e))
                {
                    var a = Array.CreateInstance(e, list.Count);
                    list.CopyTo(a, 0);
                    WriteBytes(w, ToBytes(a, e), a.Length);
                    return;
                }
                foreach (var x in list) Write(w, x, e);
                return;
            }
            if (typeof(UnityEngine.Object).IsAssignableFrom(t) || typeof(IDictionary).IsAssignableFrom(t))
                throw new NotSupportedException($"{t} cannot be stored");
            foreach (var f in Fields(t)) Write(w, f.GetValue(v), f.FieldType);
        }

        public static object Read(BinaryReader r, Type t)
        {
            if (t.IsEnum) return Enum.ToObject(t, r.ReadInt64());
            if (t.IsPrimitive) return ReadPrimitive(r, t);
            if (!t.IsValueType && !r.ReadBoolean()) return null;
            if (t == typeof(string)) return r.ReadString();
            if (t.IsArray)
            {
                var e = t.GetElementType();
                int rank = r.ReadInt32();
                var dims = new int[rank];
                for (int d = 0; d < rank; d++) dims[d] = r.ReadInt32();
                var a = Array.CreateInstance(e, dims);
                if (Plain(e)) { FromBytes(ReadBytes(r, a.Length), a, e); return a; }
                for (int i = 0; i < a.Length; i++) a.SetValue(Read(r, e), i);
                return a;
            }
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            {
                var e = t.GetGenericArguments()[0];
                int n = r.ReadInt32();
                if (Plain(e))
                {
                    var a = Array.CreateInstance(e, n);
                    FromBytes(ReadBytes(r, n), a, e);
                    return Activator.CreateInstance(t, a);
                }
                var list = (IList)Activator.CreateInstance(t, n);
                for (int i = 0; i < n; i++) list.Add(Read(r, e));
                return list;
            }
            object o = Activator.CreateInstance(t, true);   // its own constructor: locks and defaults the file does not hold
            foreach (var f in Fields(t)) f.SetValue(o, Read(r, f.FieldType));
            return o;
        }

        static void WritePrimitive(BinaryWriter w, object v, Type t)
        {
            switch (Type.GetTypeCode(t))
            {
                case TypeCode.Boolean: w.Write((bool)v); break;
                case TypeCode.Byte: w.Write((byte)v); break;
                case TypeCode.SByte: w.Write((sbyte)v); break;
                case TypeCode.Int16: w.Write((short)v); break;
                case TypeCode.UInt16: w.Write((ushort)v); break;
                case TypeCode.Int32: w.Write((int)v); break;
                case TypeCode.UInt32: w.Write((uint)v); break;
                case TypeCode.Int64: w.Write((long)v); break;
                case TypeCode.UInt64: w.Write((ulong)v); break;
                case TypeCode.Single: w.Write((float)v); break;
                case TypeCode.Double: w.Write((double)v); break;
                case TypeCode.Char: w.Write((ushort)(char)v); break;
                default: throw new NotSupportedException(t.ToString());
            }
        }

        static object ReadPrimitive(BinaryReader r, Type t)
        {
            switch (Type.GetTypeCode(t))
            {
                case TypeCode.Boolean: return r.ReadBoolean();
                case TypeCode.Byte: return r.ReadByte();
                case TypeCode.SByte: return r.ReadSByte();
                case TypeCode.Int16: return r.ReadInt16();
                case TypeCode.UInt16: return r.ReadUInt16();
                case TypeCode.Int32: return r.ReadInt32();
                case TypeCode.UInt32: return r.ReadUInt32();
                case TypeCode.Int64: return r.ReadInt64();
                case TypeCode.UInt64: return r.ReadUInt64();
                case TypeCode.Single: return r.ReadSingle();
                case TypeCode.Double: return r.ReadDouble();
                case TypeCode.Char: return (char)r.ReadUInt16();
                default: throw new NotSupportedException(t.ToString());
            }
        }

        // ------------------------------------------------------------------ raw arrays

        static byte[] ToBytes(Array a, Type e)
        {
            if (e.IsPrimitive)
            {
                var raw = new byte[Buffer.ByteLength(a)];
                Buffer.BlockCopy(a, 0, raw, 0, raw.Length);
                return raw;
            }
            if (a.Rank != 1) throw new NotSupportedException($"{e}[,]");
            return (byte[])Bulk(e).to.Invoke(null, new object[] { a });
        }

        static void FromBytes(byte[] raw, Array a, Type e)
        {
            if (e.IsPrimitive)
            {
                if (raw.Length != Buffer.ByteLength(a)) throw new InvalidDataException("array size");
                Buffer.BlockCopy(raw, 0, a, 0, raw.Length);
                return;
            }
            Bulk(e).from.Invoke(null, new object[] { raw, a });
        }

        static (MethodInfo to, MethodInfo from) Bulk(Type e)
        {
            lock (bulk)
            {
                if (bulk.TryGetValue(e, out var m)) return m;
                var self = typeof(MapBlob);
                var to = self.GetMethod(nameof(StructsToBytes), BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(e);
                var from = self.GetMethod(nameof(BytesToStructs), BindingFlags.NonPublic | BindingFlags.Static).MakeGenericMethod(e);
                return bulk[e] = (to, from);
            }
        }

        static byte[] StructsToBytes<T>(T[] a) where T : struct => MemoryMarshal.AsBytes(a.AsSpan()).ToArray();

        static void BytesToStructs<T>(byte[] raw, T[] a) where T : struct
        {
            var src = MemoryMarshal.Cast<byte, T>(raw.AsSpan());
            if (src.Length != a.Length || raw.Length != MemoryMarshal.AsBytes(a.AsSpan()).Length) throw new InvalidDataException("array size");
            src.CopyTo(a);
        }

        /// <summary>The bytes as planes (each element's byte 0, then every byte 1, …).</summary>
        static void WriteBytes(BinaryWriter w, byte[] raw, int count)
        {
            int size = count > 0 ? raw.Length / count : 1;
            w.Write(raw.Length); w.Write(size);
            if (size > 1)
            {
                var planes = new byte[raw.Length];
                for (int k = 0; k < size; k++)
                {
                    int o = k * count;
                    for (int i = 0, s = k; i < count; i++, s += size) planes[o + i] = raw[s];
                }
                raw = planes;
            }
            w.Write(raw);
        }

        static byte[] ReadBytes(BinaryReader r, int count)
        {
            int length = r.ReadInt32(), size = r.ReadInt32();
            byte[] raw = r.ReadBytes(length);
            if (raw.Length != length) throw new EndOfStreamException("the map file ends early");
            if (size > 1 && count > 0)
            {
                var back = new byte[length];
                for (int k = 0; k < size; k++)
                {
                    int o = k * count;
                    for (int i = 0, d = k; i < count; i++, d += size) back[d] = raw[o + i];
                }
                raw = back;
            }
            return raw;
        }
    }
}
