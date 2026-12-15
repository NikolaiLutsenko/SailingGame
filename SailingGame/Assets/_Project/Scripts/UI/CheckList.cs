using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// What to check in a visual run (MECHANICS.md M11.10): -checklist &lt;file.json&gt; gives a title and items, shown by
    /// <see cref="BattleLogPanel"/> in the log's place, numbered, with a message line (Enter sends) and a button that
    /// closes the game. The result stores marks and messages, and the message log notifies the agent. The agent
    /// appends receipts and replies to &lt;file&gt;.answers.jsonl with the run ID and the 1-based message number.
    /// Without the key there is nothing.
    /// </summary>
    public static class CheckList
    {
        const string MessageControl = "checkMessage";

        [Serializable] class Source { public string title; public string[] items; }
        [Serializable] class Item { public string text; public string state; }   // "unseen", "ok", "replan" (done as agreed, but the plan was wrong), "bad"
        [Serializable] class Result { public string runId, title; public Item[] items; public List<string> messages = new List<string>(); }
        [Serializable] class ChatEvent { public string runId, text; public int n; public bool received; }

        static readonly Dictionary<int, string> answers = new Dictionary<int, string>();
        static readonly HashSet<int> received = new HashSet<int>();
        static Result result;
        static string resultPath, messagesPath, answersPath;
        static string draft = "", saveError = "";
        static long answersSize;
        static float nextPoll;
        static Vector2 scroll;
        static GUIStyle wrap, button, field;

        public static bool Loaded => result != null;
        public static string Title => result?.title ?? "";
        /// <summary>The message line has the keyboard: the game's keys must not act.</summary>
        public static bool Typing { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Load()
        {
            result = null;
            Typing = false;
            scroll = Vector2.zero;
            draft = saveError = "";
            answers.Clear();
            received.Clear();
            answersSize = -1;
            nextPoll = 0f;
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-checklist");
            if (i < 0 || i + 1 >= args.Length) return;
            string path = args[i + 1];
            try
            {
                var source = JsonUtility.FromJson<Source>(File.ReadAllText(path));
                if (source?.items == null || source.items.Length == 0) { Debug.LogWarning($"[CheckList] {path}: no items"); return; }
                result = new Result
                {
                    runId = Guid.NewGuid().ToString("N"),
                    title = source.title ?? "",
                    items = Array.ConvertAll(source.items, t => new Item { text = t, state = "unseen" })
                };
                resultPath = Path.ChangeExtension(path, ".result.json");
                messagesPath = Path.ChangeExtension(path, ".messages.txt");
                answersPath = Path.ChangeExtension(path, ".answers.jsonl");
                File.WriteAllText(messagesPath, "");
                Save();
            }
            catch (Exception e) { Debug.LogWarning($"[CheckList] {path} not read: {e.Message}"); }
        }

        static bool Save()
        {
            // Publish a complete snapshot even when the agent reads it while the user is making changes.
            string staged = resultPath + "." + result.runId + ".tmp";
            try
            {
                File.WriteAllText(staged, JsonUtility.ToJson(result, true));
                if (File.Exists(resultPath)) File.Replace(staged, resultPath, null);
                else File.Move(staged, resultPath);
                saveError = "";
                return true;
            }
            catch (Exception e)
            {
                saveError = "Не вдалося зберегти. Спробуй ще раз.";
                Debug.LogWarning($"[CheckList] {resultPath} not written: {e.Message}");
                return false;
            }
        }

        static bool Send(string message)
        {
            result.messages.Add(message);
            if (!Save())
            {
                result.messages.RemoveAt(result.messages.Count - 1);
                return false;
            }
            string notification = message.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
            try { File.AppendAllText(messagesPath, $"{DateTime.Now:HH:mm:ss} {notification}\n"); }
            catch (Exception e) { Debug.LogWarning($"[CheckList] {messagesPath} not written: {e.Message}"); }
            scroll.y = float.MaxValue;   // the newest message and the line in sight
            return true;
        }

        static void PollAnswers()
        {
            if (Time.unscaledTime < nextPoll) return;
            nextPoll = Time.unscaledTime + 0.5f;
            try
            {
                if (!File.Exists(answersPath)) return;
                using var stream = new FileStream(answersPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long size = stream.Length;
                if (size == answersSize) return;
                using var reader = new StreamReader(stream);
                string content = reader.ReadToEnd();
                // The agent may still be appending the last line.
                int end = content.LastIndexOf('\n');
                if (end < 0) return;
                using var lines = new StringReader(content.Substring(0, end));
                string line;
                while ((line = lines.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var entry = JsonUtility.FromJson<ChatEvent>(line);
                        if (entry == null || entry.runId != result.runId || entry.n <= 0 || entry.n > result.messages.Count)
                            continue;
                        if (entry.received) received.Add(entry.n);
                        if (!string.IsNullOrWhiteSpace(entry.text)) answers[entry.n] = entry.text;
                    }
                    catch (ArgumentException) { }   // A damaged line should not hide the remaining replies.
                }
                answersSize = size;
            }
            catch (IOException) { }   // Retry on the next poll if the agent is writing.
        }

        /// <summary>Gives the keyboard back to the game (the panel closed, or a click outside the field).</summary>
        public static void Unfocus()
        {
            if (!Typing) return;
            GUIUtility.keyboardControl = 0;
            Typing = false;
        }

        static float ButtonWidth(float lh) => lh * 3.8f;
        static float RowHeight(Item item, float width, float lh) =>
            Mathf.Max(lh * 1.3f, wrap.CalcHeight(new GUIContent("8. " + item.text), width - ButtonWidth(lh) - 8f)) + 4f;

        static void Styles(int fontSize)
        {
            wrap ??= new GUIStyle(GUI.skin.label) { wordWrap = true, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, 0, 0) };
            button ??= new GUIStyle(GUI.skin.button) { padding = new RectOffset(2, 2, 1, 1) };
            field ??= new GUIStyle(GUI.skin.textArea) { wordWrap = true, alignment = TextAnchor.UpperLeft };
            wrap.fontSize = button.fontSize = field.fontSize = fontSize;
        }

        static float MessageHeight(string message, float width, float lh) =>
            Mathf.Max(lh, wrap.CalcHeight(new GUIContent(message), width));

        static string Answer(int number)
        {
            if (answers.TryGetValue(number, out string text)) return "Агент: " + text;
            return received.Contains(number) ? "Доставлено агенту · очікує відповіді…" : "Очікує доставки…";
        }

        static float InputHeight(float lh) => lh * 3.3f;

        static float FooterHeight(float lh) => lh * 3f + InputHeight(lh) + 14f;

        static float HistoryHeight(float width, float lh)
        {
            float h = 0f;
            foreach (var item in result.items) h += RowHeight(item, width, lh);
            for (int i = 0; i < result.messages.Count; i++)
            {
                h += MessageHeight("› " + result.messages[i], width - 4f, lh);
                h += MessageHeight(Answer(i + 1), width - 12f, lh) + 4f;
            }
            return h;
        }

        /// <summary>The height the list, conversation, input and close button take at this width.</summary>
        public static float Height(float width, float lh, int fontSize)
        {
            PollAnswers();
            Styles(fontSize);
            return HistoryHeight(width, lh) + FooterHeight(lh);
        }

        public static void Draw(Rect view, float lh, int fontSize, float a)
        {
            Styles(fontSize);
            float inner = view.width - 18f;
            var history = new Rect(view.x, view.y, view.width, Mathf.Max(0f, view.height - FooterHeight(lh)));
            scroll = GUI.BeginScrollView(history, scroll, new Rect(0f, 0f, inner, HistoryHeight(inner, lh)));
            Color keep = GUI.color;
            float y = 0f, bw = ButtonWidth(lh);
            for (int i = 0; i < result.items.Length; i++)
            {
                var item = result.items[i];
                float rh = RowHeight(item, inner, lh);
                GUI.color = item.state == "ok" ? new Color(0.55f, 1f, 0.55f, a) : item.state == "replan" ? new Color(1f, 0.85f, 0.35f, a)
                          : item.state == "bad" ? new Color(1f, 0.5f, 0.45f, a) : new Color(1f, 1f, 1f, a);
                string mark = item.state == "ok" ? "ОК" : item.state == "replan" ? "МІНЯЄМО" : item.state == "bad" ? "НЕ ТАК" : "—";
                if (GUI.Button(new Rect(4f, y + (rh - lh * 1.2f) * 0.5f, bw, lh * 1.2f), mark, button))
                {
                    string previous = item.state;
                    item.state = item.state == "unseen" ? "ok" : item.state == "ok" ? "replan" : item.state == "replan" ? "bad" : "unseen";
                    if (!Save()) item.state = previous;
                }
                GUI.Label(new Rect(bw + 12f, y, inner - bw - 12f, rh), $"{i + 1}. {item.text}", wrap);
                y += rh;
            }
            for (int i = 0; i < result.messages.Count; i++)
            {
                string message = "› " + result.messages[i];
                float mh = MessageHeight(message, inner - 4f, lh);
                GUI.color = new Color(0.8f, 0.9f, 1f, a);
                GUI.Label(new Rect(4f, y, inner - 4f, mh), message, wrap);
                y += mh;
                string reply = Answer(i + 1);
                float ah = MessageHeight(reply, inner - 12f, lh);
                GUI.color = new Color(0.95f, 0.91f, 0.8f, answers.ContainsKey(i + 1) ? a : a * 0.6f);
                GUI.Label(new Rect(12f, y, inner - 12f, ah), reply, wrap);
                y += ah + 4f;
            }
            GUI.EndScrollView();

            float footerX = view.x + 4f;
            GUI.color = new Color(1f, 1f, 1f, a * 0.6f);
            GUI.Label(new Rect(footerX, history.yMax + 2f, inner - 4f, lh), saveError.Length > 0 ? saveError : "Enter — надіслати · Shift+Enter — новий рядок", wrap);
            var input = new Rect(footerX, history.yMax + lh + 4f, inner - 4f, InputHeight(lh));
            GUI.color = new Color(1f, 1f, 1f, a);
            // Enter sends and keeps the line; Enter on an empty line or a click past it gives the keys back (Esc is the menu's)
            var e = Event.current;
            bool down = Typing && e.type == EventType.KeyDown;
            bool enter = down && !e.shift && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
            if (enter && draft.Trim().Length > 0) { if (Send(draft.Trim())) draft = ""; e.Use(); }
            else if (enter) { Unfocus(); e.Use(); }
            else if (e.type == EventType.MouseDown && !input.Contains(e.mousePosition)) Unfocus();
            // Tab is the game's (the focus on a ship): IMGUI would move the keys into the line with it (user 2026-12-14)
            if (!Typing && e.isKey && (e.keyCode == KeyCode.Tab || e.character == '\t')) e.Use();
            GUI.SetNextControlName(MessageControl);
            draft = GUI.TextArea(input, draft, 300, field);
            Typing = GUI.GetNameOfFocusedControl() == MessageControl && GUIUtility.keyboardControl != 0;
            if (GUI.Button(new Rect(footerX, input.yMax + 6f, lh * 6f, lh * 1.3f), "Закрити гру", button)) Application.Quit();
            GUI.color = keep;
        }
    }
}
