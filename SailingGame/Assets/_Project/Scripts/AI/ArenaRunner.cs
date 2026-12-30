using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SailingGame.Combat;
using SailingGame.Ship;
using SailingGame.Wind;
using UnityEngine;

namespace SailingGame.AI
{
    /// <summary>
    /// The arena (MECHANICS.md M20): the game run with -arena fights battle after battle, bot against bot, with nothing
    /// drawn and as fast as the processor goes — every battle new random captains (CaptainLibrary.Random), ships, levels,
    /// weather, map and starting places. Each battle is recorded in full (BattleRecorder, packed) and leaves one line
    /// of totals in arena_index.jsonl; status.json says how far the run is. Killing the process at any moment loses only
    /// the battle being fought: the next start with the same folder goes on from the battles already in the index.
    ///
    /// Command line:
    ///   -arena                  on
    ///   -arenaDir &lt;folder&gt;      the run's folder (default: Logs/arena/default next to the exe)
    ///   -arenaWorker &lt;n&gt;        this process's number: its files go to &lt;folder&gt;/w&lt;n&gt; (default 0)
    ///   -arenaBattles &lt;n&gt;       stop when this worker's index holds n battles (default 0 = never)
    ///   -arenaTotal &lt;n&gt;         the run's battles shared by all copies (default 0 = off): before each battle a copy
    ///                           counts the battles done by all (their status.json) and those being fought, and stops
    ///                           when they reach n. Fast copies take more, so all copies end together (2026-12-11: with
    ///                           a fixed share each, copies ended one by one over the last ~10 minutes of a 56-minute run)
    ///   -arenaStep &lt;n&gt;          physics steps a frame (default 1: the bot thinks every 0.02 s, as in a game at 50 fps)
    ///   -arenaTimeLimit &lt;s&gt;     a battle ends as "time out" after this much game time (default 900)
    ///   -arenaProbe &lt;0..1&gt;      chance that a bot's decision is made by a coin (default 0.08; M20.3)
    ///   -arenaLevel &lt;name&gt;      both sides at this level (default: each side its own random level)
    ///   -arenaPairs &lt;spec&gt;      which ships meet (M20.1; default: any two at random): "mirror" — the same ship on
    ///                           both sides; or pairs "Victory-Trinidad,Frigate-Victory" (a word of the ship's name,
    ///                           "Frigate" for the frigate), one of them at random each battle, sides at random
    ///   -arenaMapEvery &lt;n&gt;      a new map every n battles (default 0: one map for the whole run of this copy, the
    ///                           ships at a new place on it each battle — the user's idea, 2026-12-10: making a map keeps
    ///                           every core busy for seconds; with a map every 4 battles it was 0.4 of a core a copy)
    ///   -arenaOpenRadius &lt;m&gt;    deep water needed around each ship at the start (default 220, was 120 until 2026-12-11; the game's 320): nearer the shores
    ///   -arenaOceanEvery &lt;n&gt;    the waves' heights are worked out every n-th frame (default 5 = every 0.1 s of game time)
    ///   -arenaView [scale]      drawn on screen at this time scale (default 4), to watch a battle of bots
    ///   -arenaBotSeed &lt;n&gt;      M20.10: battle № k gets its ships, levels, both captains and start from (n, k); 0 = random
    ///   -arenaWeatherSeed &lt;n&gt;  M20.10: its weather and wind from (n, k); 0 = random
    ///   -arenaOpenSea            M21.1.1: no map — every battle in the open sea (no islands, no shoals); the map seed and
    ///                            pool are not used
    ///   -arenaMapSeed &lt;n&gt;      M20.10: its map and the ships' place on it from (n, k), a new map every battle; 0 = random
    ///   -arenaMapPool &lt;N&gt;      M20.10 (issue 96): with the map seed, battle k plays map № k mod N of a fixed pool (default 32),
    ///                           its place on it still from (n, k); the maps are cached in ArenaData/_maps
    ///                           (IslandMap.Cache.cs) and read by every later copy and run. 0 = a new map every battle
    ///   -arenaRollSeed &lt;n&gt;     M20.12 (issue 96): every throw inside battle № k from (n, k) — common random numbers
    ///                           (Core.BattleRng) and the battle's own clock for the sea and the sails; 0 = off, as before
    ///   -arenaPerturb &lt;s&gt;       M20.12: with the roll seed, ship 0's first decision roll at or after this battle second is
    ///                           turned over (BattleRng.PerturbAt) — how far one changed decision carries; absent = none
    ///                           With any seed each battle takes its number k once from &lt;folder&gt;/claims (k.claim)
    ///   -arenaFix A,B           M20.11: these fixes on trial in both ships of every battle
    ///   -arenaFixMix A,B,C      each ship each of these with a chance of 50%, independently
    ///   -arenaFixSides A,B      side A with them and B without; the next battle (by number) the other way round
    ///   -arenaFixIdle           allow fixes with no code yet (to test the arena's machinery only)
    ///                           An unknown name ends the run at once (exit 2).
    ///   -arenaScenario &lt;s&gt;     M20.13: every battle a short staged scenario (ArenaScenarios): "all", a name or "a,b"
    /// A file named "stop" in the run's folder ends every worker at once.
    /// </summary>
    public class ArenaRunner : MonoBehaviour
    {
        public static bool On { get; private set; }

        static string[] args;
        static string Arg(string name, string fallback)
        {
            int i = System.Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("-") ? args[i + 1] : fallback;
        }
        static float ArgF(string name, float fallback) =>
            float.TryParse(Arg(name, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : fallback;
        static bool Has(string name) => System.Array.IndexOf(args, name) >= 0;
        static int ArgI(string name) => int.TryParse(Arg(name, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Create()
        {
            args = System.Environment.GetCommandLineArgs();
            On = Has("-arena");
            if (!On) return;
            if (!Has("-arenaView"))
            {
                // Before the scene loads. No sound from the first frame (2026-12-10, the user: copies started with sound —
                // it was switched off only once the scene was up). And nothing is drawn, so textures are loaded at their
                // smallest: a copy held 3.2 GB of video memory, 12 copies more than the card's 32 GB — the rest spilled
                // into RAM (58 GB) and every copy slowed down
                AudioListener.volume = 0f;
                AudioListener.pause = true;
                QualitySettings.globalTextureMipmapLimit = 8;
                SailingGame.World.IslandMap.NoFlora = true;   // no trees, bushes, grass, stones: looks only
                // Here, not in GoHeadless: the first map and the icebergs' shapes (kept for good) are made before that
                SailingGame.Core.Looks.Off = true;   // smoke, splinters, shot holes, spouts, blasts, splashes, berg meshes, minimaps: not worked out
                SailingGame.MapGen.BergForge.FinestOnly = true;
                QualitySettings.shadows = ShadowQuality.Disable;
                QualitySettings.antiAliasing = 0;
                // M20.8 (2026-12-11, the user: "only the rules, none of the pretty models and landscapes"): what only
                // draws is not even started, the map is the 16 m grid and the sea chart with no Terrain, and the waves
                // are worked out on the processor — so the copy needs no graphics card (-nographics).
                // -arenaFull: as before (Terrain and the card's sea); -arenaSeaCheck: the card's sea, checked against the processor's
                SailingGame.Core.Looks.Off = true;
                // -arenaMapCheck: the Terrain as in the game, and the arena's grid of heights compared with it
                bool full = Has("-arenaFull") || Has("-arenaSeaCheck") || Has("-arenaMapCheck");
                SailingGame.World.IslandMap.KeepFine = Has("-arenaMapCheck");
                SailingGame.World.IslandMap.LogicOnly = !full;
                SailingGame.Ocean.OceanFFT.CpuSim = !full;
                SailingGame.Ocean.OceanFFT.CpuCheck = Has("-arenaSeaCheck");
            }
            SailingGame.World.IslandMap.SeededOnly = ArgI("-arenaMapSeed") != 0 || Has("-arenaOpenSea");   // M20.10: only the maps the battles ask for
            var go = new GameObject("Arena");
            DontDestroyOnLoad(go);
            go.AddComponent<ArenaRunner>();
        }

        // ------------------------------------------------------------------ the run

        string runDir, workerDir, battlesDir, indexPath, statusPath, stopPath;
        int worker, target, total, step, mapEvery, oceanEvery;
        float timeLimit, viewScale;
        bool view;
        string fixedLevel, pairs;
        int botSeed, weatherSeed, mapSeed, rollSeed;
        bool openSea;   // -arenaOpenSea (M21.1.1)
        /// <summary>-arenaMapPool: maps in the run's pool (with the map seed); 0 = a new map every battle.</summary>
        int mapPool;
        /// <summary>-arenaPerturb: the battle second of the trial's turned-over roll (negative = none; only with the roll seed).</summary>
        float perturb = -1f;
        ShipAI.Fix fixAll, fixMix, fixSides;
        string fixKey = "";
        bool Seeded => botSeed != 0 || weatherSeed != 0 || mapSeed != 0 || rollSeed != 0;
        /// <summary>The battle's number in the run: the claimed k with seeds, else this worker's count.</summary>
        int k;
        string claimsDir;
        bool mapFailed;
        /// <summary>Claims: numbers below this are taken (by this copy's search); the next search starts here (M20.10).</summary>
        int nextTry;
        bool swept;
        static readonly int Me = System.Diagnostics.Process.GetCurrentProcess().Id;
        static readonly long MeStarted = Started(Me);

        /// <summary>When a running process started, ticks; 0 — no such process. Asked of Windows itself: IL2CPP has no Process.StartTime, HasExited or ProcessName (#250).</summary>
        static long Started(int pid)
        {
            System.IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == System.IntPtr.Zero) return 0;
            try
            {
                // a process that ended stays openable while anyone holds it: its exit code is no longer STILL_ACTIVE
                if (!GetExitCodeProcess(h, out uint code) || code != 259) return 0;
                return GetProcessTimes(h, out long created, out _, out _, out _) ? System.DateTime.FromFileTimeUtc(created).Ticks : 0;
            }
            finally { CloseHandle(h); }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern System.IntPtr OpenProcess(uint access, bool inherit, int pid);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(System.IntPtr process, out uint code);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool GetProcessTimes(System.IntPtr process, out long created, out long exited, out long kernel, out long user);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool CloseHandle(System.IntPtr handle);

        UI.ShipSelectWindow window;
        BattleManager battle;
        int done, doneAtStart, errors;
        double gameSeconds, sessionStart, battleRealStart;
        string state = "starting", lastLine = "";
        readonly Dictionary<string, int> outcomes = new Dictionary<string, int>();
        double nextStatus;

        void Start()
        {
            worker = (int)ArgF("-arenaWorker", 0f);
            target = (int)ArgF("-arenaBattles", 0f);
            total = (int)ArgF("-arenaTotal", 0f);
            step = Mathf.Clamp((int)ArgF("-arenaStep", 1f), 1, 10);
            mapEvery = Mathf.Max(0, (int)ArgF("-arenaMapEvery", 0f));
            oceanEvery = Mathf.Clamp((int)ArgF("-arenaOceanEvery", 5f), 1, 25);
            timeLimit = ArgF("-arenaTimeLimit", 900f);
            view = Has("-arenaView");
            viewScale = Mathf.Clamp(ArgF("-arenaView", 4f), 0.25f, 20f);
            fixedLevel = Arg("-arenaLevel", "");
            pairs = Arg("-arenaPairs", "");
            ShipAI.VerifySweep = Has("-arenaVerify");
            CannonballSystem.VerifyNear = ShipAI.VerifySweep;
            ShipAI.SlowShore = Has("-arenaSlowShore");
            ShipAI.SlowLay = Has("-arenaSlowLay");
            ShipAI.AmmoProbeChance = Mathf.Clamp01(ArgF("-arenaAmmoProbe", 0.12f));
            ShipAI.ProbeChance = Mathf.Clamp01(ArgF("-arenaProbe", 0.08f));
            botSeed = ArgI("-arenaBotSeed");
            weatherSeed = ArgI("-arenaWeatherSeed");
            mapSeed = ArgI("-arenaMapSeed");
            openSea = Has("-arenaOpenSea");
            mapPool = mapSeed == 0 ? 0 : Has("-arenaMapPool") ? Mathf.Max(0, ArgI("-arenaMapPool")) : 32;
            rollSeed = ArgI("-arenaRollSeed");
            perturb = rollSeed != 0 && Has("-arenaPerturb") ? ArgF("-arenaPerturb", -1f) : -1f;
            if (perturb < 0f) perturb = -1f;
            Core.BattleRng.PerturbAt = perturb;
            if (rollSeed != 0) Debug.Log($"[Arena] roll seed {rollSeed}: the battles' throws from (seed, n)" + (perturb >= 0f ? $", ship 0's first decision roll from {perturb:F1} s turned over" : ""));
            else if (Has("-arenaPerturb")) Debug.LogWarning("[Arena] -arenaPerturb needs -arenaRollSeed: no trial");
            bool idle = Has("-arenaFixIdle");
            foreach (var key in new[] { "-arenaFix", "-arenaFixMix", "-arenaFixSides" })
            {
                if (!Has(key)) continue;
                var f = ShipAI.ParseFixes(Arg(key, ""), idle, out string error);
                if (f != null && (f.Value & ShipAI.PlayerOnly) != 0)   // M20.11: the arena has no player (GunLaying, M10.8)
                {
                    error = $"{ShipAI.FixNames(f.Value & ShipAI.PlayerOnly)} — the player's controls only, the arena has no player";
                    f = null;
                }
                if (f == null)
                {
                    Debug.LogError($"[Arena] {key}: {error}. The run is not started");
                    Application.Quit(2);
                    enabled = false;
                    return;
                }
                if (key == "-arenaFix") fixAll = f.Value; else if (key == "-arenaFixMix") fixMix = f.Value; else fixSides = f.Value;
                fixKey += (fixKey.Length > 0 ? " " : "") + key + " " + ShipAI.FixNames(f.Value).Replace(" ", "");
            }
            if (fixKey.Length > 0) Debug.Log($"[Arena] fixes on trial: {fixKey}");
            if (Has("-arenaScenario") && ArenaScenarios.Parse(Arg("-arenaScenario", "all"), out string scenarioError) == null)
            {
                Debug.LogError($"[Arena] -arenaScenario: {scenarioError}. The run is not started");
                Application.Quit(2);
                enabled = false;
                return;
            }

            runDir = Path.GetFullPath(Arg("-arenaDir", Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Logs", "arena", "default")));
            workerDir = Path.Combine(runDir, "w" + worker);
            battlesDir = Path.Combine(workerDir, "battles");
            indexPath = Path.Combine(workerDir, "arena_index.jsonl");
            statusPath = Path.Combine(workerDir, "status.json");
            stopPath = Path.Combine(runDir, "stop");
            claimsDir = Path.Combine(runDir, "claims");
            // M20.10 (issue 96): the pool's maps on disk, shared by all copies and runs (rules-only maps; the game never uses it)
            if (mapPool > 0 && !Has("-arenaNoMapCache"))
                World.IslandMap.CacheDir = Path.Combine(Path.GetDirectoryName(runDir) ?? runDir, "_maps");
            if (mapPool > 0) Debug.Log($"[Arena] map pool: {mapPool} maps from seed {mapSeed}" + (World.IslandMap.CacheDir != null ? $", cached in {World.IslandMap.CacheDir}" : ", not cached"));
            Directory.CreateDirectory(battlesDir);
            BattleRecorder.ArenaDir = battlesDir;

            Resume();
            sessionStart = Time.realtimeSinceStartupAsDouble;
            Random.InitState(unchecked(System.DateTime.Now.Ticks.GetHashCode() * 31 + worker * 7919 + System.Diagnostics.Process.GetCurrentProcess().Id));
            Application.logMessageReceived += CountErrors;
            ShipCannons.VolleyFired += OnVolley;
            ShipDamage.HitDone += OnHit;
            ShipDamage.MagazineExploded += OnMagazine;
            ShipCollisions.Collided += OnCollided;
            ShipCollisions.HitShore += OnShore;
            ShipCollisions.Shoal += OnShoal;
            BattleRecorder.MoveScored += OnMove;
            ManoeuvreWatch.Done += OnManoeuvre;
            ManoeuvreWatch.LetPass += OnLetPass;
            ShipAI.Probed += OnProbed;
            StartCoroutine(Run());
        }

        /// <summary>
        /// Going on after a stop: the battles in the index are done (a last line cut short by a kill is dropped); record
        /// files of a battle that never reached the index are removed.
        /// </summary>
        void Resume()
        {
            var ids = new HashSet<string>();
            var doneNumbers = new List<int>();
            if (File.Exists(indexPath))
            {
                var good = new List<string>();
                bool cut = false;
                foreach (var line in File.ReadAllLines(indexPath, Encoding.UTF8))
                {
                    string l = line.Trim();
                    if (l.Length == 0) continue;
                    int at = l.IndexOf("\"id\":\"", System.StringComparison.Ordinal);
                    if (!l.StartsWith("{") || !l.EndsWith("}") || at < 0) { cut = true; continue; }
                    int end = l.IndexOf('"', at + 6);
                    ids.Add(l.Substring(at + 6, end - at - 6));
                    good.Add(l);
                    var nm = NRx.Match(l);
                    if (nm.Success) doneNumbers.Add(int.Parse(nm.Groups[1].Value, CultureInfo.InvariantCulture));
                    string o = Field(l, "outcome");
                    outcomes[o] = outcomes.TryGetValue(o, out int n) ? n + 1 : 1;
                }
                if (cut) File.WriteAllLines(indexPath, good, new UTF8Encoding(false));
                done = good.Count;
            }
            int removed = 0;
            foreach (var path in Directory.GetFiles(battlesDir, "battle_*"))
            {
                string name = Path.GetFileName(path);
                int dot = name.IndexOf('.');
                string id = dot > 7 ? name.Substring(7, dot - 7) : "";
                if (ids.Contains(id)) continue;
                try { File.Delete(path); removed++; } catch (IOException) { }
            }
            doneAtStart = done;
            if (Seeded) MarkDone(doneNumbers);
            Debug.Log($"[Arena] worker {worker}: {done} battles already in {indexPath}" +
                      (removed > 0 ? $", {removed} files of an unfinished battle removed" : "") + (target > 0 ? $"; target {target}" : ""));
        }

        static string Field(string json, string key)
        {
            int at = json.IndexOf("\"" + key + "\":\"", System.StringComparison.Ordinal);
            if (at < 0) return "";
            at += key.Length + 4;
            int end = json.IndexOf('"', at);
            return end > at ? json.Substring(at, end - at) : "";
        }

        void CountErrors(string text, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) errors++;
        }

        void OnDestroy()
        {
            Application.logMessageReceived -= CountErrors;
            ShipCannons.VolleyFired -= OnVolley;
            ShipDamage.HitDone -= OnHit;
            ShipDamage.MagazineExploded -= OnMagazine;
            ShipCollisions.Collided -= OnCollided;
            ShipCollisions.HitShore -= OnShore;
            ShipCollisions.Shoal -= OnShoal;
            BattleRecorder.MoveScored -= OnMove;
            ManoeuvreWatch.Done -= OnManoeuvre;
            ManoeuvreWatch.LetPass -= OnLetPass;
            ShipAI.Probed -= OnProbed;
        }

        /// <summary>Keeps the bots' chatter out of Player.log (thousands of battles): it goes straight into the battle's record.</summary>
        class QuietLog : ILogHandler
        {
            readonly ILogHandler inner;
            public QuietLog(ILogHandler inner) { this.inner = inner; }
            public void LogException(System.Exception exception, Object context) => inner.LogException(exception, context);
            public void LogFormat(LogType type, Object context, string format, params object[] a)
            {
                if (type != LogType.Log) { inner.LogFormat(type, context, format, a); return; }
                string text = a == null || a.Length == 0 ? format : format == "{0}" ? a[0]?.ToString() ?? "" : string.Format(format, a);
                if (text.StartsWith("[Arena]")) inner.LogFormat(type, context, format, a);
                else { BattleRecorder.Instance?.LogLine(text, type); ArenaScenarios.Current?.Log(text); }   // M20.13: the scenario reads A's lines
            }
        }

        void GoHeadless()
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            Application.runInBackground = true;
            // -arenaJobWorkers n: Unity's job threads in this copy (0 = Unity's own count, one per core). 24 copies with a
            // thread per core each fight for the same cores, and idle job threads spin while they look for work
            int jobWorkers = ArgI("-arenaJobWorkers");
            if (jobWorkers > 0) Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount = jobWorkers;
            Debug.Log($"[Arena] job threads: {Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount} of {Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerMaximumCount}");
            Time.captureDeltaTime = step * Time.fixedDeltaTime;   // every frame is exactly this much game time, however long it took
            Time.maximumDeltaTime = Mathf.Max(Time.maximumDeltaTime, step * Time.fixedDeltaTime * 2f);
            AudioListener.volume = 0f;
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
            Debug.unityLogger.logHandler = new QuietLog(Debug.unityLogger.logHandler);
            foreach (var cam in FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None)) cam.enabled = false;
            // The waves' heights for the hulls: worked out on the graphics card every oceanEvery-th frame (0.1 s of game
            // time), not every frame — a dozen copies of the game share one card, and it was what held them back
            SailingGame.Ocean.OceanFFT.SimulateEvery = oceanEvery;
            SailingGame.Ocean.OceanFFT.HeightsOnly = !Has("-arenaSeaMips");
            SailingGame.Ocean.OceanFFT.FlushAfter = Has("-arenaFlush");
            ShipSails.ShapeEvery = oceanEvery;   // the canvas too: its jobs and uploads were half a core a copy
            ShipSails.Still = true;              // and no ripples or breathing in it (the user, 2026-12-10: looks only)
            // Nothing is drawn: the render thread need not turn over an empty frame for every step of the battle
            UnityEngine.Rendering.OnDemandRendering.renderFrameInterval = Mathf.Max(1, (int)ArgF("-arenaRenderEvery", oceanEvery));
            int off = QuietVisuals();
            Debug.Log($"[Arena] headless: cameras, sound and {off} components that only draw are off; {step} physics step(s) a frame, the sea every {oceanEvery} frames");
        }

        /// <summary>What only draws (and costs the graphics card or the processor): nothing in a battle's outcome reads it.</summary>
        static readonly HashSet<string> DrawOnly = new HashSet<string>
        {
            "ShipWake", "ShipSplashes", "ShipTrail", "ShipPennants", "ShipLanterns", "ShipYardRopes", "ShipSailRopes", "OceanSurface",
            "WeatherClouds", "WeatherSky", "SunShafts", "RainEffect", "FogEffect", "PerfMonitor", "CannonInstancer", "IslandFlora", "Lightning", "WetSurfaces",
            "ShipAiming", "TargetSelector", "GunSmoke", "HitEffects", "FxWarmup", "IceRenderer", "GunThaw",
        };

        /// <summary>
        /// Switches off the windows and the HUD, the camera rig, the sound and the <see cref="DrawOnly"/> components.
        /// Before every battle: a ship woken for the first time adds some of its own (pennants).
        /// </summary>
        int QuietVisuals()
        {
            int off = 0;
            foreach (var b in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (!b.enabled || b == window) continue;
                var type = b.GetType();
                string ns = type.Namespace ?? "";
                if (!(ns == "SailingGame.UI" || ns == "SailingGame.CameraControl" || ns == "SailingGame.Audio" || DrawOnly.Contains(type.Name))) continue;
                b.enabled = false;
                off++;
            }
            return off;
        }

        IEnumerator Run()
        {
            double give = Time.realtimeSinceStartupAsDouble + 120.0;
            while (window == null && Time.realtimeSinceStartupAsDouble < give)
            {
                yield return null;
                window = FindFirstObjectByType<UI.ShipSelectWindow>();
            }
            if (window == null || window.battle == null || window.ships.Length == 0)
            {
                Debug.LogError("[Arena] no ship choice window with ships in the scene: nothing to fight with");
                Application.Quit(2);
                yield break;
            }
            while (World.WorldSceneLoader.Pending) yield return null;
            yield return null;   // its Start has run
            battle = window.battle;
            window.enabled = false;   // closes it: the game is no longer held by it
            foreach (var e in window.ships) { _ = e.player; _ = e.enemy1; _ = e.enemy2; _ = e.ally; e.Hide(); }
            if (view) Time.timeScale = viewScale; else GoHeadless();
            if (rollSeed != 0 && !view) Core.BattleRng.Quantum = (double)step * Time.fixedDeltaTime;   // M20.12: the battle clock in whole frames
            // M20.12: Unity runs a physics step only when the game clock is MORE than a step ahead of the physics clock, so a
            // copy just started (both clocks 0) spends its first running frame without a step, while every later battle
            // starts one step behind already and steps at once — the twins were one physics step apart from second 0.
            // One running frame here, before anything is staged, puts the first battle in the same state as the later ones.
            if (rollSeed != 0 && !view && !Core.GameTime.Paused && Time.timeAsDouble - Time.fixedTimeAsDouble < Time.fixedDeltaTime * 0.5)
                yield return null;
            battle.arena = true;
            battle.arenaView = view;
            battle.timeLimit = timeLimit;
            battle.randomWind = true;
            var islands = World.IslandMap.Instance;
            if (islands != null) islands.newMapEachBattle = false;

            int sinceMap = 0;
            bool firstMap = true;
            bool freshScene = !(Has("-arenaPerf") && Has("-arenaKeepScene"));   // the old path is a performance comparator
            int playedHere = 0;
            if (islands != null) islands.openRadius = ArgF("-arenaOpenRadius", 220f);
            foreach (var sec in Core.PerfTimer.sections.Values) { sec.ticks = 0; sec.calls = 0; }
            perfFrame0 = Time.frameCount; perfReal0 = Time.realtimeSinceStartupAsDouble;
            bool perf = Has("-arenaPerf");
            if (perf) { Debug.Log(ArenaProbe.MemoryLine("scene loaded")); ArenaProbe.InstallLoopTimers(); }
            while (target <= 0 || done < target)
            {
                if (File.Exists(stopPath)) { state = "stopped"; break; }
                if (Seeded) { k = Claim(); if (k < 0) break; }
                else { if (total > 0 && PoolTaken() >= total) break; k = done; }
                // Reload the same templates as a worker's first battle. An unseeded run can still keep its chosen
                // terrain data between rounds; its offset, world objects and ships are created in the new scene.
                double tTurn = Time.realtimeSinceStartupAsDouble, tScene = tTurn;   // -arenaPerf: where the time between battles goes
                if (freshScene && playedHere > 0)
                {
                    state = "scene";
                    bool reuseMap = !openSea && mapSeed == 0 && (mapEvery <= 0 || sinceMap + 1 < mapEvery);
                    var installMap = reuseMap && islands != null ? islands.CurrentForNewScene() : null;
                    // The game's clock stands still from here to the battle, and the battle clock starts at 0: the scene
                    // wakes at second 0 of the battle clock, as a copy just started wakes at Time.time 0
                    Core.GameTime.Hold(this);
                    Core.BattleRng.Rebase();
                    // what lives in statics past the scene: broadside ids and tables
                    CannonballSystem.ForgetVolleyIds();
                    ShipAI.ForgetSession();
                    // the new scene's islands do not begin a random map of their own: this battle's is begun below
                    World.IslandMap.HoldFirstMap = true;
                    var load = UnityEngine.SceneManagement.SceneManager.LoadSceneAsync(UnityEngine.SceneManagement.SceneManager.GetActiveScene().buildIndex);
                    while ((load != null && !load.isDone) || World.WorldSceneLoader.Pending) yield return null;
                    World.IslandMap.HoldFirstMap = false;
                    window = null;
                    double wait = Time.realtimeSinceStartupAsDouble + 120.0;
                    while (window == null && Time.realtimeSinceStartupAsDouble < wait)
                    {
                        yield return null;
                        window = FindFirstObjectByType<UI.ShipSelectWindow>();
                    }
                    if (window == null || window.battle == null) { Debug.LogError("[Arena] the scene loaded anew has no ship choice window"); Application.Quit(2); yield break; }
                    yield return null;   // its Start has run
                    battle = window.battle;
                    window.enabled = false;
                    foreach (var e in window.ships) { _ = e.player; _ = e.enemy1; _ = e.enemy2; _ = e.ally; e.Hide(); }
                    if (!view)
                    {
                        foreach (var cam in FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None)) cam.enabled = false;
                        QuietVisuals();
                    }
                    battle.arena = true;
                    battle.arenaView = view;
                    battle.timeLimit = timeLimit;
                    battle.randomWind = true;
                    islands = World.IslandMap.Instance;
                    if (islands != null) { islands.newMapEachBattle = false; islands.openRadius = ArgF("-arenaOpenRadius", 220f); }
                    if (islands != null) installMap?.Invoke(islands);
                    firstMap = installMap == null;
                    tScene = Time.realtimeSinceStartupAsDouble;
                }
                playedHere++;
                // ---------------- the map
                Core.GameTime.Hold(this);
                state = "map";
                // the others count this battle as taken from now on; not before the first battle: arena.ps1 starts
                // the next wave of copies when status.json appears, i.e. when this copy has loaded and made its map
                if (total > 0 && File.Exists(statusPath)) Status(true);
                if (islands != null && openSea) islands.SetNextOpenSea(true);   // M21.1.1: no map at all
                else if (islands != null && mapSeed != 0)
                {
                    // M20.10: battle k's own place on its map; the map № k mod mapPool of the run's pool (issue 96: making a
                    // map cost ≈ 22 processor seconds a battle, the battle itself ≈ 13), or a new one every battle with
                    // no pool (-arenaMapEvery is not used). Map № j is the map battle j had before the pool
                    int want = Mix(mapSeed, mapPool > 0 ? k % mapPool : k, 2) & 0x7FFFFFFF | 1;
                    islands.SetNextSeed(want);
                    islands.spotSeed = (ulong)(uint)Mix(mapSeed, k, 3) << 32 | (uint)Mix(mapSeed, k, 4) | 1UL;
                    while (islands.NextMap == null && !islands.NextFailed) yield return null;
                    mapFailed = islands.NextFailed;   // the battle goes on the map before; the index says so, pair leaves it out
                    if (mapFailed) Debug.LogWarning($"[Arena] battle {k}: map seed {want} failed to build; fought on the map before");
                    islands.UseNext();
                    if (perf) Debug.Log(ArenaProbe.MemoryLine("map set"));
                }
                else if (islands != null && (firstMap || mapEvery > 0 && ++sinceMap >= mapEvery))
                {
                    sinceMap = 0; firstMap = false;
                    islands.EnsureNext();
                    while (islands.NextMap == null && !islands.NextFailed) yield return null;
                    islands.UseNext();
                    if (perf) Debug.Log(ArenaProbe.MemoryLine("map set"));
                }
                if (!view) QuietVisuals();
                double tMap = Time.realtimeSinceStartupAsDouble;
                // ---------------- who fights
                var ships = window.ships;
                foreach (var e in ships)
                {
                    if (e.enemy1 != null) e.enemy1.gameObject.SetActive(false);
                    if (e.enemy2 != null) e.enemy2.gameObject.SetActive(false);
                    if (e.ally != null) e.ally.gameObject.SetActive(false);
                }
                // M20.10: with the bot seed every draw of the battle's sides comes from (botSeed, k), each part from its
                // own generator and always the same number of draws, so one part never shifts another
                System.Random root = botSeed != 0 ? new System.Random(Mix(botSeed, k, 1)) : null;
                // rFixes the sixth and last: a new part at the end never changes the parts before (runs before the fixes stay comparable)
                System.Random rShips = Sub(root), rLevels = Sub(root), rOwnCaptain = Sub(root), rFoeCaptain = Sub(root), rStart = Sub(root), rFixes = Sub(root);
                int ia = Draw(rShips, ships.Length), ib = Draw(rShips, ships.Length);
                float pairAt = Draw01(rShips), sideAt = Draw01(rShips), heading = Draw01(rShips) * 360f;
                PickPair(ships, ref ia, ref ib, pairAt, sideAt);
                ArenaScenarios.Current?.Stage(battle, ships, ref ia, ref ib, rStart, k, !string.IsNullOrEmpty(pairs));   // M20.13
                var own = ships[ia].ally;
                var foe = ships[ib].enemy1;
                if (own == null || foe == null)
                {
                    Debug.LogError($"[Arena] {ships[ia].title} has no ally copy or {ships[ib].title} no enemy copy in the scene");
                    Application.Quit(2);
                    yield break;
                }
                var hull = own.GetComponent<ShipHull>();
                own.transform.SetPositionAndRotation(new Vector3(0f, hull != null ? -hull.waterlineY : own.transform.position.y, 0f),
                                                     Quaternion.Euler(0f, heading, 0f));
                battle.player = own.GetComponent<ShipTeam>();
                battle.enemies = new[] { foe, null };
                battle.ally = null;
                battle.ownCaptain = battle.enemyCaptain = null;   // new random captains, both (drawn by the ships)
                if (root != null) { battle.ownCaptain = CaptainLibrary.Random(rOwnCaptain, true); battle.enemyCaptain = CaptainLibrary.Random(rFoeCaptain, true); }
                ArenaScenarios.Current?.Captains(battle);   // M20.13: a scenario that wants one axis of A's captain sets it (on a copy)
                battle.startRng = rStart;
                battle.weatherSeed = weatherSeed != 0 ? Mix(weatherSeed, k, 5) & 0xFFFFFF | 1 : 0;   // < 2^24, as WeatherSystem's own
                battle.ownDifficulty = Level(rLevels);
                battle.enemyDifficulty = Level(rLevels);
                DrawFixes(rFixes, out own.fixes, out foe.fixes);
                battle.battleTime = null; battle.battleState = null; battle.battleClouds = null; battle.battlePrecipitation = null;
                // The start (distance, bearing, heading) is drawn by BattleManager.Begin, as in the game (M11.4, 2026-12-11; was 300-800 m here)
                if (view && window.shipCamera != null) { window.shipCamera.target = own.transform; window.shipCamera.SnapToConfigured(); }
                Core.GameTime.Release(this);

                // ---------------- the battle
                state = "battle";
                battleRealStart = Time.realtimeSinceStartupAsDouble;
                a = new Side { ai = own, cls = ships[ia].title };
                b = new Side { ai = foe, cls = ships[ib].title };
                volleyBy.Clear(); volleyTags.Clear();
                BeginRolls();
                // M20.12: the wind the ships wake in (before the battle's weather sets its own) — its noise offset from the
                // wind object's name, not its instance id, which differs in a scene loaded anew
                if (rollSeed != 0 && WindSystem.Instance != null) WindSystem.Instance.RestartClock();
                if (!battle.Begin(BattleManager.BattleMode.Duel))
                {
                    Debug.LogError($"[Arena] battle {k}: invalid start");
                    Application.Quit(2);
                    yield break;
                }
                // M20.12 (the ships wake in Begin, ShipBuoyancy.Setup; this is for those awake already): nothing is drawn, so the hulls need no smoothing between physics steps — and the smoothed pose the
                // logic reads in Update depends on how far the game clock is ahead of the physics clock, which drifts with
                // the copy's age (0.999999 of a step in a copy just started, 0.996 after one battle): the twins' aim
                // differed in the sixth digit from second 1
                if (rollSeed != 0 && !view)
                    foreach (var ai in new[] { own, foe })
                        if (ai.TryGetComponent<Rigidbody>(out var body)) body.interpolation = RigidbodyInterpolation.None;
                a.team = own.Team; b.team = foe.Team;
                ArenaScenarios.Current?.Staged(own, foe);   // M20.13: the wind, the ground
                if (Has("-arenaStateDump")) ArenaStateDump.Write(Path.Combine(workerDir, "dumps", $"dump_{k}.txt"), own.gameObject, foe.gameObject);   // M20.12: what the battle before left behind
                Header();
                while (BattleManager.Loading) yield return null;
                double tLoaded = Time.realtimeSinceStartupAsDouble;
                if (!view && !World.IslandMap.LogicOnly) { }   // the card's mode: the ships stay as they are
                else if (!view) { HideShip(own); HideShip(foe); }
                if (World.IslandMap.KeepFine && islands != null && done == doneAtStart) Debug.Log("[Arena] map check: " + islands.CheckFine(20000));
                if (perf && done == doneAtStart) { Debug.Log(ArenaProbe.MemoryLine("first battle begins")); ArenaProbe.Reset(); }
                float began = Core.BattleRng.Time;   // the battle clock with the roll seed (M20.12), else Time.time
                nextSample = 0f;
                bool aborted = false;
                int dbgFrame = 0;   // -arenaStateDump: the state after loading and at battle frames 1-3, 10, 50 too (where the twins part)
                if (Has("-arenaStateDump")) ArenaStateDump.Write(Path.Combine(workerDir, "dumps", $"dump_{k}_f0.txt"), own.gameObject, foe.gameObject);
                if (Has("-arenaStateDump")) Debug.Log($"[Arena] clock: battle {k} begins with the game clock {(Time.timeAsDouble - Time.fixedTimeAsDouble) / Time.fixedDeltaTime:F6} steps ahead of physics, scale {Time.timeScale}");
                while (battle.Outcome == 0)
                {
                    yield return null;
                    dbgFrame++;
                    if (Has("-arenaStateDump") && (dbgFrame <= 3 || dbgFrame == 10 || dbgFrame == 50))
                        ArenaStateDump.Write(Path.Combine(workerDir, "dumps", $"dump_{k}_f{dbgFrame}.txt"), own.gameObject, foe.gameObject);
                    Sample();
                    ArenaScenarios.Current?.Tick();
                    Status(false);
                    if (Time.frameCount % 200 == 0 && File.Exists(stopPath)) { state = "stopped"; break; }
                    if (Time.realtimeSinceStartupAsDouble - battleRealStart > 1800.0) { aborted = true; break; }   // something hung
                }
                if (state == "stopped") { EndRolls(); break; }
                int outcome = battle.Outcome;
                float dur = Core.BattleRng.Time - began;
                // the balls still in the air land, their results are written
                float until = Core.BattleRng.Time + 8f;
                while (Core.BattleRng.Time < until && !aborted) yield return null;
                ManoeuvreWatch.CloseAll();
                WriteIndex(outcome, dur, aborted);
                EndRolls();   // after the index line: it reads BattleRng.PerturbedAt
                if (Seeded) MarkDone(new[] { k });
                gameSeconds += Core.BattleRng.Time - began;
                done++;
                state = "next";   // not "battle": the pool (PoolTaken) must not count a fight this copy may not start
                Status(true);
                if (perf)
                {
                    double tEnd = Time.realtimeSinceStartupAsDouble;
                    Debug.Log($"[Arena] perf: battle {k} turn-round — scene {tScene - tTurn:F2} s, map {tMap - tScene:F2} s, sides {battleRealStart - tMap:F2} s, " +
                              $"begin and loading {tLoaded - battleRealStart:F2} s, battle {tEnd - tLoaded:F2} s ({gameSeconds:F0} game s in all)");
                }
            }
            if (perf) { PerfLine(); Debug.Log(ArenaProbe.LoopLine()); Debug.Log(ArenaProbe.MemoryLine("end")); }
            // the record of a battle cut short is dropped by the next start (Resume); this one's file is closed by OnDisable
            if (state != "stopped") state = "done";   // 2026-12-11: was left "battle" after the last one
            Status(true);
            Debug.Log($"[Arena] worker {worker}: {state}, {done} battles in the index ({done - doneAtStart} this run)");
            Application.Quit(0);
        }

        /// <summary>
        /// M20.8: nobody looks at the ship, so its renderers are switched off (the engine no longer follows hundreds of
        /// moving parts for a picture that is not drawn) — after the ship has woken and built itself, and except the
        /// sails' own: a ball's flight is tested against their world boxes (ShipSails.RaycastSails). Hits, collisions and
        /// buoyancy read colliders, hit zones and the hull's numbers, not renderers.
        /// </summary>
        static void HideShip(ShipAI ship)
        {
            if (ship == null) return;
            var sails = ship.GetComponentInChildren<ShipSails>(true);
            foreach (var r in ship.GetComponentsInChildren<Renderer>(true))
                if (r.enabled && (sails == null || !sails.IsSailRenderer(r))) r.enabled = false;
        }

        int perfFrame0; double perfReal0;

        /// <summary>-arenaPerf: where a frame's time went, by the game's own timers (PerfTimer), ms a frame — to find what to cut.</summary>
        void PerfLine()
        {
            int frames = Mathf.Max(Time.frameCount - perfFrame0, 1);
            double real = (Time.realtimeSinceStartupAsDouble - perfReal0) * 1000.0;
            var list = new List<KeyValuePair<string, Core.PerfTimer.Section>>(Core.PerfTimer.sections);
            list.Sort((x, y) => y.Value.ticks.CompareTo(x.Value.ticks));
            Debug.Log($"[Arena] sea: worked out {SailingGame.Ocean.OceanFFT.Sims} times, its heights reached the hulls {SailingGame.Ocean.OceanFFT.Readbacks} times in {frames} frames " +
                      $"(every {(float)frames / Mathf.Max(SailingGame.Ocean.OceanFFT.Readbacks, 1):F1} frames)");
            if (ShipAI.VerifySweep) Debug.Log($"[Arena] balls check: {CannonballSystem.FarChecks} ships left out as too far, {CannonballSystem.FarMet} would have been met");
            if (ShipAI.VerifySweep) Debug.Log($"[Arena] shore check: {ShipAI.ShoreChecks} answers by blocks compared with cell by cell, {ShipAI.ShoreMismatches} differ; " +
                                                  $"plan check: {ShipAI.PlanChecks} values read once compared with the same read afresh, {ShipAI.PlanMismatches} differ");
            var s = new StringBuilder($"[Arena] perf: {frames} frames, {real / frames:F3} ms a frame in all;");
            foreach (var kv in list)
                s.Append($" {kv.Key} {kv.Value.ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / frames:F3}");
            Debug.Log(s.ToString());
        }


        /// <summary>
        /// -arenaPairs (2026-12-11, the user: while balance and behaviour are being fixed, test ships against their own
        /// kind — three ships of very different strength drown the captains' effect): "mirror", or "A-B,C-D" pairs.
        /// </summary>
        void PickPair(UI.ShipSelectWindow.Entry[] ships, ref int ia, ref int ib, float pairAt, float sideAt)
        {
            if (string.IsNullOrEmpty(pairs)) return;
            if (pairs.Equals("mirror", System.StringComparison.OrdinalIgnoreCase)) { ib = ia; return; }
            var list = pairs.Split(',');
            var pair = list[Mathf.Min((int)(pairAt * list.Length), list.Length - 1)].Split('-');
            if (pair.Length != 2) { Debug.LogWarning($"[Arena] -arenaPairs: \"{pairs}\" — a pair is two names with '-'"); return; }
            int a = FindShip(ships, pair[0].Trim()), b = FindShip(ships, pair[1].Trim());
            if (a < 0 || b < 0) { Debug.LogWarning($"[Arena] -arenaPairs: no ship called \"{(a < 0 ? pair[0] : pair[1])}\""); return; }
            if (sideAt < 0.5f) { ia = a; ib = b; } else { ia = b; ib = a; }
        }

        static int FindShip(UI.ShipSelectWindow.Entry[] ships, string word)
        {
            for (int i = 0; i < ships.Length; i++)
            {
                string t = ships[i].title ?? "";
                bool frigate = t.IndexOf("Фрегат", System.StringComparison.OrdinalIgnoreCase) >= 0;
                if (word.Equals("Frigate", System.StringComparison.OrdinalIgnoreCase) ? frigate : t.IndexOf(word, System.StringComparison.OrdinalIgnoreCase) >= 0) return i;
            }
            return -1;
        }

        AIDifficulty Level(System.Random r)
        {
            var levels = battle.difficulties;
            if (levels == null || levels.Length == 0) return null;
            int drawn = Draw(r, levels.Length);   // drawn even when the level is fixed: the same draws every battle
            if (fixedLevel.Length > 0)
                foreach (var l in levels) if (l != null && string.Equals(l.name, fixedLevel, System.StringComparison.OrdinalIgnoreCase)) return l;
            return levels[drawn];
        }

        /// <summary>
        /// M20.11: each side's fixes on trial. One draw for every value of ShipAI.Fix, side A's then side B's, in every battle
        /// whatever the keys ask: adding a fix to the mix never changes the sets of the others.
        /// </summary>
        void DrawFixes(System.Random r, out ShipAI.Fix fa, out ShipAI.Fix fb)
        {
            var values = ShipAI.FixValues();
            fa = fb = fixAll;
            foreach (var v in values) if (Draw01(r) < 0.5f && (fixMix & v) != 0) fa |= v;
            foreach (var v in values) if (Draw01(r) < 0.5f && (fixMix & v) != 0) fb |= v;
            if (fixSides != ShipAI.Fix.None) { if (k % 2 == 0) fa |= fixSides; else fb |= fixSides; }
        }

        static string FixJson(ShipAI.Fix f)
        {
            var s = new StringBuilder("[");
            foreach (var v in ShipAI.FixValues()) if ((f & v) != 0) s.Append(s.Length > 1 ? "," : "").Append('"').Append(v).Append('"');
            return s.Append(']').ToString();
        }

        // ------------------------------------------------------------------ seeds (M20.10)

        /// <summary>A number from (seed, battle, part): splitmix64, so neighbouring battles and parts are unrelated.</summary>
        static int Mix(int seed, int battleNo, int part)
        {
            ulong x = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)battleNo * 0xC2B2AE3D27D4EB4FUL ^ (ulong)(uint)part * 0x165667B19E3779F9UL;
            x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9UL;
            x = (x ^ (x >> 27)) * 0x94D049BB133111EBUL;
            x ^= x >> 31;
            return (int)(uint)x;
        }

        /// <summary>
        /// M20.12 (issue 96): with the roll seed, battle k's throws come from (rollSeed, k) — parts 7 and 8 make the 64-bit
        /// seed of Core.BattleRng, which also starts the battle's own clock (BattleRng.Time / Frame: the sea, the sails).
        /// Called in the same frame as BattleManager.Begin, before it wakes the ships and draws the weather. Nothing
        /// without the roll seed.
        /// </summary>
        void BeginRolls()
        {
            if (rollSeed == 0) return;
            Core.BattleRng.Begin((ulong)(uint)Mix(rollSeed, k, 7) << 32 | (uint)Mix(rollSeed, k, 8));
            // A safety net, arena-only and only with the roll seed (the game never seeds UnityEngine.Random): a throw not
            // yet moved to BattleRng still starts from the same state in battle k of every run, whatever this copy played
            // before. It is not common random numbers (one extra draw shifts every later one) — only fewer differences
            Random.InitState(Mix(rollSeed, k, 9));
        }

        /// <summary>The battle's throws end (after its index line); UnityEngine.Random back to a fresh state, as Start set it.</summary>
        void EndRolls()
        {
            if (rollSeed == 0) return;
            Core.BattleRng.End();
            Random.InitState(unchecked(System.DateTime.Now.Ticks.GetHashCode() * 31 + worker * 7919 + Me));
        }

        /// <summary>A part's own generator from the battle's (null without the bot seed: UnityEngine.Random as before).</summary>
        static System.Random Sub(System.Random root) => root != null ? new System.Random(root.Next()) : null;
        static int Draw(System.Random r, int n) => r != null ? r.Next(n) : Random.Range(0, n);
        static float Draw01(System.Random r) => r != null ? (float)r.NextDouble() : Random.value;

        static readonly System.Text.RegularExpressions.Regex NRx = new System.Text.RegularExpressions.Regex("\"n\":(\\d+)");

        /// <summary>
        /// The next battle number nobody has taken: k.claim made with CreateNew for k = 0, 1, 2… (made at most once in
        /// Windows: two copies never get the same k). A claim of a battle that never finished (its copy is gone: killed,
        /// stopped) is taken over. -1: the run's -arenaTotal battles are all taken.
        /// </summary>
        int Claim()
        {
            // Claims left by a copy that is gone: once from 0 when this copy starts, and again when no new number is left
            if (!swept) { swept = true; int old = Sweep(); if (old >= 0) return old; }
            for (int n = nextTry; total <= 0 || n < total; n++)
                if (TryClaim(n)) { nextTry = n + 1; return n; }
            nextTry = total;
            return Sweep();
        }

        /// <summary>From 0 up to the first number nobody has claimed: a claim not done whose copy is gone is taken over.</summary>
        int Sweep()
        {
            for (int n = 0; total <= 0 || n < total; n++)
            {
                string path = ClaimPath(n);
                if (!File.Exists(path)) { if (n >= nextTry) break; continue; }
                if (TakeOver(path) && TryClaim(n)) return n;
            }
            return -1;
        }

        /// <summary>claims/012/12345.claim: a thousand to a folder (a run of 100 000 battles is not 100 000 files in one).</summary>
        string ClaimPath(int n) => Path.Combine(claimsDir, (n / 1000).ToString("D3", CultureInfo.InvariantCulture), n + ".claim");

        bool TryClaim(int n)
        {
            string path = ClaimPath(n);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                using (var w = new StreamWriter(f, new UTF8Encoding(false)))
                    w.Write($"{Me} {MeStarted} {worker} {System.DateTime.Now:yyyy-MM-ddTHH:mm:ss}");
                return true;
            }
            catch (IOException) { return false; }
        }

        /// <summary>Removes a claim whose battle never finished and whose copy is gone; true if removed.</summary>
        static bool TakeOver(string path)
        {
            string text;
            try { text = File.ReadAllText(path); } catch (IOException) { return false; } catch (System.UnauthorizedAccessException) { return false; }
            if (text.StartsWith("done") || text.Length == 0) return false;   // empty: being written this moment
            var parts = text.Split(' ');
            if (!int.TryParse(parts[0], out int pid)) return false;
            long started = parts.Length > 1 && long.TryParse(parts[1], out long st) ? st : 0;
            if (Alive(pid, started)) return false;
            // Moved aside first: of two copies taking it over at once only one moves it
            string aside = path + "." + Me + ".old";
            try { File.Move(path, aside); } catch (IOException) { return false; }
            try
            {
                if (File.ReadAllText(aside) != text) { File.Move(aside, path); return false; }   // a fresh claim moved by mistake: back
                File.Delete(aside);
            }
            catch (IOException) { return false; }
            Debug.Log($"[Arena] battle {Path.GetFileNameWithoutExtension(path)}: its copy (process {pid}) is gone, the battle is played again");
            return true;
        }

        /// <summary>The claim's copy still runs: the same PID and the same start time (Windows gives a dead copy's PID to new processes).</summary>
        static bool Alive(int pid, long started)
        {
            long now = Started(pid);
            return now != 0 && (started == 0 || now == started);
        }

        /// <summary>The battles are in the index: their claims say "done" and are never taken over.</summary>
        void MarkDone(IEnumerable<int> numbers)
        {
            foreach (int n in numbers)
                try
                {
                    string path = ClaimPath(n);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, $"done {worker}");
                }
                catch (IOException) { }
        }

        // ------------------------------------------------------------------ what each side did

        class Side
        {
            public ShipAI ai; public ShipTeam team; public string cls;
            public readonly int[] volleys = new int[3], gunsFired = new int[3], hits = new int[3], crewKilled = new int[3];
            /// <summary>Balls (pellets of grape) that struck her at least once. hits counts every blow: a ball through a
            /// sail and then the side, or in at one side and out at the other, is several.</summary>
            public readonly int[] balls = new int[3];
            public readonly HashSet<int> ballsSeen = new HashSet<int>();
            public readonly float[] hpDealt = new float[3], volleyDist = new float[3];
            public int gunsKnocked, mastsFelled, rams, rammed, collisions, shoreHits, shoals, probes, firesMax;
            public int tacks, wears, turns, abouts, sailcuts, letPass;
            public float collHpLost, collHpDealt, shoreHp, shoalHp, shoalSec, shoalSince = -1f;
            public float sumSail, sumSpeed, maxSpeed, sumDist, minDist = float.MaxValue, windward, heelMax, bowBuriedMax, waveMin, waveMax, twaStart;
            public int samples; public bool magazine;
            public readonly Dictionary<string, float> modes = new Dictionary<string, float>();
            public readonly Dictionary<string, Vector2> moves = new Dictionary<string, Vector2>();   // move → (times, sum of scores)
            /// <summary>Broadsides by the situation they were fired in (M20.5): volleys, guns, balls that struck, hull HP, men.</summary>
            public readonly Dictionary<string, float[]> sit = new Dictionary<string, float[]>();
            public int rakedHits, rakedStern, rakedBow;
            public float[] Sit(string tag) { if (!sit.TryGetValue(tag, out var v)) sit[tag] = v = new float[5]; return v; }
        }

        Side a, b;
        readonly Dictionary<int, Side> volleyBy = new Dictionary<int, Side>();
        float nextSample;

        Side Of(ShipTeam t) => t == null ? null : a != null && a.team == t ? a : b != null && b.team == t ? b : null;
        Side Of(Component c) => c == null ? null : Of(c.GetComponent<ShipTeam>());
        Side Other(Side s) => s == a ? b : a;

        void OnVolley(ShipCannons cannons, Broadside side, int volley, int guns, AmmoType ammo)
        {
            var s = Of(cannons);
            if (s == null) return;
            int k = ammo != null ? Mathf.Clamp((int)ammo.kind, 0, 2) : 0;
            s.volleys[k]++; s.gunsFired[k] += guns;
            var o = Other(s);
            if (o != null && o.team != null) s.volleyDist[k] += Vector3.Distance(s.team.transform.position, o.team.transform.position);
            if (volley != 0) volleyBy[volley] = s;
            if (o == null || o.team == null || o.team.Damage == null) return;
            // The situation of this broadside, for the tables: is a stern rake, a T across a dismasted ship, grape into
            // an opened hull, a target turning away really worth more or less than a plain broadside?
            var tags = new List<string>();
            var od = o.team.Damage;
            if (k == 0)
            {
                tags.Add("any");
                Vector3 herBow = o.team.Helm != null ? o.team.Helm.Bow : o.team.transform.forward, toUs = s.team.transform.position - o.team.transform.position;
                herBow.y = 0f; toUs.y = 0f;
                float aspect = Vector3.Angle(herBow, toUs);
                bool rake = aspect < 30f || aspect > 150f;
                tags.Add(aspect < 30f ? "bowRake" : aspect > 150f ? "sternRake" : "beam");
                if (od.FallenMasts > 0) { tags.Add("vsDismasted"); if (rake) tags.Add("rakeDismasted"); }
                if (o.team.Body != null && Mathf.Abs(o.team.Body.angularVelocity.y) * Mathf.Rad2Deg > 3f) tags.Add("vsTurning");
                if (o.ai != null && o.ai.CurrentMode == ShipAI.Mode.Evade) tags.Add("vsEvading");
                if (s.ai != null && s.ai.CurrentMode == ShipAI.Mode.Rake) tags.Add("fromRakeMode");
            }
            else if (k == 2)
            {
                tags.Add("grapeAny");
                tags.Add(od.HullHealth < 0.7f ? "grapeHullOpen" : "grapeHullWhole");
            }
            else tags.Add(od.FallenMasts > 0 ? "chainDismasted" : "chainRigWhole");
            foreach (var t in tags) { var v = s.Sit(t); v[0]++; v[1] += guns; }
            if (volley != 0) volleyTags[volley] = tags;
        }

        readonly Dictionary<int, List<string>> volleyTags = new Dictionary<int, List<string>>();

        void OnHit(ShipDamage ship, CannonballSystem.ShipHit h, int crew, float hp, int guns, int masts)
        {
            if (!volleyBy.TryGetValue(h.volley, out var s) || Of(ship) == s) return;
            int k = h.ammo != null ? Mathf.Clamp((int)h.ammo.kind, 0, 2) : 0;
            bool newBall = h.ball == 0 || s.ballsSeen.Add(h.ball);
            if (newBall) s.balls[k]++;
            if (volleyTags.TryGetValue(h.volley, out var tags))
                foreach (var t in tags) { var v = s.Sit(t); if (newBall) v[2]++; v[3] += hp; v[4] += crew; }
            var loc = ship.LastHit.loc;
            if (loc.raked && newBall)
            {
                s.rakedHits++;
                if (loc.section == HitLocation.Section.Stern) s.rakedStern++; else if (loc.section == HitLocation.Section.Bow) s.rakedBow++;
            }
            s.hits[k]++; s.crewKilled[k] += crew; s.hpDealt[k] += hp; s.gunsKnocked += guns; s.mastsFelled += masts;
        }

        void OnMagazine(ShipDamage ship, Vector3 at) { var s = Of(ship); if (s != null) s.magazine = true; }

        void OnCollided(ShipCollisions.Impact i)
        {
            Side s = Of(i.striker), t = Of(i.struck);
            if (s != null) { s.collisions++; s.collHpLost += i.toStriker.hp; s.collHpDealt += i.toStruck.hp; if (i.kind == ShipCollisions.Kind.Ram) s.rams++; }
            if (t != null) { t.collisions++; t.collHpLost += i.toStruck.hp; t.collHpDealt += i.toStriker.hp; if (i.kind == ShipCollisions.Kind.Ram) t.rammed++; }
        }

        void OnShore(ShipCollisions.ShoreImpact i) { var s = Of(i.ship); if (s != null) { s.shoreHits++; s.shoreHp += i.damage.hp; } }

        void OnShoal(ShipCollisions.ShoalEvent e)
        {
            var s = Of(e.ship);
            if (s == null) return;
            if (e.on) { s.shoals++; s.shoalSince = Core.BattleRng.Time; }
            else if (s.shoalSince >= 0f) { s.shoalHp += e.hp; s.shoalSec += Core.BattleRng.Time - s.shoalSince; s.shoalSince = -1f; }   // an "off" left over from the battle before is not ours
        }

        void OnMove(ShipTeam ship, bool player, string move, float dist, float score, float usual, string verdict)
        {
            var s = Of(ship);
            if (s == null) return;
            s.moves.TryGetValue(move, out var v);
            s.moves[move] = v + new Vector2(1f, score);
        }

        void OnLetPass(ShipTeam ship) { var s = Of(ship); if (s != null) s.letPass++; }

        void OnManoeuvre(ShipTeam ship, string kind, float deg, float dur)
        {
            var s = Of(ship);
            if (s == null) return;
            if (kind == "tack") s.tacks++; else if (kind == "wear") s.wears++; else if (kind == "turn") s.turns++; else if (kind == "sailcut") s.sailcuts++;
            if (Mathf.Abs(deg) >= 150f) s.abouts++;
        }

        void OnProbed(ShipAI ai, string move) { var s = Of(ai); if (s != null) s.probes++; }

        /// <summary>Once a second of game time: what cannot be counted from events (modes, sail, speed, distance, the sea).</summary>
        void Sample()
        {
            if (Core.BattleRng.Time < nextSample || a == null || b == null) return;
            nextSample = Core.BattleRng.Time + 1f;
            var wind = WindSystem.Instance;
            foreach (var s in new[] { a, b })
            {
                var t = s.team; var o = Other(s).team;
                if (t == null || !t.isActiveAndEnabled || t.Helm == null) continue;
                s.samples++;
                string m = s.ai.CurrentMode.ToString();
                s.modes[m] = s.modes.TryGetValue(m, out float sec) ? sec + 1f : 1f;
                s.sumSail += t.Helm.SailSet; s.sumSpeed += t.Helm.Speed; s.maxSpeed = Mathf.Max(s.maxSpeed, t.Helm.Speed);
                float sign = t.Hull != null ? t.Hull.bowSign : 1f;
                s.heelMax = Mathf.Max(s.heelMax, Mathf.Abs(Mathf.Asin(Mathf.Clamp((t.transform.right * sign).y, -1f, 1f)) * Mathf.Rad2Deg));
                var fl = t.GetComponent<ShipBuoyancy>();
                if (fl != null)
                {
                    s.bowBuriedMax = Mathf.Max(s.bowBuriedMax, fl.BowBuried);
                    s.waveMin = Mathf.Min(s.waveMin, fl.WaveAcceleration); s.waveMax = Mathf.Max(s.waveMax, fl.WaveAcceleration);
                }
                var fire = t.GetComponent<ShipFire>();
                if (fire != null) s.firesMax = Mathf.Max(s.firesMax, fire.Count);
                if (o != null)
                {
                    Vector3 to = o.transform.position - t.transform.position; to.y = 0f;
                    float d = to.magnitude;
                    s.sumDist += d; s.minDist = Mathf.Min(s.minDist, d);
                    if (wind != null && Vector3.Dot(to, wind.DirectionVector) > 0f) s.windward += 1f;   // the wind blows from us to her
                }
            }
        }

        // ------------------------------------------------------------------ the files

        readonly StringBuilder sb = new StringBuilder(4096);

        static string Esc(string v) => (v ?? "").Replace("\\", "/").Replace("\"", "'").Replace('\n', ' ').Replace('\r', ' ');
        static string F(float v) => float.IsFinite(v) ? v.ToString("0.###", CultureInfo.InvariantCulture) : "null";
        static string Arr(int[] v) => $"[{v[0]},{v[1]},{v[2]}]";
        static string Arr(float[] v) => $"[{F(v[0])},{F(v[1])},{F(v[2])}]";

        /// <summary>The run's seeds (0 = random), M20.10: battles with the same n and the same seed had the same conditions.</summary>
        string SeedsJson() => $"\"botSeed\":{botSeed},\"weatherSeedRun\":{weatherSeed},\"mapSeedRun\":{mapSeed},\"mapPool\":{mapPool},\"rollSeed\":{rollSeed},\"perturb\":{F(perturb)},\"knowledge\":\"{BotKnowledge.LoadedHash}\"";   // knowledge: the bot's loaded knowledge file (hash), twins need the same

        /// <summary>The battle's first line of the arena's own: who fights whom, from where.</summary>
        void Header()
        {
            var wind = WindSystem.Instance;
            foreach (var s in new[] { a, b })
                s.twaStart = wind != null && s.team != null && s.team.Helm != null ? Vector3.SignedAngle(s.team.Helm.Bow, -wind.DirectionVector, Vector3.up) : 0f;
            BattleRecorder.Instance?.Raw("arena",
                $"\"n\":{k},\"worker\":{worker},\"probe\":{F(ShipAI.ProbeChance)},\"step\":{step},{SeedsJson()}," +
                $"\"a\":\"{Esc(a.ai.name)}\",\"aClass\":\"{Esc(a.cls)}\",\"aLevel\":\"{Esc(a.ai.difficulty != null ? a.ai.difficulty.name : "?")}\",\"aTwa\":{F(a.twaStart)}," +
                $"\"b\":\"{Esc(b.ai.name)}\",\"bClass\":\"{Esc(b.cls)}\",\"bLevel\":\"{Esc(b.ai.difficulty != null ? b.ai.difficulty.name : "?")}\",\"bTwa\":{F(b.twaStart)}," +
                $"\"startDist\":{F(battle.startDistance)},\"startBearing\":{F(battle.startBearing)},\"startTurn\":{F(battle.startTurn)}," +
                $"\"aFixes\":{FixJson(a.ai.fixes)},\"bFixes\":{FixJson(b.ai.fixes)},\"fixKey\":\"{Esc(fixKey)}\"" +
                (ArenaScenarios.Current?.HeaderJson() ?? ""));
        }

        void SideJson(string key, Side s, bool won)
        {
            var t = s.team; var d = t != null ? t.Damage : null;
            string end = d == null ? "?" : d.Exploded ? "exploded" : d.Foundering || !t.gameObject.activeInHierarchy ? "sunk"
                       : t.Struck ? "struck" : d.Unmanned ? "unmanned" : "fighting";
            if (s.shoalSince >= 0f) { s.shoalSec += Core.BattleRng.Time - s.shoalSince; s.shoalSince = -1f; }
            float n = Mathf.Max(s.samples, 1);
            sb.Append(",\"").Append(key).Append("\":{");
            sb.Append($"\"ship\":\"{Esc(s.ai.name)}\",\"class\":\"{Esc(s.cls)}\",\"level\":\"{Esc(s.ai.difficulty != null ? s.ai.difficulty.name : "?")}\"");
            sb.Append($",\"won\":{(won ? "true" : "false")},\"end\":\"{end}\",\"fixes\":{FixJson(s.ai.fixes)}");
            if (t != null && t.Struck && !string.IsNullOrEmpty(s.ai.StrikeReason)) sb.Append($",\"strikeWhy\":\"{s.ai.StrikeReason}\"");
            if (s.ai.Captain != null) sb.Append(",\"captain\":").Append(s.ai.Captain.RecordLine());
            if (d != null)
                sb.Append($",\"hp\":{F(d.HullHealth)},\"crew\":{F(d.Crew / Mathf.Max(d.crewMax, 1f))},\"rig\":{F(d.SailPower)}" +
                          $",\"flood\":{F(d.Flooding)},\"holes\":{d.UnderwaterHoles},\"mastsDown\":{d.FallenMasts},\"hpMax\":{F(d.hullHPMax)},\"crewMax\":{F(d.crewMax)}");
            sb.Append($",\"firesMax\":{s.firesMax},\"magazine\":{(s.magazine ? "true" : "false")}");
            sb.Append($",\"volleys\":{Arr(s.volleys)},\"gunsFired\":{Arr(s.gunsFired)},\"hits\":{Arr(s.hits)},\"balls\":{Arr(s.balls)},\"crewKilled\":{Arr(s.crewKilled)},\"hpDealt\":{Arr(s.hpDealt)}");
            sb.Append($",\"volleyDist\":[{F(s.volleyDist[0] / Mathf.Max(s.volleys[0], 1))},{F(s.volleyDist[1] / Mathf.Max(s.volleys[1], 1))},{F(s.volleyDist[2] / Mathf.Max(s.volleys[2], 1))}]");
            sb.Append($",\"gunsKnocked\":{s.gunsKnocked},\"mastsFelled\":{s.mastsFelled}");
            sb.Append($",\"rams\":{s.rams},\"rammed\":{s.rammed},\"collisions\":{s.collisions},\"collHpLost\":{F(s.collHpLost)},\"collHpDealt\":{F(s.collHpDealt)}");
            sb.Append($",\"shoreHits\":{s.shoreHits},\"shoreHp\":{F(s.shoreHp)},\"shoals\":{s.shoals},\"shoalSec\":{F(s.shoalSec)},\"shoalHp\":{F(s.shoalHp)}");
            sb.Append($",\"tacks\":{s.tacks},\"wears\":{s.wears},\"turns\":{s.turns},\"abouts\":{s.abouts},\"sailcuts\":{s.sailcuts},\"letPass\":{s.letPass},\"probes\":{s.probes}");
            sb.Append($",\"rakedHits\":{s.rakedHits},\"rakedStern\":{s.rakedStern},\"rakedBow\":{s.rakedBow},\"sit\":{{");
            bool firstSit = true;
            foreach (var kv in s.sit)
            {
                sb.Append($"{(firstSit ? "" : ",")}\"{kv.Key}\":[{F(kv.Value[0])},{F(kv.Value[1])},{F(kv.Value[2])},{F(kv.Value[3])},{F(kv.Value[4])}]");
                firstSit = false;
            }
            sb.Append("}");
            sb.Append($",\"avgSail\":{F(s.sumSail / n)},\"avgSpeed\":{F(s.sumSpeed / n)},\"maxSpeed\":{F(s.maxSpeed)},\"avgDist\":{F(s.sumDist / n)}" +
                      $",\"minDist\":{F(s.minDist == float.MaxValue ? 0f : s.minDist)},\"windward\":{F(s.windward / n)},\"twaStart\":{F(s.twaStart)}");
            sb.Append($",\"heelMax\":{F(s.heelMax)},\"bowBuriedMax\":{F(s.bowBuriedMax)},\"waveAccelMin\":{F(s.waveMin)},\"waveAccelMax\":{F(s.waveMax)}");
            sb.Append(",\"modes\":{");
            bool first = true;
            foreach (var kv in s.modes) { sb.Append(first ? "" : ",").Append($"\"{kv.Key}\":{F(kv.Value)}"); first = false; }
            sb.Append("},\"moves\":{");
            first = true;
            foreach (var kv in s.moves) { sb.Append(first ? "" : ",").Append($"\"{Esc(kv.Key)}\":[{F(kv.Value.x)},{F(kv.Value.y)}]"); first = false; }
            sb.Append("}}");
        }

        /// <summary>The battle's line of totals: appended and flushed at once, so a kill right after loses nothing.</summary>
        void WriteIndex(int outcome, float dur, bool aborted)
        {
            var rec = BattleRecorder.Instance;
            string id = rec != null ? rec.CurrentId : null;
            if (string.IsNullOrEmpty(id)) id = $"norecord_{System.DateTime.Now:yyyyMMdd_HHmmss}_{done}";
            string text = aborted ? "aborted" : outcome switch { 1 => "A won", -1 => "B won", 2 => "B escaped", -2 => "A escaped", 3 => "time out", 4 => "broke off", _ => "?" };
            string winner = aborted ? "" : outcome == 1 ? "A" : outcome == -1 ? "B" : "";
            var wind = WindSystem.Instance;
            var weather = SailingGame.Weather.WeatherSystem.Instance;
            var isl = World.IslandMap.Instance;
            sb.Clear();
            sb.Append($"{{\"id\":\"{id}\",\"n\":{k},{SeedsJson()},\"worker\":{worker},\"v\":{BotKnowledge.MechanicsVersion},\"wall\":\"{System.DateTime.Now:yyyy-MM-ddTHH:mm:ss}\"");
            sb.Append($",\"realSec\":{F((float)(Time.realtimeSinceStartupAsDouble - battleRealStart))},\"dur\":{F(dur)},\"outcome\":\"{text}\",\"winner\":\"{winner}\"");
            if (wind != null) sb.Append($",\"wind\":{F(wind.baseSpeed)},\"windFrom\":{F(Mathf.Repeat(wind.baseDirection + 180f, 360f))}");
            if (weather != null && weather.Selection.state != null)
                sb.Append($",\"weather\":\"{Esc(weather.Selection.state.name)}\",\"timeOfDay\":\"{Esc(weather.Selection.time != null ? weather.Selection.time.name : "")}\",\"weatherSeed\":{weather.Seed}");
            if (isl != null && isl.OpenSea) sb.Append(",\"openSea\":true");
            else if (isl != null && isl.Map != null) sb.Append($",\"mapSeed\":{isl.lastSeed},\"mapTheme\":\"{isl.Map.theme}\",\"spotFound\":{(isl.LastSpotFound ? "true" : "false")}");
            if (mapFailed) sb.Append(",\"mapFailed\":true");
            sb.Append($",\"startDist\":{F(battle.startDistance)},\"startBearing\":{F(battle.startBearing)},\"startTurn\":{F(battle.startTurn)},\"probe\":{F(ShipAI.ProbeChance)}");
            sb.Append($",\"fixKey\":\"{Esc(fixKey)}\"");
            if (ArenaScenarios.Current != null) sb.Append(ArenaScenarios.Current.IndexJson());   // M20.13
            if (rollSeed != 0)
            {
                // M20.12: the battle second ship 0's decision roll was turned over at (−1 = no trial, or no decision after it)
                float at = Core.BattleRng.On ? Core.BattleRng.PerturbedAt : -1f;
                sb.Append($",\"perturbedAt\":{F(at)}");
                if (at >= 0f) rec?.Raw("perturbed", $"\"at\":{F(at)}");
            }
            SideJson("a", a, winner == "A");
            SideJson("b", b, winner == "B");
            sb.Append('}');
            lastLine = $"{a.cls} ({a.ai.difficulty?.name}) vs {b.cls} ({b.ai.difficulty?.name}): {text} in {dur:F0} s";
            outcomes[text] = outcomes.TryGetValue(text, out int c) ? c + 1 : 1;
            using (var w = new StreamWriter(indexPath, true, new UTF8Encoding(false))) w.WriteLine(sb.ToString());
        }

        /// <summary>status.json: how far this worker is (rewritten every few seconds and after each battle).</summary>
        static readonly System.Text.RegularExpressions.Regex DoneRx = new System.Text.RegularExpressions.Regex("\"done\":(\\d+)");
        static readonly System.Text.RegularExpressions.Regex StateRx = new System.Text.RegularExpressions.Regex("\"state\":\"(\\w+)\"");

        /// <summary>
        /// -arenaTotal: battles of the whole run done or being fought — this copy's own count, plus each other copy's
        /// "done" and, if its status was written in the last 60 s and it is at a map or in a battle, the one it fights
        /// (a status left "battle" by a copy killed earlier is old and does not count). Two copies deciding at the same
        /// moment can both start the last battle: a run can end a battle or two over its number, never under.
        /// </summary>
        int PoolTaken()
        {
            int n = done;
            var fresh = System.DateTime.Now.AddSeconds(-60);
            foreach (var dir in Directory.GetDirectories(runDir, "w*"))
            {
                if (Path.GetFullPath(dir).TrimEnd('\\', '/') == Path.GetFullPath(workerDir).TrimEnd('\\', '/')) continue;
                string path = Path.Combine(dir, "status.json");
                try
                {
                    if (!File.Exists(path)) continue;
                    string txt = File.ReadAllText(path);
                    var d = DoneRx.Match(txt);
                    if (d.Success) n += int.Parse(d.Groups[1].Value, CultureInfo.InvariantCulture);
                    var st = StateRx.Match(txt);
                    if (st.Success && (st.Groups[1].Value == "battle" || st.Groups[1].Value == "map") && File.GetLastWriteTime(path) > fresh) n++;
                }
                catch (IOException) { }   // being rewritten: counted as nothing, at worst one battle over
            }
            return n;
        }

        void Status(bool now)
        {
            double t = Time.realtimeSinceStartupAsDouble;
            if (!now && t < nextStatus) return;
            nextStatus = t + 5.0;
            double real = t - sessionStart;
            int here = done - doneAtStart;
            double perBattle = here > 0 ? real / here : 0.0;
            var s = new StringBuilder(512);
            s.Append($"{{\"worker\":{worker},\"state\":\"{state}\",\"done\":{done},\"target\":{target},\"total\":{total},\"thisRun\":{here},\"errors\":{errors}");
            s.Append($",\"updated\":\"{System.DateTime.Now:yyyy-MM-ddTHH:mm:ss}\",\"realSec\":{F((float)real)},\"gameSec\":{F((float)gameSeconds)}");
            s.Append($",\"speed\":{F(real > 1.0 ? (float)(gameSeconds / real) : 0f)},\"secPerBattle\":{F((float)perBattle)}");
            s.Append($",\"battlesPerHour\":{F(perBattle > 0.0 ? (float)(3600.0 / perBattle) : 0f)}");
            s.Append($",\"etaSec\":{F(target > 0 && perBattle > 0.0 ? (float)((target - done) * perBattle) : -1f)}");
            s.Append($",\"last\":\"{Esc(lastLine)}\",\"outcomes\":{{");
            bool first = true;
            foreach (var kv in outcomes) { s.Append(first ? "" : ",").Append($"\"{kv.Key}\":{kv.Value}"); first = false; }
            s.Append("}}");
            try
            {
                string tmp = statusPath + ".tmp";
                File.WriteAllText(tmp, s.ToString(), new UTF8Encoding(false));
                if (File.Exists(statusPath)) File.Delete(statusPath);
                File.Move(tmp, statusPath);
            }
            catch (IOException) { }   // someone is reading it: the next one will do
        }
    }
}
