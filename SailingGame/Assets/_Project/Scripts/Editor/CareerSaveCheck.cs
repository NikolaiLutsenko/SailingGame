using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using SailingGame.Career;
using SailingGame.MapGen;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// The career's save slots checked without the game (MECHANICS.md M22.5), in Temp, never in the player's slots: a career
    /// comes back the same bit by bit, bad files are told from good ones, a broken write leaves the old save.
    /// Unity.exe -batchmode -quit -projectPath … -executeMethod SailingGame.EditorTools.CareerSaveCheck.Run
    /// </summary>
    public static class CareerSaveCheck
    {
        static bool ok;

        [MenuItem("SailingGame/Check Career Saves")]
        public static void Run()
        {
            if (Application.isPlaying) { Debug.LogError("[CareerSaveCheck] not while playing"); return; }
            string was = CareerSaves.Folder;
            string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp", "CareerSaveCheck");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            CareerSaves.Folder = dir;
            ok = true;
            try { Check(); }
            catch (Exception e) { ok = false; Debug.LogException(e); }
            finally
            {
                if (CareerSaves.CurrentSlot > 0) CareerSaves.Delete(CareerSaves.CurrentSlot);
                CareerSaves.Folder = was;
            }
            Debug.Log(ok ? "[CareerSaveCheck] OK" : "[CareerSaveCheck] FAILED");
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }

        static void Check()
        {
            foreach (var s in CareerSaves.ReadAll()) Is(s.status == SlotStatus.Empty, $"slot {s.number} empty at first");

            var t = Stopwatch.StartNew();
            var made = CareerState.New("Перша «кар'єра»", WorldGenerator.Generate(1, new WorldSettings()));
            Debug.Log($"[CareerSaveCheck] world in {t.ElapsedMilliseconds} ms");
            Is(CareerSaves.Begin(1, made), "a career begins");
            Is(!CareerSaves.Begin(1, made), "a taken slot is not overwritten");
            made.x += 1234.5678901234; made.time = 12.3456789012345;
            made.ships.Add(new CareerShip { shipClass = "Pinnace" });
            made.activeShip = 1;
            t.Restart();
            Is(CareerSaves.Save(), "it is saved again");
            long write = t.ElapsedMilliseconds;
            t.Restart();
            var read = CareerSaves.Read(1);
            Debug.Log($"[CareerSaveCheck] {new FileInfo(CareerSaves.PathOf(1)).Length / 1024} KB, written in {write} ms, read in {t.ElapsedMilliseconds} ms");
            Is(read.status == SlotStatus.Good, "it is read");
            string diff = Differs(made, read.career, "career");
            Is(diff == null, "the same bit by bit" + (diff == null ? "" : ": " + diff));

            string good = File.ReadAllText(CareerSaves.PathOf(1));
            var bad = new (string what, string text)[]
            {
                ("empty file", ""), ("zeros", new string('\0', 4096)), ("not JSON", "hello"), ("other JSON", "{}"),
                ("cut at 1 KB", good.Substring(0, 1024)), ("cut in half", good.Substring(0, good.Length / 2)),
                ("without the last character", good.Substring(0, good.Length - 1)),
                ("no active ship", good.Replace("\"activeShip\":1", "\"activeShip\":7")),
            };
            foreach (var (what, text) in bad)
            {
                File.WriteAllText(CareerSaves.PathOf(3), text);
                var all = CareerSaves.ReadAll();
                Is(all[2].status == SlotStatus.Damaged && all[0].status == SlotStatus.Good && all[1].status == SlotStatus.Empty, "damaged: " + what);
                Is(!CareerSaves.Continue(3) && !CareerSaves.Begin(3, made) && CareerSaves.CurrentSlot == 1, "  not played, not overwritten");
            }
            File.WriteAllText(CareerSaves.PathOf(3), good.Replace("{\"format\":1,", "{\"format\":999,"));
            Is(CareerSaves.Read(3).status == SlotStatus.Newer, "a newer game's save");
            Is(CareerSaves.Delete(3) && CareerSaves.Read(3).status == SlotStatus.Empty, "a bad slot is deleted");

            // the write cut short: half a temporary file, the save itself untouched
            File.WriteAllText(CareerSaves.PathOf(1) + ".tmp", good.Substring(0, good.Length / 2));
            Is(CareerSaves.Read(1).status == SlotStatus.Good && File.ReadAllText(CareerSaves.PathOf(1)) == good, "half a write leaves the save");
            Is(CareerSaves.Save() && CareerSaves.Read(1).status == SlotStatus.Good, "and the next one works");
            // the last step refused: somebody holds the file
            good = File.ReadAllText(CareerSaves.PathOf(1));
            made.time = 20;
            using (new FileStream(CareerSaves.PathOf(1), FileMode.Open, FileAccess.Read, FileShare.Read))
                Is(!CareerSaves.Save(), "a refused write is reported");
            Is(File.ReadAllText(CareerSaves.PathOf(1)) == good, "and leaves the save");
            made.time = double.NaN;
            Is(!CareerSaves.Save() && File.ReadAllText(CareerSaves.PathOf(1)) == good, "a broken state is not saved");
            made.time = 21;
            Is(CareerSaves.Close() && CareerSaves.Current == null, "the career is closed");
            Is(CareerSaves.Continue(1) && CareerSaves.Current.time == 21 && CareerSaves.Current.ActiveShip.shipClass == "Pinnace", "and continued");
        }

        static void Is(bool yes, string what)
        {
            Debug.Log($"[CareerSaveCheck] {(yes ? "ok" : "FAILED")}: {what}");
            ok &= yes;
        }

        /// <summary>The first public field that differs, by exact value; null = none.</summary>
        static string Differs(object a, object b, string at)
        {
            if (a == null || b == null) return a == b ? null : at + " (null)";
            var type = a.GetType();
            if (type != b.GetType()) return at + " (type)";
            if (type.IsPrimitive || type.IsEnum || a is string) return a.Equals(b) ? null : $"{at}: {a} / {b}";
            if (a is IList la)
            {
                var lb = (IList)b;
                if (la.Count != lb.Count) return $"{at}: {la.Count} / {lb.Count} items";
                for (int i = 0; i < la.Count; i++)
                    if (Differs(la[i], lb[i], $"{at}[{i}]") is string d) return d;
                return null;
            }
            foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Instance))
                if (Differs(f.GetValue(a), f.GetValue(b), at + "." + f.Name) is string d) return d;
            return null;
        }
    }
}
