using System.Collections;
using System.Collections.Generic;
using System.IO;
using SailingGame.AI;
using SailingGame.CameraControl;
using SailingGame.Combat;
using SailingGame.Core;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.UI.Toolkit;
using SailingGame.World;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.UI
{
    /// <summary>
    /// The replay of a battle (MECHANICS.md M11.11): the recorded poses are put on the same ships on the same map, forward or
    /// back at any speed, with each side's sector, reach and load over the water, why the bot does not fire, a timeline and
    /// a chat with Claude (<see cref="ReplayChat"/>). Nothing is simulated again: the ships' own brains, helms and
    /// guns are off meanwhile. The replay stays under the new battle window; the next battle ends it.
    /// This file: the list, loading, playing, the keys. The drawing: ReplayPlayer.Draw.cs.
    /// </summary>
    [DefaultExecutionOrder(-60)]
    public partial class ReplayPlayer : MonoBehaviour
    {
        static ReplayPlayer instance;

        /// <summary>The list of the recorded battles is open.</summary>
        public static bool ListOpen => instance != null && instance.listOpen;
        /// <summary>A replay is on the screen.</summary>
        public static bool Playing => instance != null && instance.live;
        /// <summary>The chat's line has the keyboard.</summary>
        public static bool Typing => (Playing && instance.chat.Typing) || (instance != null && instance.renaming != null);

        /// <summary>The wheel over the replay's panels is theirs, not the camera's.</summary>
        public static bool Blocks(Vector2 mouseScreen)
        {
            if (!Playing) return false;
            var p = new Vector2(mouseScreen.x, Screen.height - mouseScreen.y);
            foreach (var r in instance.panels) if (r.Contains(p)) return true;
            return false;
        }

        static readonly float[] Speeds = { 0.25f, 0.5f, 1f, 2f, 4f, 8f };
        static readonly object PauseKey = new object(), ListKey = new object();

        class Actor
        {
            public ShipTeam team; public Rigidbody body; public ShipSails sails; public ShipMasts masts; public ShipCannons guns;
            public bool wasKinematic, showedStatus; public RigidbodyInterpolation interpolation; public float length;
            public readonly float[][] reach = new float[3][];   // per shot: each gun's reach as a share of the longest
        }

        readonly ReplayChat chat = new ReplayChat();
        readonly List<Behaviour> off = new List<Behaviour>();
        readonly List<Rect> panels = new List<Rect>();
        ReplayData data;
        Actor[] actors;
        BattleManager battle;
        ShipCamera shipCamera;
        bool live, loading, listOpen, wasInBackground;
        float clock, applied = -1f, repeatAt;
        int speed = 2, direction = 1, watched;
        string message = "";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (instance != null) return;
            foreach (var a in System.Environment.GetCommandLineArgs()) if (a.StartsWith("-arena")) return;
            var go = new GameObject("Replay Player");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<ReplayPlayer>();
        }

        bool quitting;

        static bool ShowsGlass() => ListOpen;

        void OnEnable()
        {
            BattleManager.Began += OnBattle;
            UiKitGlassBackdrop.Register(ShowsGlass);
        }

        void OnApplicationQuit() => quitting = true;

        void OnDisable()
        {
            BattleManager.Began -= OnBattle;
            UiKitGlassBackdrop.Unregister(ShowsGlass);
            CloseList();
            if (!quitting) Leave();   // (the ships are being destroyed: nothing to give back)
        }

        IEnumerator Start()
        {
            // -captureReplay <id, "last", or "now" with -slotFile>: shots of a replay at a few moments, then quit (Claude looks at them)
            var args = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(args, "-captureReplay");
            if (i < 0 || i + 1 >= args.Length) yield break;
            while (WorldSceneLoader.Pending) yield return null;
            yield return args[i + 1] == "now" ? CaptureNow() : Capture(args[i + 1]);
        }

        // ------------------------------------------------------------------ the list

        readonly List<ReplayRecorder.Info> list = new List<ReplayRecorder.Info>();

        public static void OpenList()
        {
            if (instance == null || instance.loading) return;
            instance.ReadList();
            instance.message = "";
            instance.ForgetListAsks();
            instance.listOpen = true;
            GameTime.Hold(ListKey);
        }

        void CloseList()
        {
            listOpen = false;
            ForgetListAsks();
            GameTime.Release(ListKey);
        }

        // ------------------------------------------------------------------ a record's name, deleting (#188)

        /// <summary>The record whose name is being typed, and the one "Delete" was pressed on once (null: none).</summary>
        string renaming, confirmDelete;
        string renameText = "";
        bool confirmAll, focusRename;
        int renameEndedFrame = -10;

        void ForgetListAsks()
        {
            renaming = confirmDelete = null;
            confirmAll = false;
        }

        /// <summary>Not to be deleted now: the battle being written, the replay on the screen.</summary>
        bool Kept(string id) => id == ReplayRecorder.RecordingId || (live && data != null && data.head.id == id);

        void BeginRename(ReplayRecorder.Info r)
        {
            ForgetListAsks();
            renaming = r.id;
            renameText = r.name ?? "";
            focusRename = true;
            message = "";
        }

        void EndRename(bool keep)
        {
            string id = renaming;
            renaming = null;
            renameEndedFrame = Time.frameCount;
            GUIUtility.keyboardControl = 0;
            if (!keep || id == null) return;
            string name = renameText.Trim();
            if (ReplayRecorder.Rename(id, name)) { foreach (var r in list) if (r.id == id) r.name = name; }
            else message = "Назву не вдалося зберегти.";
        }

        bool Delete(string id)
        {
            try
            {
                File.Delete(PathOf(id));
                File.Delete(ReplayRecorder.InfoPath(id));
                return true;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[Replay] {id} not deleted: {e.Message}");
                return false;
            }
        }

        void DeleteOne(string id)
        {
            confirmDelete = null;
            bool done = !Kept(id) && Delete(id);
            ReadList();
            message = done ? "Запис видалено." : "Запис не вдалося видалити.";
            if (done) Debug.Log($"[Replay] {id} deleted by the player");
        }

        void DeleteAll()
        {
            confirmAll = false;
            int done = 0, failed = 0;
            foreach (var r in list)
            {
                if (Kept(r.id)) continue;
                if (Delete(r.id)) done++; else failed++;
            }
            ReadList();
            message = failed == 0 ? $"Видалено записів: {done}." : $"Видалено записів: {done}, не вдалося: {failed}.";
            Debug.Log($"[Replay] {done} records deleted by the player, {failed} failed");
        }

        void ReadList()
        {
            list.Clear();
            if (!Directory.Exists(ReplayRecorder.Dir)) return;
            foreach (var f in Directory.GetFiles(ReplayRecorder.Dir, "replay_*.info.json"))
            {
                try
                {
                    var info = JsonUtility.FromJson<ReplayRecorder.Info>(File.ReadAllText(f));
                    if (info != null && !string.IsNullOrEmpty(info.id) && File.Exists(PathOf(info.id))) list.Add(info);
                }
                catch (System.Exception e) { Debug.LogWarning($"[Replay] {f}: {e.Message}"); }
            }
            list.Sort((a, b) => string.CompareOrdinal(b.id, a.id));   // the id begins with the date
        }

        static string PathOf(string id) => Path.Combine(ReplayRecorder.Dir, $"replay_{id}.jsonl");

        /// <summary>The battle just fought, on its own map, at once.</summary>
        public static void PlayLast()
        {
            if (instance != null && ReplayRecorder.LastId != null) instance.Play(ReplayRecorder.LastId);
        }

        // ------------------------------------------------------------------ loading

        /// <summary>The replay whose ships and map stand in the scene; null — the last real battle's.</summary>
        string worldOf;

        void Play(string id)
        {
            if (loading) return;
            CloseList();
            if (id == ReplayRecorder.LastId) ReplayRecorder.Instance?.Close("the replay");
            StartCoroutine(Load(id));
        }

        IEnumerator Load(string id)
        {
            ReplayData next = null;
            string wrong = null;
            try { next = ReplayData.Load(PathOf(id)); }
            catch (System.Exception e) { wrong = e.Message; }
            if (next == null)
            {
                Debug.LogWarning($"[Replay] {id} not read: {wrong}");
                OpenList();
                message = "Запис не читається: " + wrong;
                yield break;
            }
            loading = true;
            Leave();
            bool here = worldOf == id || (worldOf == null && id == ReplayRecorder.LastId);
            ReplayRecorder.Suspended = true;
            if (!here)
            {
                worldOf = null;
                QuickStart.Run(next.head.setup);
                yield return null;
                while (QuickStart.Covering) yield return null;
                yield return null;
            }
            while (BattleManager.Loading) yield return null;
            loading = false;
            battle = FindFirstObjectByType<BattleManager>();
            if (ShipSelectWindow.IsOpen || battle == null || battle.player == null)
            {
                ReplayRecorder.Suspended = false;
                Debug.LogWarning($"[Replay] {id}: its battle could not be set up again");
                yield break;
            }
            data = next;
            worldOf = id;
            Take();
        }

        void OnBattle(BattleManager.BattleMode mode)
        {
            if (loading) return;   // the replay's own world being set up
            worldOf = null;
            Leave();
        }

        ShipTeam ByRole(int role)
        {
            if (role == 0) return battle.player;
            // 3 and 20 + j: the allies; 1, 2 and 10 + i: the enemies (ReplayRecorder.WriteHead, #214)
            if (role == 3 || role >= 20)
            {
                int j = role == 3 ? 0 : role - 20;
                if (battle.allies != null && j < battle.allies.Length && battle.allies[j] != null) return battle.allies[j].GetComponent<ShipTeam>();
                return role == 3 && battle.ally != null ? battle.ally.GetComponent<ShipTeam>() : null;
            }
            int i = role >= 10 ? role - 10 : role - 1;
            return battle.enemies != null && i >= 0 && i < battle.enemies.Length && battle.enemies[i] != null ? battle.enemies[i].GetComponent<ShipTeam>() : null;
        }

        /// <summary>The ships and the screen out of the game's hands into the replay's.</summary>
        void Take()
        {
            botPage = 0;
            ActivePause.Set(false);
            GameTime.SetSpeed(1f);   // a replay has its own speeds
            CannonballSystem.Instance?.ClearAll();
            GunSmoke.Instance?.ClearAll();
            if (IslandMap.Instance != null) IslandMap.Instance.PlaceAt(new Vector3(data.head.mx, 0f, data.head.mz));
            shipCamera = FindFirstObjectByType<ShipCamera>();

            actors = new Actor[data.ships.Length];
            for (int i = 0; i < actors.Length; i++)
            {
                var t = ByRole(data.ships[i].head.role);
                if (t == null) continue;
                t.gameObject.SetActive(true);
                if (t.Damage != null) t.Damage.Repair(false);
                t.Struck = false;
                var a = new Actor
                {
                    team = t, body = t.Body, sails = t.GetComponent<ShipSails>(), masts = t.GetComponent<ShipMasts>(), guns = t.GetComponent<ShipCannons>(),
                    length = t.Hull != null ? t.Hull.zMax - t.Hull.zMin : 40f,
                };
                if (t.Damage != null) { a.showedStatus = t.Damage.showStatus; t.Damage.showStatus = false; }
                if (a.body != null)
                {
                    a.wasKinematic = a.body.isKinematic;
                    a.interpolation = a.body.interpolation;
                    a.body.interpolation = RigidbodyInterpolation.None;
                    a.body.isKinematic = true;
                }
                foreach (var b in t.GetComponents<MonoBehaviour>())
                    if (b is ShipAI || b is PlayerShipInput || b is ShipAiming || b is GunLaying || b is ShipBuoyancy || b is ShipHelmControl ||
                        b is ShipCrewOrders || b is ShipAnchor) Off(b);
                actors[i] = a;
            }
            Off(battle);
            foreach (var b in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
                if (b.GetType().Namespace == "SailingGame.UI" && !(b is ReplayPlayer || b is GameMenu || b is ShipSelectWindow || b is SettingsWindow ||
                    b is StatsWindow || b is CaptainBuilderWindow || b is BattleMinimap || b is QuickStart || b is RunTimer)) Off(b);

            wasInBackground = Application.runInBackground;
            Application.runInBackground = true;   // Claude answers while the player looks at another window
            live = true;
            clock = 0f;
            applied = -1f;
            speed = 2;
            direction = 1;
            Watch(0);
            chat.Open(data);
            Apply();
            Debug.Log($"[Replay] {data.head.id}: {data.length:F0} s, {data.volleys.Count} broadsides, {data.held.Count} held shots");
        }

        void Off(Behaviour b)
        {
            if (b == null || !b.enabled) return;
            b.enabled = false;
            off.Add(b);
        }

        /// <summary>To the main menu out of a replay: no battle begins there to end it.</summary>
        internal static void Stop() { if (instance != null) instance.Leave(); }

        /// <summary>Everything back as the game had it (a new battle is beginning).</summary>
        void Leave()
        {
            if (!live) return;
            live = false;
            Above(false);
            chat.Close();
            GameTime.Release(PauseKey);
            GameTime.SetSpeed(1f);
            Application.runInBackground = wasInBackground;
            foreach (var a in actors)
            {
                if (a == null || a.team == null) continue;
                if (a.masts != null) a.masts.Restore();
                if (a.team.Damage != null) a.team.Damage.showStatus = a.showedStatus;
                if (a.body != null) { a.body.isKinematic = a.wasKinematic; a.body.interpolation = a.interpolation; }
            }
            foreach (var b in off) if (b != null) b.enabled = true;
            off.Clear();
            if (shipCamera != null && battle != null && battle.player != null) shipCamera.target = battle.player.transform;
            panels.Clear();
            actors = null;
            data = null;
            ReplayRecorder.Suspended = false;
        }

        // ------------------------------------------------------------------ the view from above

        bool above;
        float aboveZoom = 1f;

        /// <summary>The camera over the ships, north up, so that all of them fit over the panels: the angles as on a chart.</summary>
        void Above(bool on)
        {
            above = on;
            if (shipCamera != null) shipCamera.enabled = !on;
        }

        void LateUpdate()
        {
            if (!live || !above) return;
            var cam = Camera.main;
            if (cam == null) return;
            var mouse = Mouse.current;
            if (mouse != null && !listOpen && !GameMenu.IsOpen && !ShipSelectWindow.IsOpen && !StatsWindow.IsOpen && !SettingsWindow.IsOpen && !Blocks(mouse.position.ReadValue()))
            {
                float wheel = mouse.scroll.ReadValue().y;
                if (wheel != 0f) aboveZoom = Mathf.Clamp(aboveZoom * (wheel > 0f ? 0.88f : 1.14f), 0.3f, 3f);
            }
            Vector2 lo = Vector2.one * float.MaxValue, hi = -lo;
            foreach (var a in actors)
            {
                if (a == null || !a.team.gameObject.activeSelf) continue;
                Vector3 p = a.team.transform.position;
                lo = Vector2.Min(lo, new Vector2(p.x, p.z));
                hi = Vector2.Max(hi, new Vector2(p.x, p.z));
            }
            if (lo.x > hi.x) return;
            // metres from the top of the screen to the bottom; the panels take the lower third
            float tall = Mathf.Max(800f, (hi.y - lo.y) / 0.5f, (hi.x - lo.x) / (0.8f * cam.aspect)) * aboveZoom;
            Vector2 mid = (lo + hi) / 2f;
            float height = tall * 0.5f / Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            cam.transform.SetPositionAndRotation(new Vector3(mid.x, height, mid.y - tall * 0.16f), Quaternion.LookRotation(Vector3.down, Vector3.forward));
        }

        void Watch(int ship)
        {
            if (actors[ship] == null) return;
            watched = ship;
            if (shipCamera != null) shipCamera.target = actors[ship].team.transform;
        }

        int NextActor()
        {
            for (int k = 1; k <= actors.Length; k++) if (actors[(watched + k) % actors.Length] != null) return (watched + k) % actors.Length;
            return watched;
        }

        // ------------------------------------------------------------------ playing

        bool Paused => GameTime.IsHeld(PauseKey);

        void Pause(bool on)
        {
            if (on) { GameTime.Hold(PauseKey); return; }
            if (direction > 0 && clock >= data.length) clock = 0f;
            if (direction < 0 && clock <= 0f) clock = data.length;
            GameTime.Release(PauseKey);
        }

        void Seek(float t) => clock = Mathf.Clamp(t, 0f, data.length);

        void Update()
        {
            // Esc: out of the name's field or of a "sure?" first, then out of the list
            if (listOpen && PadInput.Cancel() && renaming == null && Time.frameCount > renameEndedFrame + 1)
            {
                if (confirmAll || confirmDelete != null) ForgetListAsks();
                else CloseList();
            }
            if (!live) return;
            chat.Poll();
            if (!chat.Typing && !GameMenu.IsOpen && !ShipSelectWindow.IsOpen && !StatsWindow.IsOpen && !SettingsWindow.IsOpen && !listOpen) Keys();
            if (!GameTime.Paused)
            {
                Time.timeScale = Mathf.Clamp(Speeds[speed], 0.25f, 2f);   // the sea and the sails only: the ships follow the clock
                clock += Time.unscaledDeltaTime * Speeds[speed] * direction;
                if ((direction > 0 && clock >= data.length) || (direction < 0 && clock <= 0f)) { Seek(clock); Pause(true); }
            }
            Apply();
        }

        void Keys()
        {
            var kb = Keyboard.current;
            if (kb == null) return;
            if (kb.spaceKey.wasPressedThisFrame) Pause(!Paused);
            if (kb.rKey.wasPressedThisFrame) direction = -direction;
            if (kb.upArrowKey.wasPressedThisFrame) speed = Mathf.Min(speed + 1, Speeds.Length - 1);
            if (kb.downArrowKey.wasPressedThisFrame) speed = Mathf.Max(speed - 1, 0);
            int step = (kb.rightArrowKey.isPressed ? 1 : 0) - (kb.leftArrowKey.isPressed ? 1 : 0);
            if (step != 0)
            {
                bool first = kb.rightArrowKey.wasPressedThisFrame || kb.leftArrowKey.wasPressedThisFrame;
                if (first || Time.unscaledTime >= repeatAt)
                {
                    repeatAt = Time.unscaledTime + (first ? 0.35f : 0.08f);
                    Seek(clock + step * (kb.shiftKey.isPressed ? 10f : kb.ctrlKey.isPressed ? 0.1f : 1f));
                }
            }
            if (kb.pageDownKey.wasPressedThisFrame) NextHeld(1);
            if (kb.pageUpKey.wasPressedThisFrame) NextHeld(-1);
            if (kb.homeKey.wasPressedThisFrame) Seek(0f);
            if (kb.endKey.wasPressedThisFrame) Seek(data.length);
            if (kb.digit1Key.wasPressedThisFrame) showOurs = !showOurs;
            if (kb.digit2Key.wasPressedThisFrame) showTheirs = !showTheirs;
            if (kb.cKey.wasPressedThisFrame) { if (above) Above(false); else Watch(NextActor()); }
            if (kb.tKey.wasPressedThisFrame) Above(!above);
            if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame) chat.WantFocus = true;
        }

        /// <summary>To the next (previous) moment a bot held a shot it could have fired; the replay stops there.</summary>
        void NextHeld(int way)
        {
            ReplayData.Held to = null;
            if (way > 0) { foreach (var h in data.held) if (h.from > clock + 0.05f) { to = h; break; } }
            else for (int i = data.held.Count - 1; i >= 0; i--) if (data.held[i].from < clock - 0.05f) { to = data.held[i]; break; }
            if (to == null) return;
            Seek(to.from);
            Pause(true);
        }

        /// <summary>Every ship as it was at the clock.</summary>
        void Apply()
        {
            bool jump = applied < 0f || Mathf.Abs(clock - applied) > 1.5f;
            applied = clock;
            for (int i = 0; i < actors.Length; i++)
            {
                var a = actors[i];
                var poses = data.ships[i].poses;
                int k = ReplayData.At(poses, clock);
                if (a == null || k < 0) continue;
                var p = poses[k];
                var q = poses[Mathf.Min(k + 1, poses.Count - 1)];
                // gone from the sea: the ship's record ends well before this moment
                bool gone = k == poses.Count - 1 && clock - p.t > 1f;
                if (a.team.gameObject.activeSelf == gone) a.team.gameObject.SetActive(!gone);
                if (gone) continue;
                float f = q.t > p.t ? Mathf.Clamp01((clock - p.t) / (q.t - p.t)) : 0f;
                var rot = Quaternion.Slerp(p.rot, q.rot, f);
                var at = new Vector3(Mathf.Lerp(p.x, q.x, f), 0f, Mathf.Lerp(p.z, q.z, f));
                at.y = Mathf.Lerp(p.rise, q.rise, f) + Water(at, rot * Vector3.forward, a.length);
                a.team.transform.SetPositionAndRotation(at, rot);
                if (a.sails != null)
                {
                    a.sails.OrderByKind(p.st >= 10);   // #386
                    int st = p.st % 10;
                    if (a.sails.Tier != st) { if (jump) a.sails.SetNow(st); else a.sails.SetTier(st); }
                }
                if (a.masts != null) Masts(a, p.md);
            }
        }

        static float Water(Vector3 at, Vector3 along, float length)
        {
            var ocean = OceanFFT.Instance;
            if (ocean == null) return 0f;
            along.y = 0f;
            along.Normalize();
            float sum = 0f;
            for (int i = -2; i <= 2; i++) sum += ocean.GetWaterHeight(at + along * (length * 0.2f * i));
            return sum / 5f;
        }

        static void Masts(Actor a, int down)
        {
            int now = 0;
            for (int m = 0; m < a.masts.Count; m++) if (a.masts.IsDown(m)) now |= 1 << m;
            if (now == down) return;
            if ((now & ~down) != 0) { a.masts.Restore(); now = 0; }
            for (int m = 0; m < a.masts.Count; m++)
                if ((down & ~now & (1 << m)) != 0) a.masts.Fall(m, a.team.transform.right * 20f);
        }

        // ------------------------------------------------------------------ the shots (-captureReplay)

        IEnumerator Capture(string id)
        {
            Application.runInBackground = true;
            yield return new WaitForSecondsRealtime(3f);
            ReadList();
            if (id == "last") id = list.Count > 0 ? list[0].id : null;
            if (id == null || !File.Exists(PathOf(id))) { Debug.LogWarning("[Replay] nothing to capture"); Application.Quit(); yield break; }
            string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Screenshots", "replay");
            Directory.CreateDirectory(dir);
            Play(id);
            float until = Time.realtimeSinceStartup + 180f;
            while (!live && Time.realtimeSinceStartup < until) yield return null;
            if (!live) { Debug.LogWarning("[Replay] the capture's replay did not begin"); Application.Quit(); yield break; }
            yield return new WaitForSecondsRealtime(3f);
            // forward, then back: the clock must go both ways
            float from = clock;
            yield return new WaitForSecondsRealtime(2f);
            float forth = clock - from;
            Seek(data.length * 0.5f);
            direction = -1;
            speed = 3;
            from = clock;
            yield return new WaitForSecondsRealtime(2f);
            Debug.Log($"[Replay] capture: 2 s at x1 forward moved the clock {forth:+0.0;-0.0} s, 2 s at x2 back {clock - from:+0.0;-0.0} s");
            direction = 1;
            speed = 2;
            Pause(true);
            foreach (float share in new[] { 0.1f, 0.5f, 0.9f })
            {
                Seek(data.length * share);
                yield return new WaitForSecondsRealtime(1.5f);
                yield return Shot(dir, $"at_{share * 100f:F0}");
            }
            for (int i = 0; i < Mathf.Min(3, data.held.Count); i++)
            {
                Seek(data.held[i * data.held.Count / 3].from + 1f);
                yield return new WaitForSecondsRealtime(1.5f);
                yield return Shot(dir, $"held_{i + 1}");
            }
            if (actors.Length > 1) { Watch(1); yield return new WaitForSecondsRealtime(2f); yield return Shot(dir, "bot"); }
            Above(true);
            foreach (float share in new[] { 0.1f, 0.4f, 0.7f })
            {
                Seek(data.length * share);
                yield return new WaitForSecondsRealtime(1f);
                yield return Shot(dir, $"above_{share * 100f:F0}");
            }
            OpenList();
            yield return null;
            yield return Shot(dir, "list");
            CloseList();
            Debug.Log("[Replay] capture done");
            Application.Quit();
        }

        /// <summary>A battle of 40 s (-slotFile), its replay at once, then a new battle: it must go on as if there had been no replay.</summary>
        IEnumerator CaptureNow()
        {
            Application.runInBackground = true;
            string dir = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Screenshots", "replay");
            Directory.CreateDirectory(dir);
            float until = Time.realtimeSinceStartup + 120f;
            while ((ReplayRecorder.LastId == null || QuickStart.Covering || BattleManager.Loading) && Time.realtimeSinceStartup < until) yield return null;
            yield return new WaitForSecondsRealtime(40f);
            string first = ReplayRecorder.LastId;
            float asked = Time.realtimeSinceStartup;
            PlayLast();
            while (!live && Time.realtimeSinceStartup < asked + 60f) yield return null;
            if (!live) { Debug.LogWarning("[Replay] now: the replay did not begin"); Application.Quit(); yield break; }
            Debug.Log($"[Replay] now: {first} open in {Time.realtimeSinceStartup - asked:F1} s, {off.Count} components off");
            Seek(data.length * 0.5f);
            yield return new WaitForSecondsRealtime(2f);
            yield return Shot(dir, "now_replay");
            var setup = data.head.setup;
            QuickStart.Run(setup);
            until = Time.realtimeSinceStartup + 120f;
            while ((live || QuickStart.Covering || BattleManager.Loading) && Time.realtimeSinceStartup < until) yield return null;
            var m = FindFirstObjectByType<BattleManager>();
            var bot = ByRole(1);
            Vector3 was = bot.transform.position;
            yield return new WaitForSecondsRealtime(20f);
            Debug.Log($"[Replay] now: after it a new battle {ReplayRecorder.LastId} (new: {ReplayRecorder.LastId != first}), live {live}, suspended {ReplayRecorder.Suspended}, time x{Time.timeScale}, " +
                      $"manager {(m != null && m.enabled)}, bot's brain {bot.GetComponent<ShipAI>().enabled}, kinematic {bot.Body.isKinematic}, he moved {Vector3.Distance(was, bot.transform.position):F0} m in 20 s");
            yield return Shot(dir, "now_after");
            Application.Quit();
        }

        static IEnumerator Shot(string dir, string name)
        {
            yield return new WaitForEndOfFrame();
            var shot = ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes(Path.Combine(dir, name + ".png"), shot.EncodeToPNG());
            Destroy(shot);
        }
    }
}
