using System.Collections.Generic;
using System.IO;
using SailingGame.AI;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Gathers every battle's summary into the project's BattleData/battles (kept in git: everyone's battles meet there)
    /// and folds them into BattleData/BotKnowledge.json, the AI's knowledge (BotKnowledge). Summaries come from the
    /// editor's Logs/battles and from every build's Builds/*/Logs/battles. Runs by itself on every build (the matrix is
    /// copied next to the .exe), when a test scene is created, and when Play is pressed; or SailingGame → Rebuild Bot Knowledge.
    /// </summary>
    [InitializeOnLoad]
    public class BotKnowledgeBuilder : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        public int callbackOrder => 0;

        static BotKnowledgeBuilder()
        {
            EditorApplication.playModeStateChanged += s =>
            {
                if (s == PlayModeStateChange.ExitingEditMode) Rebuild(false);
            };
        }

        static string ProjectRoot => Path.GetDirectoryName(Application.dataPath);
        static string DataDir => Path.Combine(ProjectRoot, "BattleData");
        static string BattlesDir => Path.Combine(DataDir, "battles");
        static string KnowledgeFile => Path.Combine(DataDir, BotKnowledge.FileName);

        [MenuItem("SailingGame/Rebuild Bot Knowledge")]
        public static void RebuildMenu() => Rebuild(true);

        /// <summary>Copies new summaries into BattleData/battles, then folds them all into BotKnowledge.json.</summary>
        public static void Rebuild(bool verbose)
        {
            try
            {
                Directory.CreateDirectory(BattlesDir);
                int copied = 0;
                foreach (string src in Sources())
                {
                    if (!Directory.Exists(src)) continue;
                    foreach (string f in Directory.GetFiles(src, "*.summary.json"))
                    {
                        string dst = Path.Combine(BattlesDir, Path.GetFileName(f));
                        if (File.Exists(dst) && new FileInfo(dst).Length == new FileInfo(f).Length) continue;
                        File.Copy(f, dst, true);
                        copied++;
                    }
                }

                var battles = new List<BotKnowledge.BattleSummary>();
                foreach (string f in Directory.GetFiles(BattlesDir, "*.summary.json"))
                {
                    try
                    {
                        var b = JsonUtility.FromJson<BotKnowledge.BattleSummary>(File.ReadAllText(f));
                        if (b != null) battles.Add(b);
                    }
                    catch (System.Exception e) { Debug.LogWarning($"[Knowledge] skipped {Path.GetFileName(f)}: {e.Message}"); }
                }
                var d = BotKnowledge.Aggregate(battles);
                File.WriteAllText(KnowledgeFile, JsonUtility.ToJson(d));
                string msg = $"[Knowledge] {d.battles} battles, {d.volleys} broadsides, {d.moves.Count} kinds of move ({copied} new) → {KnowledgeFile}";
                if (verbose || copied > 0) Debug.Log(msg);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[Knowledge] cannot rebuild: {e.Message}");
            }
        }

        static IEnumerable<string> Sources()
        {
            yield return Path.Combine(ProjectRoot, "Logs", "battles");
            string builds = Path.Combine(ProjectRoot, "Builds");
            if (!Directory.Exists(builds)) yield break;
            foreach (string b in Directory.GetDirectories(builds))
                yield return Path.Combine(b, "Logs", "battles");
        }

        public void OnPreprocessBuild(BuildReport report) => Rebuild(true);

        public void OnPostprocessBuild(BuildReport report)
        {
            string exe = report.summary.outputPath;
            string dir = string.IsNullOrEmpty(exe) ? null : Path.GetDirectoryName(exe);
            if (dir == null || !File.Exists(KnowledgeFile)) return;
            File.Copy(KnowledgeFile, Path.Combine(dir, BotKnowledge.FileName), true);
            Debug.Log($"[Knowledge] copied next to the build: {dir}");
        }
    }
}
