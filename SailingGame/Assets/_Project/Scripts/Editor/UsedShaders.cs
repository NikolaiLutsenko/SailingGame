using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Test builds only (#382, the user: no compiling of variants the test runs never drew): with -usedShaders &lt;list&gt; a build compiles the
    /// variants of the list alone (Tools/Shaders/used.py makes it of Player.log files of runs with -shaderLog). A shader or a pass that is not in the
    /// list at all keeps all of its own: a variant missing in the player is drawn by its nearest one, a pass with none would not be drawn.
    /// </summary>
    sealed class UsedShaders : IPreprocessShaders
    {
        static Dictionary<(string shader, string pass, string stage), List<HashSet<string>>> used;
        static int before, after;

        public int callbackOrder => 1000;   // after URP's own

        /// <param name="file">null: a full build</param>
        internal static void Take(string file)
        {
            used = null;
            before = after = 0;
            string mark = "";
            if (file != null)
            {
                string text = File.ReadAllText(file).Replace("\r", "");
                mark = Hash128.Compute(text).ToString();
                used = new Dictionary<(string, string, string), List<HashSet<string>>>();
                foreach (string line in text.Split('\n'))
                {
                    if (line.Length == 0 || line[0] == '#') continue;
                    var f = line.Split('\t');
                    if (!used.TryGetValue((f[0], f[1], f[2]), out var list)) used[(f[0], f[1], f[2])] = list = new List<HashSet<string>>();
                    list.Add(new HashSet<string>(f[3].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)));
                }
                if (used.Count == 0) throw new BuildFailedException($"No shader variants in {file}");
            }
            PerfBuild.SetDataMark("UsedShaders", mark, file == null);
        }

        internal static void Done()
        {
            if (used != null) Debug.Log($"[Used Shaders] {before} → {after} variants of the shaders in the list");
            used = null;
        }

        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
        {
            if (used == null) return;
            string pass = string.IsNullOrEmpty(snippet.passName) ? $"<Unnamed Pass {snippet.pass.PassIndex}>" : snippet.passName;
            string stage = snippet.shaderType == ShaderType.Vertex ? "vertex" : snippet.shaderType == ShaderType.Fragment ? "pixel" : snippet.shaderType.ToString().ToLowerInvariant();
            if (!used.TryGetValue((shader.name, pass, stage), out var list)) return;
            before += data.Count;
            // the log may name keywords this stage does not know
            var sets = data.Select(d => new HashSet<string>(d.shaderKeywordSet.GetShaderKeywords().Select(k => k.name))).ToArray();
            var known = new HashSet<string>(sets.SelectMany(s => s));
            var wanted = list.Select(l => new HashSet<string>(l.Where(known.Contains))).ToList();
            var keep = sets.Select(s => wanted.Any(s.SetEquals)).ToArray();
            if (keep.Any(k => k))
                for (int i = data.Count - 1; i >= 0; i--) if (!keep[i]) data.RemoveAt(i);
            after += data.Count;
        }
    }
}
