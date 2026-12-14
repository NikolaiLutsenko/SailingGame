using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// What to check in a visual run (MECHANICS.md M11.10): -checklist &lt;file.json&gt; gives a title and items, shown by
    /// <see cref="BattleLogPanel"/> in the log's place, numbered, with a message line (Enter sends) and a button that
    /// closes the game. Every mark and message goes at once to &lt;file&gt;.result.json, so they are there however the
    /// game ends; each message is also a line of &lt;file&gt;.messages.txt, which the agent follows while the game runs.
    /// Without the key there is nothing.
    /// </summary>
    public static class CheckList
    {
        const string MessageControl = "checkMessage";

        [Serializable] class Source { public string title; public string[] items; }
        [Serializable] class Item { public string text; public string state; }   // "unseen", "ok", "replan" (done as agreed, but the plan was wrong), "bad"
        [Serializable] class Result { public string title; public Item[] items; public List<string> messages = new List<string>(); }

        static Result result;
        static string resultPath, messagesPath;
        static string draft = "";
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
            draft = "";
            var args = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(args, "-checklist");
            if (i < 0 || i + 1 >= args.Length) return;
            string path = args[i + 1];
            try
            {
                var source = JsonUtility.FromJson<Source>(File.ReadAllText(path));
                if (source?.items == null || source.items.Length == 0) { Debug.LogWarning($"[CheckList] {path}: no items"); return; }
                result = new Result { title = source.title ?? "", items = Array.ConvertAll(source.items, t => new Item { text = t, state = "unseen" }) };
                resultPath = Path.ChangeExtension(path, ".result.json");
                messagesPath = Path.ChangeExtension(path, ".messages.txt");
                File.WriteAllText(messagesPath, "");
                Save();
            }
            catch (Exception e) { Debug.LogWarning($"[CheckList] {path} not read: {e.Message}"); }
        }

        static void Save()
        {
            try { File.WriteAllText(resultPath, JsonUtility.ToJson(result, true)); }
            catch (Exception e) { Debug.LogWarning($"[CheckList] {resultPath} not written: {e.Message}"); }
        }

        static void Send(string message)
        {
            result.messages.Add(message);
            Save();
            try { File.AppendAllText(messagesPath, $"{DateTime.Now:HH:mm:ss} {message}\n"); }
            catch (Exception e) { Debug.LogWarning($"[CheckList] {messagesPath} not written: {e.Message}"); }
            scroll.y = float.MaxValue;   // the newest message and the line in sight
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
            field ??= new GUIStyle(GUI.skin.textField);
            wrap.fontSize = button.fontSize = field.fontSize = fontSize;
        }

        static float MessageHeight(string message, float width, float lh) =>
            Mathf.Max(lh, wrap.CalcHeight(new GUIContent("› " + message), width - 4f));

        /// <summary>The height the list, the messages, the line and the button take at this width.</summary>
        public static float Height(float width, float lh, int fontSize)
        {
            Styles(fontSize);
            float h = 0f;
            foreach (var item in result.items) h += RowHeight(item, width, lh);
            foreach (var m in result.messages) h += MessageHeight(m, width, lh);
            return h + lh * 4.4f + 14f;
        }

        public static void Draw(Rect view, float lh, int fontSize, float a)
        {
            Styles(fontSize);
            float inner = view.width - 18f;
            scroll = GUI.BeginScrollView(view, scroll, new Rect(0f, 0f, inner, Height(inner, lh, fontSize)));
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
                    item.state = item.state == "unseen" ? "ok" : item.state == "ok" ? "replan" : item.state == "replan" ? "bad" : "unseen";
                    Save();
                }
                GUI.Label(new Rect(bw + 12f, y, inner - bw - 12f, rh), $"{i + 1}. {item.text}", wrap);
                y += rh;
            }
            GUI.color = new Color(0.8f, 0.9f, 1f, a);
            foreach (var m in result.messages)
            {
                float mh = MessageHeight(m, inner, lh);
                GUI.Label(new Rect(4f, y, inner - 4f, mh), "› " + m, wrap);
                y += mh;
            }
            GUI.color = new Color(1f, 1f, 1f, a * 0.6f);
            GUI.Label(new Rect(4f, y + 2f, inner - 4f, lh), "Повідомлення (Enter — надіслати):", wrap);
            var line = new Rect(4f, y + lh + 4f, inner - 4f, lh * 1.4f);
            GUI.color = new Color(1f, 1f, 1f, a);
            // Enter sends and keeps the line; Enter on an empty line or a click past it gives the keys back (Esc is the menu's)
            var e = Event.current;
            bool down = Typing && e.type == EventType.KeyDown;
            bool enter = down && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
            if (enter && draft.Trim().Length > 0) { Send(draft.Trim()); draft = ""; e.Use(); }
            else if (enter) { Unfocus(); e.Use(); }
            else if (e.type == EventType.MouseDown && !line.Contains(e.mousePosition)) Unfocus();
            // Tab is the game's (the focus on a ship): IMGUI would move the keys into the line with it (user 2026-12-14)
            if (!Typing && e.isKey && (e.keyCode == KeyCode.Tab || e.character == '\t')) e.Use();
            GUI.SetNextControlName(MessageControl);
            draft = GUI.TextField(line, draft, 300, field);
            Typing = GUI.GetNameOfFocusedControl() == MessageControl && GUIUtility.keyboardControl != 0;
            if (GUI.Button(new Rect(4f, line.yMax + 6f, lh * 6f, lh * 1.3f), "Закрити гру", button)) Application.Quit();
            GUI.color = keep;
            GUI.EndScrollView();
        }
    }
}
