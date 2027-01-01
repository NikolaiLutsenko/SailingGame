using System;
using System.Collections.Generic;
using System.IO;
using SailingGame.AI;
using SailingGame.Ship;
using SailingGame.UI.Toolkit;
using UnityEngine.Rendering.Universal;
using SailingGame.Weather;
using UnityEngine;
using GalleryTuning = SailingGame.UI.Toolkit.UiKitGallery.Tuning;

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
        const int MessageLimit = 1500;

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
            public List<Shot> shots = new List<Shot>();
        }
        /// <summary>The picture of message n: its file beside the result, the camera (fov 0: none), the part of the frame it shows.</summary>
        [Serializable] class Shot
        {
            public int n;
            public string file;
            public Vector3 position, rotation;
            public float fov;
            public int x, y, width, height, frameWidth, frameHeight;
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
            new Binding("shadow.global", "Глобальна тінь", "choice", 1024, 4096,
                () => Pipeline != null ? Pipeline.mainLightShadowmapResolution : (float?)null,
                v => Pipeline.mainLightShadowmapResolution = (int)v, 4096, 2048, 1024)
        };

        static readonly Binding[] bindings = new List<Binding>(shadowBindings)
        {
            new Binding("ui.glassBlur", "Радіус розмиття скла, пкс", "slider", 0f, UiKitGlassBackdrop.MaxRadius,
                () => UiKitGalleryBackdrop.Active?.BlurRadius ?? UiKitGlassBackdrop.Active?.VisibleRadius,
                v =>
                {
                    if (UiKitGalleryBackdrop.Active != null) UiKitGalleryBackdrop.Active.BlurRadius = v;
                    else if (UiKitGlassBackdrop.Active != null) UiKitGlassBackdrop.Active.Radius = v;
                }),
            GalleryControl("ui.panelBrightness", "Яскравість панелей ×", GalleryTuning.PanelBrightness, 0.5f, 3f),
            GalleryControl("ui.panelOpacity", "Непрозорість панелей", GalleryTuning.PanelOpacity, 0.25f, 1f),
            GalleryControl("ui.buttonBrightness", "Яскравість кнопок ×", GalleryTuning.ButtonBrightness, 0.5f, 3f),
            GalleryControl("ui.buttonOpacity", "Непрозорість кнопок", GalleryTuning.ButtonOpacity, 0.25f, 1f),
            GalleryControl("ui.edgeStrength", "Вираженість тиснення ×", GalleryTuning.EdgeStrength, 0f, 2f),
            GalleryControl("ui.edgeOpacity", "Непрозорість тиснення", GalleryTuning.EdgeOpacity, 0f, 1f),
            GalleryControl("ui.iconFrames", "Рамки плиток іконок", GalleryTuning.IconFrames, 0f, 1f, "toggle"),
            new Binding("clouds.lifeSpeed", "Швидкість розвитку хмар ×", "slider", 0f, 40f,
                () => WeatherClouds.Instance != null ? WeatherClouds.Instance.lifeSpeed : (float?)null,
                v => WeatherClouds.Instance.lifeSpeed = v),
            new Binding("clouds.show", "Показувати хмари", "toggle", 0f, 1f,
                () => WeatherClouds.Instance != null ? (WeatherClouds.Instance.show ? 1f : 0f) : (float?)null,
                v => WeatherClouds.Instance.show = v > 0.5f),
            new Binding("ground.baked", "Земля: запечена", "toggle", 0f, 1f, () => World.GroundBake.On ? 1f : 0f, v => World.GroundBake.On = v > 0.5f),
            new Binding("sea.nearIslandMirrorModels", "Ближні відбиття островів: перевернуті моделі", "toggle", 0f, 1f,
                () => Ocean.SeaMirrorTuning.NearIslandModels ? 1f : 0f, v => Ocean.SeaMirrorTuning.SetNearIslandModels(v > 0.5f)),
            new Binding("ground.pace", "Запікання за кадр, квадратів", "slider", 2f, 48f, () => World.GroundBake.PerFrame, v => World.GroundBake.PerFrame = Mathf.RoundToInt(v)),
            new Binding("ground.live", "Показати каскади кольорами (червоне — стіні бракує квадрата)", "toggle", 0f, 1f, () => World.GroundBake.ShowLive ? 1f : 0f, v => World.GroundBake.ShowLive = v > 0.5f),
            new Binding("ground.seabed", "Дно під водою: спрощене", "toggle", 0f, 1f, () => World.GroundBake.SeabedEasy > 0 ? 1f : 0f, v => World.GroundBake.SeabedEasy = v > 0.5f ? 7 : 0),
            new Binding("ground.shade", "Тіні гір: пласкі", "toggle", 0f, 1f, () => World.LandShade.On ? 1f : 0f, v => World.LandShade.On = v > 0.5f),
            new Binding("ground.shadeDepth", "Тінь гори: сила (0,9 — було)", "slider", 0.8f, 1f, () => World.LandShade.Depth, v => World.LandShade.Depth = v),
            new Binding("ground.skyHidden", "Тінь гори: сонячний бік неба закрито", "slider", 0f, 1f, () => World.LandShade.SkyHidden, v => World.LandShade.SkyHidden = v),
            new Binding("ground.skySide", "Тінь гори: яка частина неба закрита", "slider", 0.2f, 0.6f, () => World.LandShade.SkySide, v => World.LandShade.SkySide = v),
            new Binding("ground.mesh", "Похибка сітки островів, % висоти екрана", "slider", 0.2f, 2f,
                () => World.IslandMap.MeshErrorTry > 0f ? World.IslandMap.MeshErrorTry : Core.GameSettings.IslandDetail * 0.1f,
                v => { World.IslandMap.MeshErrorTry = v; World.IslandMap.Instance?.ApplyPixelError(); }),
            new Binding("woods.from", "Ліс: перші дерева з, м", "slider", 3500f, 9000f, () => World.IslandFlora.WoodsFrom, v => World.IslandFlora.WoodsFrom = v),
            new Binding("woods.full", "Ліс: повний до, м", "slider", 1500f, 4500f, () => World.IslandFlora.WoodsFull, v => World.IslandFlora.WoodsFull = v),
            new Binding("stream.edge", "Довантаження: без межі ближче до краю ніж, м", "slider", 0f, 3500f, () => World.IslandMap.NoLimitUnder, v => World.IslandMap.NoLimitUnder = v),
            new Binding("stream.melt", "Точний острів з'являється й зникає за, с", "slider", 0f, 20f, () => World.FarIslands.MeltFor, v => World.FarIslands.MeltFor = v),
            new Binding("ground.distance", "Відстань біля курсора", "toggle", 0f, 1f, () => World.GroundBake.ShowDistance ? 1f : 0f, v => World.GroundBake.ShowDistance = v > 0.5f),
            new Binding("sea.far", "Хвилі далеко від берега ×", "slider", 1f, 2f, () => SailingGame.Ocean.SeaTune.FarLong, v => SailingGame.Ocean.SeaTune.FarLong = v),
            new Binding("sea.lee", "Хвилі за островом ×", "slider", 0f, 1f, () => SailingGame.Ocean.SeaTune.Lee, v => SailingGame.Ocean.SeaTune.Lee = v),
            new Binding("career.day", "Доба в плаванні, хв", "slider", 2f, 120f, () => CareerVoyage.DayLasts / 60f, v => CareerVoyage.DayLasts = v * 60f),
            new Binding("wind.speed", "Швидкість вітру, м/с", "slider", 0f, 25f, ReadWindSpeed, ApplyWindSpeed)
        }.ToArray();

        static Binding GalleryControl(string id, string label, GalleryTuning setting, float min, float max, string kind = "slider")
        {
            return new Binding(id, label, kind, min, max, () => UiKitGallery.ReadTuning(setting), value => UiKitGallery.SetTuning(setting, value));
        }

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
        static Vector2 scroll, inputScroll;
        static int caret = -1;
        static Snapshot attached;   // waits over the message line until it is sent
        static bool wantFocus;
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
            Attach(null);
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

        // Off the main thread, one after another: the disk was busy for 5 s and the game stood still on Enter (the user, 2026-12-30)
        static System.Threading.Tasks.Task writes = System.Threading.Tasks.Task.CompletedTask;
        static bool ends;
        static void Later(Action write)
        {
            if (!ends) { ends = true; Application.quitting += () => writes.Wait(10000); }
            writes = writes.ContinueWith(_ => write(), System.Threading.Tasks.TaskScheduler.Default);
        }

        static bool Save()
        {
            // Publish a complete snapshot even when the agent reads it while the user is making changes.
            string staged = resultPath + "." + result.runId + ".tmp", to = resultPath, text = JsonUtility.ToJson(result, true);
            Later(() =>
            {
                try
                {
                    File.WriteAllText(staged, text);
                    if (File.Exists(to)) File.Replace(staged, to, null);
                    else File.Move(staged, to);
                    saveError = "";
                }
                catch (Exception e)
                {
                    saveError = "Не вдалося зберегти. Спробуй ще раз.";
                    Debug.LogWarning($"[CheckList] {to} not written: {e.Message}");
                }
            });
            return true;
        }

        static bool Send(string message)
        {
            int n = result.messages.Count + 1;
            if (attached != null && !SaveShot(n)) return false;
            result.messages.Add(message);
            if (!Save())
            {
                result.shots.RemoveAll(s => s.n == n);
                result.messages.RemoveAt(result.messages.Count - 1);
                return false;
            }
            string notification = MessageText(n - 1).Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
            string line = $"{DateTime.Now:HH:mm:ss} {notification}\n", log = messagesPath;
            Later(() =>
            {
                try { File.AppendAllText(log, line); }
                catch (Exception e) { Debug.LogWarning($"[CheckList] {log} not written: {e.Message}"); }
            });
            Attach(null);
            scroll.y = float.MaxValue;   // the newest message and the line in sight
            return true;
        }

        // The picture is on the disk before the result names it: the agent may read it at once
        static bool SaveShot(int n)
        {
            string path = Path.ChangeExtension(resultPath, null);   // <file>.result
            path = Path.ChangeExtension(path, $".shot{n}.png");
            var png = attached.image.EncodeToPNG();
            Later(() =>
            {
                try { File.WriteAllBytes(path, png); }
                catch (Exception e) { Debug.LogWarning($"[CheckList] {path} not written: {e.Message}"); }
            });
            result.shots.Add(new Shot
            {
                n = n, file = Path.GetFileName(path),
                position = attached.position, rotation = attached.rotation, fov = attached.fov,
                x = attached.crop.x, y = attached.crop.y, width = attached.crop.width, height = attached.crop.height,
                frameWidth = attached.frame.x, frameHeight = attached.frame.y
            });
            return true;
        }

        static void Attach(Snapshot shot)
        {
            if (attached != null) UnityEngine.Object.Destroy(attached.image);
            attached = shot;
            wantFocus = shot != null;
        }

        static string MessageText(int index)
        {
            string message = result.messages[index];
            if (!result.shots.Exists(s => s.n == index + 1)) return message;
            return message.Length > 0 ? message + " [знімок]" : "[знімок]";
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
            if (wrap == null)
            {
                wrap = UiKitGui.Label(UiTextRole.Caption, TextAnchor.MiddleLeft, wrap: true);
                wrap.padding = new RectOffset();
                button = UiKitGui.Button(compact: true);
                field = UiKitGui.TextField(TextAnchor.UpperLeft, compact: true);
                field.wordWrap = true;
            }
            wrap.fontSize = button.fontSize = field.fontSize = fontSize;
        }

        static float MessageHeight(string message, float width, float lh) =>
            Mathf.Max(lh, wrap.CalcHeight(new GUIContent(message), width));

        static string Answer(int number)
        {
            if (answers.TryGetValue(number, out string text)) return "Агент: " + text;
            return received.Contains(number) ? "Доставлено агенту · очікує відповіді…" : "Очікує доставки…";
        }

        // Grows with the text, then scrolls inside
        static float InputHeight(float width, float lh) =>
            Mathf.Clamp(TextHeight(width - 4f), lh * 3.3f, lh * 8f);

        // With a mark at the end: a line just begun with Shift+Enter counts too
        static float TextHeight(float width) => field.CalcHeight(new GUIContent(draft + "|"), width);

        /// <summary>The message line. IMGUI's own scroll does not always follow the caret (user 2026-12-22, #298): the text
        /// stands at its full height in a scroll view that is moved to the caret whenever it moves.</summary>
        static void DrawInput(Rect input)
        {
            const float Bar = 16f;
            float full = TextHeight(input.width);
            bool scrolls = full > input.height + 0.5f;
            float w = input.width;
            if (scrolls) { w -= Bar; full = TextHeight(w); }
            var area = new Rect(0f, 0f, w, Mathf.Max(full, input.height));
            inputScroll = UiKitGui.BeginVerticalScrollView(input, inputScroll, area);
            GUI.SetNextControlName(MessageControl);
            draft = GUI.TextArea(area, draft, MessageLimit, field);
            if (wantFocus && Event.current.type == EventType.Repaint) { GUI.FocusControl(MessageControl); wantFocus = false; }
            Typing = GUI.GetNameOfFocusedControl() == MessageControl && GUIUtility.keyboardControl != 0;
            GUI.EndScrollView();
            if (!scrolls) { inputScroll = Vector2.zero; caret = -1; return; }
            if (!Typing || Event.current.type != EventType.Repaint) return;
            var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
            if (editor.cursorIndex == caret) return;   // still: the wheel may look elsewhere
            caret = editor.cursorIndex;
            float top = field.GetCursorPixelPosition(area, new GUIContent(draft), Mathf.Min(caret, draft.Length)).y;
            float line = field.lineHeight + field.padding.bottom;
            inputScroll.y = Mathf.Clamp(inputScroll.y, top + line - input.height, Mathf.Max(0f, top - field.padding.top));
        }

        static float ShotHeight(float lh) => attached != null ? lh * 4f + 4f : 0f;

        static float FooterHeight(float width, float lh) => lh * 3f + ShotHeight(lh) + InputHeight(width, lh) + 14f + RecordHeight(lh);

        static float RecordHeight(float lh) => World.BlinkCapture.On ? lh * 1.3f + 6f : 0f;

        static float HistoryHeight(float width, float lh)
        {
            float h = 0f;
            foreach (var item in result.items) h += RowHeight(item, width, lh) + item.controls.Count * (lh * 2f + 4f);
            for (int i = 0; i < result.messages.Count; i++)
            {
                h += MessageHeight("› " + MessageText(i), width - 4f, lh);
                h += MessageHeight(Answer(i + 1), width - 12f, lh) + 4f;
            }
            return h;
        }

        /// <summary>The height the list, conversation, input and close button take at this width.</summary>
        public static float Height(float width, float lh, int fontSize)
        {
            Poll();
            Styles(fontSize);
            return HistoryHeight(width, lh) + FooterHeight(width, lh);
        }

        public static void Draw(Rect view, float lh, int fontSize, SnapshotEditor snapshots)
        {
            Styles(fontSize);
            float inner = view.width - 18f;
            var history = new Rect(view.x, view.y, view.width, Mathf.Max(0f, view.height - FooterHeight(inner, lh)));
            scroll = UiKitGui.BeginVerticalScrollView(history, scroll, new Rect(0f, 0f, inner, HistoryHeight(inner, lh)));
            Color keep = GUI.color;
            float y = 0f, bw = ButtonWidth(lh);
            for (int i = 0; i < result.items.Length; i++)
            {
                var item = result.items[i];
                float rh = RowHeight(item, inner, lh);
                Color state = item.state == "ok" ? UiTheme.Success : item.state == "replan" ? UiTheme.Warning
                    : item.state == "bad" ? UiTheme.Danger : Color.white;
                GUI.color = state;
                string mark = item.state == "ok" ? "ОК" : item.state == "replan" ? "МІНЯЄМО" : item.state == "bad" ? "НЕ ТАК" : "—";
                if (GUI.Button(new Rect(4f, y + (rh - lh * 1.2f) * 0.5f, bw, lh * 1.2f), mark, button))
                {
                    string previous = item.state;
                    item.state = item.state == "unseen" ? "ok" : item.state == "ok" ? "replan" : item.state == "replan" ? "bad" : "unseen";
                    if (!Save()) item.state = previous;
                }
                GUI.Label(new Rect(bw + 12f, y, inner - bw - 12f, rh), $"{i + 1}. {item.text}", wrap);
                y += rh;
                GUI.color = Color.white;
                foreach (var control in item.controls)
                {
                    DrawControl(new Rect(bw + 12f, y, inner - bw - 16f, lh), control);
                    y += lh * 2f + 4f;
                }
            }
            for (int i = 0; i < result.messages.Count; i++)
            {
                string message = "› " + MessageText(i);
                float mh = MessageHeight(message, inner - 4f, lh);
                GUI.color = UiTheme.DataPlayer;
                GUI.Label(new Rect(4f, y, inner - 4f, mh), message, wrap);
                y += mh;
                string reply = Answer(i + 1);
                float ah = MessageHeight(reply, inner - 12f, lh);
                GUI.color = answers.ContainsKey(i + 1) ? Color.white : UiTheme.Muted;
                GUI.Label(new Rect(12f, y, inner - 12f, ah), reply, wrap);
                y += ah + 4f;
            }
            GUI.EndScrollView();

            float footerX = view.x + 4f;
            GUI.color = UiTheme.Muted;
            GUI.Label(new Rect(footerX, history.yMax + 2f, inner - 4f, lh), saveError.Length > 0 ? saveError : "Enter — надіслати · Shift+Enter — новий рядок", wrap);
            var input = new Rect(footerX, history.yMax + lh + 4f + ShotHeight(lh), inner - 4f, InputHeight(inner, lh));
            GUI.color = Color.white;
            if (attached != null)
            {
                float th = lh * 4f, tw = Mathf.Min(th * attached.image.width / attached.image.height, inner - 8f - lh * 1.5f);
                var thumb = new Rect(footerX, history.yMax + lh + 4f, tw, th);
                GUI.DrawTexture(thumb, attached.image, ScaleMode.ScaleToFit, false);
                if (GUI.Button(new Rect(thumb.xMax + 4f, thumb.y, lh * 1.3f, lh * 1.3f), "×", button)) Attach(null);
            }
            // Enter sends and keeps the line; Enter on an empty line or a click past it gives the keys back (Esc is the menu's)
            var e = Event.current;
            bool down = Typing && e.type == EventType.KeyDown;
            bool enter = down && !e.shift && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter);
            if (enter && (draft.Trim().Length > 0 || attached != null)) { if (Send(draft.Trim())) draft = ""; e.Use(); }
            else if (enter) { Unfocus(); e.Use(); }
            else if (e.type == EventType.MouseDown && !input.Contains(e.mousePosition)) Unfocus();
            // Tab is the game's (the focus on a ship): IMGUI would move the keys into the line with it (user 2026-12-14)
            if (!Typing && e.isKey && (e.keyCode == KeyCode.Tab || e.character == '\t')) e.Use();
            DrawInput(input);
            float buttons = input.yMax + 6f;
            if (World.BlinkCapture.On)
            {
                bool runs = World.BlinkCapture.Recording;
                if (GUI.Button(new Rect(footerX, buttons, input.width, lh * 1.3f), runs ? "● Щось сталось — зберегти останню хвилину" : "Хвилину збережено · писати далі", button))
                {
                    if (!runs) World.BlinkCapture.Resume();
                    else Send($"[Запис] Щось сталось, останню хвилину збережено: {Path.GetFileName(World.BlinkCapture.Stop())}");
                }
                buttons += RecordHeight(lh);
            }
            if (GUI.Button(new Rect(footerX, buttons, lh * 6f, lh * 1.3f), "Закрити гру", button)) Application.Quit();
            if (GUI.Button(new Rect(input.xMax - lh * 6f, buttons, lh * 6f, lh * 1.3f), "Знімок", button)) snapshots.Take(Attach);
            GUI.color = keep;
        }

        static float DrawChoices(Rect row, Binding binding, float value, GUIStyle style, bool pad)
        {
            float step = row.width / binding.Choices.Length;
            row.width = step - 2f;
            foreach (int option in binding.Choices)
            {
                string label = option == 0 ? "Auto" : option.ToString();
                if (UiKitGui.MenuButton(row, label, style, selected: value == option, pad: pad)) value = option;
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
                    : UiKitGui.Checkbox(row, current > 0, current > 0 ? "Увімкнено" : "Вимкнено") ? 1 : 0;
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
                next = UiKitGui.Checkbox(row, value > 0.5f, value > 0.5f ? "Увімкнено" : "Вимкнено", pad: false) ? 1f : 0f;
            else
            {
                const float valueWidth = 44f, nudge = 24f;
                // #333: a hundredth for the narrow ranges (colours, shares), a tenth for the rest; − / + move by one step
                float min = binding.Info.min, max = binding.Info.max, steps = max - min <= 4f ? 100f : 10f;
                GUI.Label(new Rect(row.xMax - valueWidth, row.y, valueWidth, row.height), value.ToString(steps > 10f ? "0.00" : "0.0"), wrap);
                row.width -= valueWidth + 6f;
                int by = 0;
                if (GUI.Button(new Rect(row.x, row.y, nudge, row.height), "−", button)) by = -1;
                if (GUI.Button(new Rect(row.xMax - nudge, row.y, nudge, row.height), "+", button)) by = 1;
                row.x += nudge + 6f; row.width -= 2f * (nudge + 6f);
                // Quantize only actual edits, so drawing cannot change an existing value.
                next = UiKitGui.Slider(row, value, min, max, pad: false);
                if (by != 0) next = value + by / steps;
                if (next != value) next = Mathf.Clamp(Mathf.Round(next * steps) / steps, min, max);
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
