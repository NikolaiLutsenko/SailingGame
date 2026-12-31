using System;
using System.Globalization;
using System.IO;
using System.Text;
using SailingGame.MapGen;
using UnityEngine;

namespace SailingGame.Career
{
    public enum SlotStatus
    {
        Empty,
        Good,
        /// <summary>There is a file, but no career can be read from it.</summary>
        Damaged,
        /// <summary>Saved by a newer version of the game.</summary>
        Newer,
    }

    /// <summary>What a save slot holds.</summary>
    public sealed class CareerSlot
    {
        /// <summary>1…<see cref="CareerSaves.Slots"/>.</summary>
        public int number;
        public SlotStatus status;
        /// <summary>Only in a good slot.</summary>
        public CareerState career;
        /// <summary>What is wrong with a damaged one, for the log.</summary>
        public string error;
    }

    /// <summary>
    /// The career being played and its five save slots (MECHANICS.md M22.5): one JSON file each in the user's own folder,
    /// so every build on the machine sees the same slots. Main thread only.
    /// </summary>
    public static class CareerSaves
    {
        public const int Slots = 5;
        /// <summary>Version of the file. Raise it when old files need a conversion in <see cref="Parse"/>.</summary>
        public const int Format = 1;

        /// <summary>The career being played; null = none.</summary>
        public static CareerState Current { get; private set; }
        /// <summary>Its slot; 0 = none.</summary>
        public static int CurrentSlot { get; private set; }

        /// <summary>Where the slots are; only the self-test changes it.</summary>
        public static string Folder
        {
            get => folder ??= Path.Combine(Application.persistentDataPath, "Career");
            set => folder = value;
        }
        static string folder;

        public static string PathOf(int slot)
        {
            if (slot < 1 || slot > Slots) throw new ArgumentOutOfRangeException(nameof(slot));
            return Path.Combine(Folder, $"slot{slot}.json");
        }

        // ------------------------------------------------------------------ the career being played

        /// <summary>Puts a new career into an empty slot and makes it the current one. False: the slot is taken (even by a
        /// damaged file — delete it first), or the file could not be written.</summary>
        public static bool Begin(int slot, CareerState career)
        {
            if (File.Exists(PathOf(slot)) || !Write(slot, career)) return false;
            Current = career;
            CurrentSlot = slot;
            return true;
        }

        /// <summary>Makes the career in a slot the current one. False: there is no good career in it.</summary>
        public static bool Continue(int slot)
        {
            var s = Read(slot);
            if (s.status != SlotStatus.Good) return false;
            Current = s.career;
            CurrentSlot = slot;
            return true;
        }

        /// <summary>Saves the current career; call it at every stop on the map. False: not written, the previous save is
        /// whole.</summary>
        public static bool Save() => Current != null && Write(CurrentSlot, Current);

        /// <summary>Saves the current career and leaves it. False: not written, and the career stays current.</summary>
        public static bool Close()
        {
            if (Current != null && !Save()) return false;
            Drop();
            return true;
        }

        /// <summary>Leaves the current career without saving it.</summary>
        public static void Drop()
        {
            Current = null;
            CurrentSlot = 0;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void SaveOnQuit()
        {
            Drop();
            Application.quitting -= Quit;
            Application.quitting += Quit;
        }

        static void Quit() => Save();

        // ------------------------------------------------------------------ slots

        public static CareerSlot[] ReadAll()
        {
            var all = new CareerSlot[Slots];
            for (int i = 0; i < Slots; i++) all[i] = Read(i + 1);
            return all;
        }

        /// <summary>Never throws for a bad file: the slot says what is wrong.</summary>
        public static CareerSlot Read(int slot)
        {
            var s = new CareerSlot { number = slot };
            string path = PathOf(slot);
            if (!File.Exists(path)) return s;
            try { s.status = Parse(File.ReadAllText(path, Encoding.UTF8), out s.career, out s.error); }
            catch (Exception e)
            {
                s.status = SlotStatus.Damaged;
                s.error = e.Message;
            }
            if (s.status != SlotStatus.Good)
            {
                s.career = null;
                Debug.LogWarning($"[Career] {path}: {s.status}, {s.error}");
            }
            return s;
        }

        /// <summary>Empties a slot, a damaged one too. False: the file could not be deleted.</summary>
        public static bool Delete(int slot)
        {
            try { File.Delete(PathOf(slot)); }
            catch (DirectoryNotFoundException) { }
            catch (Exception e)
            {
                Debug.LogWarning($"[Career] {PathOf(slot)} not deleted: {e.Message}");
                return false;
            }
            if (slot == CurrentSlot) Drop();
            return true;
        }

        // ------------------------------------------------------------------ the file

        /// <summary>JsonUtility skips arrays of arrays, so the coasts lie beside the world.</summary>
        [Serializable]
        sealed class SaveFile
        {
            public int format;
            public CareerState career;
            /// <summary>By island, in the order of <see cref="WorldData.islands"/>.</summary>
            public Coast[] coasts;
            /// <summary><see cref="WorldData.shores"/>; none in a world of version 1.</summary>
            public Coast shores;
        }
        [Serializable] sealed class Coast { public Ring[] rings; }
        [Serializable] sealed class Ring { public float[] xz; }
        static Coast Lines(float[][] rings) => new Coast { rings = Array.ConvertAll(rings, r => new Ring { xz = r }) };

        /// <summary>The career as its file has it, and back; null: it is not a good one.</summary>
        internal static string Text(CareerState c) => JsonUtility.ToJson(new SaveFile
        {
            format = Format,
            career = c,
            coasts = c.world.islands.ConvertAll(i => Lines(i.outline)).ToArray(),
            shores = Lines(c.world.shores),
        });
        internal static CareerState FromText(string text) => Parse(text, out var career, out _) == SlotStatus.Good ? career : null;

        static bool Write(int slot, CareerState c)
        {
            string path = PathOf(slot), tmp = path + ".tmp";
            // A broken state must not take the place of a good save
            string wrong = Wrong(c);
            if (wrong != null)
            {
                Debug.LogError($"[Career] slot {slot} not saved: {wrong}");
                return false;
            }
            string before = c.savedAt;
            try
            {
                c.savedAt = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                byte[] bytes = new UTF8Encoding(false).GetBytes(Text(c));
                Directory.CreateDirectory(Folder);
                using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    f.Write(bytes, 0, bytes.Length);
                    f.Flush(true);   // on the disk before it takes the old file's place
                }
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
                return true;
            }
            catch (Exception e)
            {
                c.savedAt = before;
                Debug.LogError($"[Career] {path} not written: {e.Message}");
                return false;
            }
        }

        static SlotStatus Parse(string text, out CareerState career, out string error)
        {
            career = null;
            var file = JsonUtility.FromJson<SaveFile>(text);
            if (file == null || file.format < 1)
            {
                error = "not a career";
                return SlotStatus.Damaged;
            }
            if (file.format > Format)
            {
                error = $"format {file.format}, this game knows {Format}";
                return SlotStatus.Newer;
            }
            career = file.career;
            var islands = career?.world?.islands;
            if (islands == null || file.coasts == null || file.coasts.Length != islands.Count)
            {
                error = "islands without coasts";
                return SlotStatus.Damaged;
            }
            for (int i = 0; i < islands.Count; i++) islands[i].outline = Array.ConvertAll(file.coasts[i].rings, r => r.xz);
            career.world.shores = file.shores?.rings == null ? new float[0][] : Array.ConvertAll(file.shores.rings, r => r.xz);
            if (career.placeIsland < 0 || career.placeIsland >= islands.Count) career.atIsland = false;   // then from the map
            error = Wrong(career);
            return error == null ? SlotStatus.Good : SlotStatus.Damaged;
        }

        /// <summary>What makes the career unplayable; null = nothing.</summary>
        static string Wrong(CareerState c)
        {
            if (c == null) return "no career";
            if (!Finite(c.x) || !Finite(c.z) || !Finite(c.time) || c.time < 0 || !Finite(c.heading) || !Finite(c.speed)) return "position or time";
            if (c.ships == null || c.activeShip < 0 || c.activeShip >= c.ships.Count) return "no active ship";
            foreach (var s in c.ships) if (string.IsNullOrEmpty(s?.shipClass)) return "a ship without a class";
            var w = c.world;
            if (w == null || !(w.size > 0f) || w.islands == null || w.islands.Count == 0) return "no world";
            if (w.ports == null || w.archipelagos == null || !IsRing(w.mainland) || !Array.TrueForAll(w.shores, IsRing)) return "the world is not whole";
            for (int i = 0; i < w.islands.Count; i++)
            {
                var isl = w.islands[i];
                if (isl.id != i || isl.archipelago >= w.archipelagos.Count || isl.outline == null || isl.outline.Length == 0
                    || !Array.TrueForAll(isl.outline, IsRing)) return $"island {i}";
            }
            foreach (var p in w.ports) if (p.island < -1 || p.island >= w.islands.Count) return $"port {p.id}";
            foreach (var a in w.archipelagos)
                foreach (int i in a.islands) if (i < 0 || i >= w.islands.Count) return $"archipelago {a.name}";
            return null;
        }

        static bool IsRing(float[] xz) => xz != null && xz.Length >= 6 && xz.Length % 2 == 0;
        static bool Finite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }
}
