using System;
using System.IO;
using System.Text;
using SailingGame.AI;
using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// SailingGame → Battle Report: the same statistics as the in-game window (F10, AI/BattleStats), as one page —
    /// BattleData/report.html, opened in the browser. Gathers the battles first (BotKnowledgeBuilder).
    /// </summary>
    public static class BattleReport
    {
        [MenuItem("SailingGame/Battle Report")]
        public static void Make()
        {
            BotKnowledgeBuilder.Rebuild(false);
            var battles = BattleStats.LoadAll();
            if (battles.Count == 0)
            {
                EditorUtility.DisplayDialog("Battle Report", "No battles yet: play one (the editor or a build) and try again.", "OK");
                return;
            }
            string path = Path.Combine(BotKnowledgeBuilder.DataFolder, "report.html");
            File.WriteAllText(path, Html(BattleStats.Build(battles)), new UTF8Encoding(false));
            Debug.Log($"[Report] {battles.Count} battles → {path}");
            Application.OpenURL("file:///" + path.Replace('\\', '/'));
        }

        static string Html(System.Collections.Generic.List<BattleStats.Section> sections)
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html><html><head><meta charset='utf-8'><title>Battle report</title><style>")
              .Append("body{font:14px/1.45 system-ui,Segoe UI,sans-serif;background:#12151a;color:#dde3ea;margin:24px auto;max-width:1200px;padding:0 16px}")
              .Append("h1{font-size:24px}h2{font-size:18px;margin-top:34px;border-bottom:1px solid #333b45;padding-bottom:4px}h3{font-size:14px;margin:16px 0 2px}")
              .Append("table{border-collapse:collapse;margin:4px 0 10px;font-variant-numeric:tabular-nums}")
              .Append("td,th{padding:3px 10px;border-bottom:1px solid #262c34;text-align:right;white-space:nowrap}th{color:#9aa6b4;font-weight:600}")
              .Append("td:first-child,th:first-child{text-align:left}.You{color:#9fd0ff}.AI{color:#ff9c8a}.Good{color:#86e08a}.Bad{color:#ff7a6e;font-weight:600}")
              .Append(".Dim{color:#7d8794}.bar{display:inline-block;height:9px;border-radius:2px;vertical-align:middle;margin-left:6px;background:#9fd0ff}")
              .Append(".note{color:#9aa6b4;max-width:950px}nav a{color:#9fd0ff;margin-right:14px}")
              .Append("</style></head><body>");
            sb.Append($"<h1>Battle report</h1><p class='Dim'>made {DateTime.Now:yyyy-MM-dd HH:mm} · the same as the in-game window (F10)</p><nav>");
            for (int i = 0; i < sections.Count; i++) sb.Append($"<a href='#s{i}'>{Esc(sections[i].title)}</a>");
            sb.Append("</nav>");
            for (int i = 0; i < sections.Count; i++)
            {
                var s = sections[i];
                sb.Append($"<h2 id='s{i}'>{Esc(s.title)}</h2>");
                if (!string.IsNullOrEmpty(s.note)) sb.Append($"<p class='note'>{Esc(s.note)}</p>");
                foreach (var l in s.lines) sb.Append($"<p class='{l.tone}'>{Esc(l.text)}</p>");
                foreach (var t in s.tables)
                {
                    if (!string.IsNullOrEmpty(t.title)) sb.Append($"<h3>{Esc(t.title)}</h3>");
                    sb.Append("<table>");
                    if (t.headers != null)
                    {
                        sb.Append("<tr>");
                        foreach (string h in t.headers) sb.Append($"<th>{Esc(h)}</th>");
                        sb.Append("</tr>");
                    }
                    foreach (var r in t.rows)
                    {
                        sb.Append("<tr>");
                        foreach (var c in r)
                        {
                            string bar = c.bar >= 0f ? $"<span class='bar' style='width:{Mathf.Clamp01(c.bar) * 110f:F0}px'></span>" : "";
                            sb.Append($"<td class='{c.tone}'>{Esc(c.text)}{bar}</td>");
                        }
                        sb.Append("</tr>");
                    }
                    sb.Append("</table>");
                }
            }
            sb.Append("</body></html>");
            return sb.ToString();
        }

        static string Esc(string s) => string.IsNullOrEmpty(s) ? "" : s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
    }
}
