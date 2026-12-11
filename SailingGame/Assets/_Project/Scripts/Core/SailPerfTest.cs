using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.InputSystem;

namespace SailingGame.Core
{
    /// <summary>
    /// TEMPORARY (issue #41): what the sails cost — as they were before 2026-12-11 against now: whole, damaged three ways, on
    /// fallen masts three ways (F11, the button). The game stands, only the wind and the sails go on, all sail set on every
    /// ship; each step goes to perf.log as "[sailtest …]". Two rounds, the second the other way round; all put back after.
    /// </summary>
    public class SailPerfTest : MonoBehaviour
    {
        public static bool Running { get; private set; }

        const float Settle = 1.5f, Measure = 4f;
        // What the step shows: scene 0 whole, 1..3 damaged, 4..6 fallen masts; -1 = no sails at all
        static readonly (int scene, bool old)[] Round =
        {
            (-1, false), (0, true), (0, false), (1, true), (1, false), (2, true), (2, false), (3, true), (3, false),
            (4, true), (4, false), (5, true), (5, false), (6, true), (6, false),
        };
        static readonly string[] Names = { "whole", "damage1 light", "damage2 middling", "damage3 heavy", "fallen1 topgallants", "fallen2 topmasts", "fallen3 all masts" };

        PerfMonitor monitor;
        ShipSails[] ships;
        readonly Dictionary<ShipMasts, List<(int, int)>> wasDown = new Dictionary<ShipMasts, List<(int, int)>>();
        (int scene, bool old)[] steps;
        int index, scene;
        bool measuring;
        float phaseEnd;
        int wasSync;

        public static void Begin()
        {
            if (Running) return;
            var monitor = FindAnyObjectByType<PerfMonitor>();
            if (monitor == null) { Debug.LogWarning("[SailTest] no PerfMonitor"); return; }
            var test = new GameObject("Sail Perf Test").AddComponent<SailPerfTest>();
            test.monitor = monitor;
            test.Run();
        }

        void Run()
        {
            Running = true;
            GameTime.Hold(this);
            WindClock.RunsPaused = true;
            wasSync = QualitySettings.vSyncCount;
            QualitySettings.vSyncCount = 0;
            ships = FindObjectsByType<ShipSails>(FindObjectsSortMode.InstanceID).Where(s => s.isActiveAndEnabled).ToArray();
            foreach (var s in ships)
            {
                s.TestBegin();
                var m = s.GetComponent<ShipMasts>();
                if (m == null) continue;
                wasDown[m] = m.TestDown();
                m.Restore();
            }
            steps = Round.Concat(Round.Reverse()).ToArray();
            index = 0;
            scene = 0;
            monitor.Note($"=== sailtest start: {ships.Length} ships, {ships.Sum(s => s.sails.Length)} sails, {steps.Length} steps, {Measure:F0} s each, game paused, wind on ===");
            Show(steps[0]);
        }

        void Show((int scene, bool old) step)
        {
            int to = Mathf.Max(step.scene, 0);
            if (to != scene)
            {
                scene = to;
                int k = 0;
                foreach (var s in ships)
                {
                    if (s == null) continue;
                    s.TestDamage(to <= 3 ? to : 0);
                    var m = s.GetComponent<ShipMasts>();
                    if (m == null) continue;
                    m.Restore();
                    for (int i = 0; i < m.Count && to >= 4; i++)
                    {
                        float angle = 90f + 180f * ((i + k) % 2) + new[] { 0f, 40f, -40f }[(i + to) % 3];   // to both sides, forward and aft
                        m.TestFell(i, to == 4 ? ShipMasts.PartTopgallant : to == 5 ? ShipMasts.PartTopmast : -1, angle);
                    }
                    k++;
                }
            }
            else if (index == 0) foreach (var s in ships) s.TestDamage(0);
            ShipSails.SetOldLook(step.old);
            foreach (var s in ships)
                if (s != null) foreach (var r in s.SailRenderers) if (r != null) r.forceRenderingOff = step.scene < 0;
            measuring = false;
            phaseEnd = Time.realtimeSinceStartup + Settle;
        }

        void Update()
        {
            if (Keyboard.current != null && Keyboard.current.f11Key.wasPressedThisFrame) { Stop("stopped"); return; }
            if (Time.realtimeSinceStartup < phaseEnd) return;
            if (!measuring)
            {
                measuring = true;
                monitor.RestartWindow();
                phaseEnd = Time.realtimeSinceStartup + Measure;
                return;
            }
            var (what, old) = steps[index];
            string name = what < 0 ? "no sails" : (old ? "OLD " : "NEW ") + Names[what];
            monitor.FlushNow("sailtest " + name);
            if (what >= 0)
            {
                double ms = 0;
                foreach (var s in ships) if (s != null) ms += s.BenchShapes(20);
                monitor.Note(string.Format(CultureInfo.InvariantCulture, "[sailtest {0}] shape job, one thread: {1:F3} ms", name, ms));
            }
            index++;
            if (index >= steps.Length) { Stop("done"); return; }
            Show(steps[index]);
        }

        void Stop(string why)
        {
            if (!Running) return;
            Running = false;
            ShipSails.SetOldLook(false);
            foreach (var s in ships)
            {
                if (s == null) continue;
                foreach (var r in s.SailRenderers) if (r != null) r.forceRenderingOff = false;
                var m = s.GetComponent<ShipMasts>();
                if (m != null)
                {
                    m.Restore();
                    if (wasDown.TryGetValue(m, out var down)) foreach (var (mast, part) in down) m.TestFell(mast, part, UnityEngine.Random.Range(0f, 360f));
                }
                s.TestEnd();
            }
            WindClock.RunsPaused = false;
            QualitySettings.vSyncCount = wasSync;
            GameTime.Release(this);
            AI.BattleRecorder.Instance?.WeatherEdited();
            monitor.Note($"=== sailtest {why} ===");
            monitor.RestartWindow();
            Destroy(gameObject);
        }

        void OnDestroy() => Stop("stopped");

        void OnGUI()
        {
            if (!Running) return;
            float left = (steps.Length - 1 - index) * (Settle + Measure) + Mathf.Max(0f, phaseEnd - Time.realtimeSinceStartup) + (measuring ? 0f : Measure);
            var (what, old) = steps[index];
            GUI.Box(new Rect(Screen.width * 0.5f - 230f, 8f, 460f, 26f),
                    $"Тест вітрил: {(what < 0 ? "no sails" : (old ? "OLD " : "NEW ") + Names[what])} — ще {(int)left / 60}:{(int)left % 60:00} (F11 — зупинити)");
        }
    }
}
