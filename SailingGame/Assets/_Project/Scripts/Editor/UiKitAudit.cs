using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>Reports common ways of bypassing the UI kit in the game's C# UI.</summary>
    public sealed class UiKitAudit : IPreprocessBuildWithReport
    {
        const string Prefix = "[UI Kit audit]";
        const string Scripts = "Assets/_Project/Scripts/";

        static readonly HashSet<string> SharedSources = new HashSet<string>(StringComparer.Ordinal)
        {
            "UI/HudIcons.cs",
            "UI/Toolkit/HudRoot.cs",
            "UI/Toolkit/Ui.cs",
            "UI/Toolkit/UiKit.cs",
            "UI/Toolkit/UiKitMainMenu.cs",
            "UI/Toolkit/UiTheme.cs",
        };

        // Blank comments and literals while keeping the original offsets for file and line references.
        static readonly Regex NonCode = new Regex(
            @"//[^\r\n]*|/\*[\s\S]*?\*/|""{3,}[\s\S]*?""{3,}|@""(?:""""|[^""])*""|""(?:\\.|[^""\\\r\n])*""|'(?:\\.|[^'\\\r\n])*'");

        static readonly (Regex Pattern, string Hint)[] Rules =
        {
            (new Regex(@"\bGUI\s*\.\s*skin\s*\.\s*(?:button|label|box|toggle|window|textField|textArea|font)\b"),
                "Unity skin style; use the shared component or typography"),
            (new Regex(@"\bnew\s+(?:UnityEngine\.UIElements\.)?(?:Button|Label|Toggle|TextField)\s*\("),
                "raw UI Toolkit control; use UiKit or Ui"),
            (new Regex(@"\bGUI\s*\.\s*backgroundColor\s*=\s*(?:Color\s*\.|new\s+Color(?:32)?\s*\()"),
                "local button or window tint; use a shared surface or selection state"),
            (new Regex(@"\bstyle\s*\.\s*(?:backgroundColor|unityFontDefinition|unityFont|border(?:Top|Right|Bottom|Left)Color)\s*=(?!\s*UiTheme\b)\s*[^=\s]|\.\s*(?:Fill|Frame)\s*\([^;]*?\bnew\s+Color(?:32)?\s*\("),
                "local surface, border or font; check UiTheme and the shared styles"),
            (new Regex(@"\b\w*[Ii]con\s*\?\?=\s*(?:Drawn|PaintIcon|MakeIcon|DrawIcon)\s*\(|\bResources\s*\.\s*Load\s*<\s*VectorImage\s*>"),
                "locally drawn icon; check the shared HudIcons catalogue"),
        };

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report) => Run();

        [MenuItem("SailingGame/Check UI Kit Usage")]
        public static void Run()
        {
            try
            {
                Report();
            }
            catch (IOException error)
            {
                Debug.LogWarning($"{Prefix} Could not read a script: {error.Message}");
            }
            catch (UnauthorizedAccessException error)
            {
                Debug.LogWarning($"{Prefix} Could not read a script: {error.Message}");
            }
        }

        static void Report()
        {
            string root = Path.Combine(Application.dataPath, "_Project", "Scripts");
            int files = 0, findings = 0;
            foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal))
            {
                string relative = file.Substring(root.Length + 1).Replace('\\', '/');
                if (relative.Split('/').Contains("Editor") || SharedSources.Contains(relative)) continue;
                string source = File.ReadAllText(file);
                if (!relative.StartsWith("UI/", StringComparison.Ordinal) &&
                    !source.Contains("UnityEngine.UIElements") && !source.Contains("GUI.skin"))
                    continue;

                string code = NonCode.Replace(source, match => Regex.Replace(match.Value, @"[^\r\n]", " "));
                var matches = Rules.SelectMany(rule => rule.Pattern.Matches(code).Cast<Match>()
                    .Select(match => (Position: match.Index, rule.Hint))).OrderBy(match => match.Position);
                var lines = new HashSet<(int Number, string Hint)>();
                int number = 1, cursor = 0;
                foreach (var match in matches)
                {
                    while (cursor < match.Position)
                        if (source[cursor++] == '\n') number++;
                    lines.Add((number, match.Hint));
                }
                if (lines.Count == 0) continue;

                files++;
                findings += lines.Count;
                string path = Scripts + relative;
                string details = string.Join("\n", lines.OrderBy(line => line.Number).ThenBy(line => line.Hint, StringComparer.Ordinal)
                    .Select(line => $"  {path}:{line.Number}: {line.Hint}"));
                Debug.LogFormat(LogType.Warning, LogOption.NoStacktrace, AssetDatabase.LoadAssetAtPath<MonoScript>(path),
                    "{0} {1} ({2} findings)\n{3}", Prefix, relative, lines.Count, details);
            }

            Debug.Log($"{Prefix} {findings} findings in {files} files.");
        }
    }
}
