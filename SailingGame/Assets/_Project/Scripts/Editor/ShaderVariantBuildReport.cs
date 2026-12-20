using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SailingGame.Core;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.EditorTools
{
    sealed class ShaderVariantBuildReport : IPreprocessShaders
    {
        const string Header = "Shader\tSubshaderIndex\tPassIndex\tPass\tPassType\tStage\tCompilerPlatform\tGraphicsTier\tKeywords";
        static readonly string[] Shaders = { "SailingGame/ShipSurface", "SailingGame/IslandTerrain", "SailingGame/Ocean" };
        static SortedSet<string> rows;
        static HashSet<string> shadersSeen;
        static int buildQuality;

        public int callbackOrder => int.MaxValue;

        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
        {
            if (buildQuality != GraphicsPresets.Free && shader.name == GraphicsPresets.OceanShaderName)
            {
                int before = data.Count;
                // The no-keyword sampler fallback and all weather and lighting combinations remain available.
                for (int i = data.Count - 1; i >= 0; --i)
                {
                    if (data[i].shaderKeywordSet.GetShaderKeywords().Any(keyword =>
                        !GraphicsPresets.AllowsOceanKeyword(buildQuality, keyword.name)))
                        data.RemoveAt(i);
                }
                if (before != data.Count)
                    Debug.Log($"[Build Quality] {shader.name}/{snippet.passName} {snippet.shaderType}: {before} → {data.Count} variants");
            }

            if (rows == null || Array.IndexOf(Shaders, shader.name) < 0) return;
            foreach (var variant in data)
            {
                var keywords = variant.shaderKeywordSet.GetShaderKeywords().Select(keyword => keyword.name)
                    .OrderBy(keyword => keyword, StringComparer.Ordinal);
                rows.Add($"{shader.name}\t{snippet.pass.SubshaderIndex}\t{snippet.pass.PassIndex}\t{snippet.passName}\t" +
                         $"{snippet.passType}\t{snippet.shaderType}\t{variant.shaderCompilerPlatform}\t{variant.graphicsTier}\t" +
                         string.Join(" ", keywords));
                shadersSeen.Add(shader.name);
            }
        }

        internal static BuildReport BuildQualityPlayer(BuildPlayerOptions options, int quality)
        {
            buildQuality = quality;
            try { return BuildPipeline.BuildPlayer(options); }
            finally { buildQuality = GraphicsPresets.Free; }
        }

        internal static BuildReport Build(BuildPlayerOptions options, bool checkMainPreset)
        {
            rows = new SortedSet<string>(StringComparer.Ordinal);
            shadersSeen = new HashSet<string>(StringComparer.Ordinal);
            bool previousStrictMatching = PlayerSettings.strictShaderVariantMatching;
            try
            {
                if (checkMainPreset) PlayerSettings.strictShaderVariantMatching = true;
                var report = BuildQualityPlayer(options, checkMainPreset ? GraphicsPresets.Medium : GraphicsPresets.Free);
                if (report.summary.result != BuildResult.Succeeded) return report;

                var missing = Shaders.Where(shader => !shadersSeen.Contains(shader)).ToArray();
                if (missing.Length > 0)
                    throw new BuildFailedException("No shader variants recorded for " + string.Join(", ", missing));

                string directory = Path.Combine(Path.GetDirectoryName(options.locationPathName), "Logs");
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, $"shader-variants-{report.summary.guid}.tsv");
                File.WriteAllLines(path, new[] { Header }.Concat(rows));
                Debug.Log($"[Shader Diagnostics] {rows.Count} distinct rows written to {path}");
                return report;
            }
            finally
            {
                rows = null;
                shadersSeen = null;
                if (checkMainPreset) PlayerSettings.strictShaderVariantMatching = previousStrictMatching;
            }
        }
    }
}
