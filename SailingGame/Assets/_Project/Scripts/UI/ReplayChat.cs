using System;
using System.Collections.Generic;
using System.IO;
using SailingGame.AI;
using SailingGame.UI.Toolkit;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// The replay's chat with Claude (MECHANICS.md M11.11). The game calls nobody: a question with the replay's id and the
    /// second goes as a line into Logs/replays/chat/questions.jsonl, a Claude Code session that follows the file answers with
    /// a line of answers.jsonl (Tools/Replay/replay.py answer), and the panel shows it.
    /// </summary>
    public class ReplayChat
    {
        [Serializable] class Entry { public long n; public string replay, text, file; public float t; }

        const string Control = "replayChat";
        static string Folder => Path.Combine(ReplayRecorder.Dir, "chat");
        static string Questions => Path.Combine(Folder, "questions.jsonl");
        static string Answers => Path.Combine(Folder, "answers.jsonl");

        readonly List<Entry> asked = new List<Entry>();
        readonly Dictionary<long, string> answers = new Dictionary<long, string>();
        ReplayData data;
        string draft = "", error = "";
        long answersSize = -1;
        float nextPoll;
        Vector2 scroll;
        bool toEnd;
        GUIStyle mine, his, field, time, placeholder, sendError;

        public bool Typing { get; private set; }
        public bool WantFocus;

        public void Open(ReplayData of)
        {
            data = of;
            asked.Clear();
            answers.Clear();
            answersSize = -1;
            nextPoll = 0f;
            draft = error = "";
            foreach (var q in Read(Questions)) if (q.replay == of.head.id) asked.Add(q);
            toEnd = true;
        }

        public void Close()
        {
            Typing = false;
            WantFocus = false;
            data = null;
        }

        static List<Entry> Read(string path)
        {
            var list = new List<Entry>();
            if (!File.Exists(path)) return list;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (!line.StartsWith("{") || !line.EndsWith("}")) continue;
                    try { list.Add(JsonUtility.FromJson<Entry>(line)); }
                    catch (ArgumentException) { }   // a broken line is not worth the rest
                }
            }
            catch (IOException e) { Debug.LogWarning($"[Replay] chat: {e.Message}"); }
            return list;
        }

        /// <summary>Looks for new answers twice a second.</summary>
        public void Poll()
        {
            if (Time.unscaledTime < nextPoll) return;
            nextPoll = Time.unscaledTime + 0.5f;
            long size = File.Exists(Answers) ? new FileInfo(Answers).Length : 0;
            if (size == answersSize) return;
            answersSize = size;
            foreach (var a in Read(Answers)) answers[a.n] = a.text;
            toEnd = true;
        }

        bool Send(float t)
        {
            var q = new Entry { n = DateTime.Now.Ticks, replay = data.head.id, t = t, text = draft.Trim(), file = data.path };
            try
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(Questions, JsonUtility.ToJson(q) + "\n");
            }
            catch (Exception e)
            {
                error = "Не записалось: " + e.Message;
                Debug.LogWarning($"[Replay] chat: {e.Message}");
                return false;
            }
            error = "";
            asked.Add(q);
            toEnd = true;
            return true;
        }

        public static string Clock(float t) => $"{(int)(t / 60f)}:{(int)(t % 60f):00}";

        string Answer(Entry q) => answers.TryGetValue(q.n, out var a) ? a : "Claude ще не відповів…";

        /// <summary>Draws the panel. <paramref name="seek"/>: the time of a question clicked (else -1); true: a question was sent.</summary>
        public bool Draw(Rect r, float clock, out float seek)
        {
            seek = -1f;
            if (mine == null)
            {
                his = UiKitGui.Label(UiTextRole.Body, wrap: true);
                his.fontSize = UiTheme.CompactControlFontSize;
                mine = new GUIStyle(his);
                mine.normal.textColor = UiTheme.DataPlayer;
                time = UiKitGui.Button(compact: true);
                time.fontSize = UiTheme.FontSize(UiTextRole.Caption);
                field = UiKitGui.TextField(compact: true);
                placeholder = UiKitGui.Label(UiTextRole.Caption, TextAnchor.MiddleLeft, UiTone.Muted);
                sendError = UiKitGui.Label(UiTextRole.Caption, TextAnchor.MiddleLeft, UiTone.Danger);
            }
            const float timeW = 46f;
            var view = new Rect(r.x, r.y, r.width, r.height - 34f);
            float w = r.width - 20f, total = 0f;
            foreach (var q in asked) total += mine.CalcHeight(new GUIContent(q.text), w - timeW - 6f) + his.CalcHeight(new GUIContent(Answer(q)), w - 12f) + 10f;
            if (toEnd) { scroll.y = total; toEnd = false; }
            scroll = UiKitGui.BeginVerticalScrollView(view, scroll, new Rect(0f, 0f, w, Mathf.Max(total, 10f)));
            float y = 0f;
            foreach (var q in asked)
            {
                float h = mine.CalcHeight(new GUIContent(q.text), w - timeW - 6f);
                if (GUI.Button(new Rect(0f, y + 1f, timeW, 20f), Clock(q.t), time)) seek = q.t;
                GUI.Label(new Rect(timeW + 6f, y, w - timeW - 6f, h), q.text, mine);
                y += h + 2f;
                string a = Answer(q);
                h = his.CalcHeight(new GUIContent(a), w - 12f);
                GUI.Label(new Rect(12f, y, w - 12f, h), a, his);
                y += h + 8f;
            }
            GUI.EndScrollView();
            if (asked.Count == 0) GUI.Label(new Rect(r.x, r.y, r.width, 60f), "Постав на паузу й спитай: «чому він тут не стрельнув?» Питання йде разом із секундою повтору.", his);

            var line = new Rect(r.x, r.yMax - 28f, r.width, 28f);
            var e = Event.current;
            bool sent = false;
            bool enter = Typing && e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
            if (enter)
            {
                if (draft.Trim().Length == 0) GUIUtility.keyboardControl = 0;
                else if (Send(clock)) { sent = true; draft = ""; }
                e.Use();
            }
            else if (Typing && e.type == EventType.MouseDown && !line.Contains(e.mousePosition)) GUIUtility.keyboardControl = 0;
            if (!Typing && e.isKey && (e.keyCode == KeyCode.Tab || e.character == '\t')) e.Use();
            GUI.SetNextControlName(Control);
            draft = GUI.TextField(line, draft, 400, field);
            if (WantFocus && e.type == EventType.Repaint) { GUI.FocusControl(Control); WantFocus = false; }
            Typing = GUI.GetNameOfFocusedControl() == Control && GUIUtility.keyboardControl != 0;
            if (draft.Length == 0 && !Typing)
            {
                bool hasError = error.Length > 0;
                GUI.Label(new Rect(line.x + 2f, line.y, line.width - 4f, line.height),
                    hasError ? error : $"Питання на {Clock(clock)} (Enter)", hasError ? sendError : placeholder);
            }
            return sent;
        }
    }
}
