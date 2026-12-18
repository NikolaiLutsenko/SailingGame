using System;
using System.Collections.Generic;
using System.IO;
using SailingGame.AI;
using SailingGame.Ship;
using UnityEngine.Rendering.Universal;
using SailingGame.Weather;
using UnityEngine;

namespace SailingGame.UI
{
    /// <summary>
    /// What to check in a visual run (MECHANICS.md M11.10): -checklist &lt;file.json&gt; gives a title and items, shown by
    /// <see cref="CheckListPanel"/> in the lower-right corner, numbered, with a message line (Enter sends) and a button that
    /// closes the game. The result stores marks and messages, and the message log notifies the agent. The agent
    /// appends receipts and replies to &lt;file&gt;.answers.jsonl with the run ID and the 1-based message number.
    /// Without the key there is nothing.
    /// </summary>
    public static class CheckList
    {
        const string MessageControl = "checkMessage";

        [Serializable] class Source { public string title; public string[] items; public ControlRequest[] controls; }
        [Serializable] class Item
        {
            public string text, state;
            public List<ControlValue> controls = new List<ControlValue>();
        }
        [Serializable] class Result
        {
            public string runId, title;
            public Item[] items;
            public ControlInfo[] availableControls;
            public List<string> messages = new List<string>();
        }
        [Serializable] class ChatEvent { public string runId, text; public int n; public bool received; }
        [Serializable] class ControlRequest { public string runId, id; public int item; }
        [Serializable] class ControlValue { public string id, label, kind; public float initial, value; }
        [Serializable] class ControlInfo
        {
            public string id, label, kind;
            public float min, max;
        }

        sealed class Binding
        {
            public readonly ControlInfo Info;
            public readonly int[] Choices;
            public readonly Func<float?> Read;
            public readonly Action<float> Apply;

            public Binding(string id, string label, string kind, float min, float max, Func<float?> read, Action<float> apply, params int[] choices)
            {
                Info = new ControlInfo { id = id, label = label, kind = kind, min = min, max = max };
                Choices = choices;
                Read = read;
                Apply = apply;
            }
        }

        static UniversalRenderPipelineAsset Pipeline =>
            UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;

        static readonly Binding[] shadowBindings =
        {
            new Binding("shadow.local", "Локальні тіні вітрил", "choice", 0, 2048,
                () => LocalSailShadow.FixedResolution, v => LocalSailShadow.SetResolution((int)v),
                0, 2048, 1024, 512, 256, 128),
            new Binding("shadow.global", "Глобальна тінь", "choice", 1024, 4096,
                () => Pipeline != null ? Pipeline.mainLightShadowmapResolution : (float?)null,
                v => Pipeline.mainLightShadowmapResolution = (int)v, 4096, 2048, 1024),
            new Binding("shadow.everyFrame", "Оновлювати локальні тіні щокадру", "toggle", 0, 1,
                () => LocalSailShadow.EveryFrame ? 1 : 0, v => LocalSailShadow.EveryFrame = v > 0),
            new Binding("shadow.info", "Відстань і тіні над кораблями", "toggle", 0, 1,
                () => LocalSailShadow.ShowInfo ? 1 : 0, v => LocalSailShadow.ShowInfo = v > 0)
        };

        static readonly Binding[] bindings = new List<Binding>(shadowBindings)
        {
            new Binding("clouds.lifeSpeed", "Швидкість розвитку хмар ×", "slider", 0f, 40f,
                () => WeatherClouds.Instance != null ? WeatherClouds.Instance.lifeSpeed : (float?)null,
                v => WeatherClouds.Instance.lifeSpeed = v),
            new Binding("clouds.show", "Показувати хмари", "toggle", 0f, 1f,
                () => WeatherClouds.Instance != null ? (WeatherClouds.Instance.show ? 1f : 0f) : (float?)null,
                v => WeatherClouds.Instance.show = v > 0.5f),
            new Binding("wind.speed", "Швидкість вітру, м/с", "slider", 0f, 25f, ReadWindSpeed, ApplyWindSpeed)
        }.ToArray();

        static float? ReadWindSpeed()
        {
            var weather = WeatherSystem.Instance;
            return weather != null && weather.Selection.state != null ? weather.Snapshot.windSpeed : (float?)null;
        }

        static void ApplyWindSpeed(float speed)
        {
            var weather = WeatherSystem.Instance;
            var wind = weather.Snapshot;
            wind.windSpeed = speed;
            weather.TuneWind(wind);
            BattleRecorder.Instance?.WeatherEdited();
        }

        static readonly Dictionary<int, string> answers = new Dictionary<int, string>();
        static readonly HashSet<int> received = new HashSet<int>();
        static readonly List<ControlRequest> pendingControls = new List<ControlRequest>();
        static readonly HashSet<string> attachedControls = new HashSet<string>();
        static Result result;
        static string resultPath, messagesPath, answersPath, controlsPath;
        static string draft = "", saveError = "";
        static long answersSize, controlsSize;
        static float nextPoll;
        static Vector2 scroll;
        static GUIStyle wrap, button, field, toggle;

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
            answersSize = controlsSize = -1;
            pendingControls.Clear();
            attachedControls.Clear();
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
                    items = Array.ConvertAll(source.items, t => new Item { text = t, state = "unseen" }),
                    availableControls = Array.ConvertAll(bindings, b => b.Info)
                };
                resultPath = Path.ChangeExtension(path, ".result.json");
                messagesPath = Path.ChangeExtension(path, ".messages.txt");
                answersPath = Path.ChangeExtension(path, ".answers.jsonl");
                controlsPath = Path.ChangeExtension(path, ".controls.jsonl");
                if (source.controls != null)
                    foreach (var request in source.controls) QueueControl(request);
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

        static void QueueControl(ControlRequest request)
        {
            if (request == null || request.item < 1 || request.item > result.items.Length || string.IsNullOrEmpty(request.id))
                return;
            if (Array.Find(bindings, b => b.Info.id == request.id) != null && attachedControls.Add(request.id))
                pendingControls.Add(request);
        }

        static void AttachControls()
        {
            for (int i = 0; i < pendingControls.Count;)
            {
                var request = pendingControls[i];
                var binding = Array.Find(bindings, b => b.Info.id == request.id);
                float? initial = binding.Read();
                if (!initial.HasValue) { i++; continue; }
                var info = binding.Info;
                var controls = result.items[request.item - 1].controls;
                controls.Add(new ControlValue { id = info.id, label = info.label, kind = info.kind, initial = initial.Value, value = initial.Value });
                if (!Save()) { controls.RemoveAt(controls.Count - 1); return; }
                pendingControls.RemoveAt(i);
            }
        }

        static void Poll()
        {
            if (Time.unscaledTime < nextPoll) return;
            nextPoll = Time.unscaledTime + 0.5f;
            ReadEvents(answersPath, ref answersSize, ReadAnswer);
            if (GUIUtility.hotControl != 0) return; // keep IMGUI control IDs stable while dragging
            ReadEvents(controlsPath, ref controlsSize, line =>
            {
                var request = JsonUtility.FromJson<ControlRequest>(line);
                if (request?.runId == result.runId) QueueControl(request);
            });
            AttachControls();
        }

        static void ReadAnswer(string line)
        {
            var entry = JsonUtility.FromJson<ChatEvent>(line);
            if (entry == null || entry.runId != result.runId || entry.n <= 0 || entry.n > result.messages.Count) return;
            if (entry.received) received.Add(entry.n);
            if (!string.IsNullOrWhiteSpace(entry.text)) answers[entry.n] = entry.text;
        }

        static void ReadEvents(string path, ref long seenSize, Action<string> read)
        {
            try
            {
                if (!File.Exists(path)) return;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                long size = stream.Length;
                if (size == seenSize) return;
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
                    try { read(line); }
                    catch (ArgumentException) { }   // A damaged line should not hide later events.
                }
                seenSize = size;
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
            toggle ??= new GUIStyle(GUI.skin.toggle);
            wrap.fontSize = button.fontSize = field.fontSize = toggle.fontSize = fontSize;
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
            foreach (var item in result.items) h += RowHeight(item, width, lh) + item.controls.Count * (lh * 2f + 4f);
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
            Poll();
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
                GUI.color = new Color(1f, 1f, 1f, a);
                foreach (var control in item.controls)
                {
                    DrawControl(new Rect(bw + 12f, y, inner - bw - 16f, lh), control);
                    y += lh * 2f + 4f;
                }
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

        static float DrawChoices(Rect row, Binding binding, float value, GUIStyle style, bool pad)
        {
            float step = row.width / binding.Choices.Length;
            row.width = step - 2f;
            foreach (int option in binding.Choices)
            {
                string label = option == 0 ? "Auto" : option.ToString();
                var color = GUI.backgroundColor;
                if (value == option) GUI.backgroundColor = Color.cyan;
                bool clicked = pad ? PadNav.Button(row, label, style) : GUI.Button(row, label, style);
                GUI.backgroundColor = color;
                if (clicked) value = option;
                row.x += step;
            }
            return value;
        }

        internal static float DrawShadows(float x, float y, float width, float height, GUIStyle text, GUIStyle style)
        {
            foreach (var binding in shadowBindings)
            {
                float? current = binding.Read();
                if (!current.HasValue) continue;
                GUI.Label(new Rect(x, y, width, height), binding.Info.label, text);
                var row = new Rect(x, y + height, width, height);
                float next = binding.Choices.Length > 0
                    ? DrawChoices(row, binding, current.Value, style, true)
                    : PadNav.Toggle(row, current > 0, current > 0 ? "Увімкнено" : "Вимкнено", GUI.skin.toggle) ? 1 : 0;
                if (next != current)
                {
                    binding.Apply(next);
                    if (Loaded)
                        foreach (var item in result.items)
                            foreach (var control in item.controls)
                                if (control.id == binding.Info.id) { control.value = next; Save(); }
                }
                y += height * 2.5f;
            }
            return y;
        }

        static void DrawControl(Rect row, ControlValue control)
        {
            var binding = Array.Find(bindings, b => b.Info.id == control.id);
            float? current = binding.Read();
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && current.HasValue;
            float value = current ?? control.value;
            bool isToggle = control.kind == "toggle";
            GUI.Label(row, control.label, wrap);
            row.y += row.height;
            float next;
            if (binding.Choices.Length > 0)
                next = DrawChoices(row, binding, value, button, false);
            else if (isToggle)
                next = GUI.Toggle(row, value > 0.5f, value > 0.5f ? "Увімкнено" : "Вимкнено", toggle) ? 1f : 0f;
            else
            {
                const float valueWidth = 44f;
                GUI.Label(new Rect(row.xMax - valueWidth, row.y, valueWidth, row.height), value.ToString("0.0"), wrap);
                row.width -= valueWidth + 6f;
                // Quantize only actual edits, so drawing cannot change an existing value.
                next = GUI.HorizontalSlider(row, value, binding.Info.min, binding.Info.max);
                if (next != value) next = Mathf.Round(next * 10f) / 10f;
            }
            GUI.enabled = enabled;
            if (!current.HasValue || next == value) return;
            float previous = control.value;
            control.value = next;
            if (Save()) binding.Apply(next);
            else control.value = previous;
        }

    }
}
