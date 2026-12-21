using System.Collections;
using System.Collections.Generic;
using SailingGame.CameraControl;
using SailingGame.Combat;
using SailingGame.Core;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>
    /// -captureVolley (2026-12-11, GitHub #72 «FPS: просідання під час залпів»): the player's ship fires her starboard
    /// broadside again and again (the reload skipped) with the camera held close over that side looking out along the
    /// shot, and perf.log gets one line per window: "volley &lt;variant&gt;" (4 s from the order) and "quiet &lt;variant&gt;"
    /// (2 s before it). Each measured salvo starts with clear smoke. Variants, 2 broadsides each (-volleyRepeats), any subset by -volleyOnly: the full scene, the gun
    /// smoke not drawn, the night glow list empty, the aiming fans off, the full scene again. A diagnostic only.
    /// </summary>
    public static class VolleyPerfCapture
    {
        // (2026-12-11, the user: «дуже довгий тест») the rings and smoke of a broadside last ~2.5–4 s: 4 s windows are enough
        const float VolleyWindow = 4f, QuietWindow = 2f;

        public static IEnumerator Run()
        {
            var player = Object.FindFirstObjectByType<SailingGame.Ship.PlayerShipInput>();
            var monitor = Object.FindFirstObjectByType<PerfMonitor>();
            var cam = Object.FindFirstObjectByType<ShipCamera>();
            if (player == null || monitor == null || cam == null) { Debug.LogWarning("[VolleyPerf] no player, perf monitor or camera"); yield break; }
            var guns = player.GetComponent<ShipCannons>();
            if (guns == null) { Debug.LogWarning("[VolleyPerf] the player has no guns"); yield break; }
            var ship = player.transform;
            int wasSync = QualitySettings.vSyncCount;
            int wasTargetFrameRate = Application.targetFrameRate;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            var args = System.Environment.GetCommandLineArgs();
            int sideArg = System.Array.IndexOf(args, "-volleySide");
            bool port = sideArg >= 0 && sideArg + 1 < args.Length && args[sideArg + 1].Equals("port", System.StringComparison.OrdinalIgnoreCase);
            Broadside side = port ? Broadside.Port : Broadside.Starboard;
            float viewSide = port ? -1f : 1f;

            // Look across the complete firing side from near the water, rather than along the barrel axes.
            cam.Director = dt =>
            {
                Vector3 f = Vector3.ProjectOnPlane(ship.forward, Vector3.up).normalized, r = Vector3.Cross(Vector3.up, f);
                Vector3 at = ship.position + r * (49f * viewSide) - f * 6f + Vector3.up * 12f;
                Vector3 look = ship.position + r * (5f * viewSide) + Vector3.up * 10f;
                return new CameraPose(at, Quaternion.LookRotation(look - at, Vector3.up), 56f);
            };
            const System.Reflection.BindingFlags reloadFields = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var readyAt = typeof(ShipCannons).GetField("readyAt", reloadFields);
            var singleReady = typeof(ShipCannons).GetField("singleReady", reloadFields);

            var variants = new List<(string name, System.Action off, System.Action on)>
            {
                ("full", null, null),
                ("smoke off", () => SmokeShown(false), () => SmokeShown(true)),
                ("glow off", () => Glow(false), () => Glow(true)),
                ("aim off", () => Aim(false), () => Aim(true)),
                ("full again", null, null),
            };
            // -volleyOnly full,aim: only the variants whose names start so; -volleyRepeats N: broadsides per variant (2)
            int oi = System.Array.IndexOf(args, "-volleyOnly");
            if (oi >= 0 && oi + 1 < args.Length)
            {
                var only = args[oi + 1].Split(',');
                if (System.Array.Exists(only, name => name.Equals("powder", System.StringComparison.OrdinalIgnoreCase)))
                    variants.Insert(1, ("powder off", () => PowderShown(false), () => PowderShown(true)));
                if (System.Array.Exists(only, name => name.Equals("sprites", System.StringComparison.OrdinalIgnoreCase)))
                    variants.Insert(1, ("sprites off", () => SpritesShown(false), () => SpritesShown(true)));
                if (System.Array.Exists(only, name => name.Equals("resolution", System.StringComparison.OrdinalIgnoreCase)))
                    variants.Insert(1, ("resolution full", () => SpriteHalfResolution(false), () => SpriteHalfResolution(true)));
                variants.RemoveAll(v => System.Array.FindIndex(only, o => v.name.StartsWith(o, System.StringComparison.OrdinalIgnoreCase)) < 0);
            }
            int ri = System.Array.IndexOf(args, "-volleyRepeats");
            int Repeats = ri >= 0 && ri + 1 < args.Length && int.TryParse(args[ri + 1], out int rr) ? Mathf.Max(1, rr) : 2;
            // #291: -volleyWindow <s>: a longer window after the order (the cloud grows for tens of seconds);
            // -volleyKeepSmoke: the smoke of the broadsides before stays, as in a fleet battle
            int wi = System.Array.IndexOf(args, "-volleyWindow");
            float volleyWindow = wi >= 0 && wi + 1 < args.Length && float.TryParse(args[wi + 1], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float ww) ? Mathf.Clamp(ww, 1f, 60f) : VolleyWindow;
            bool keepSmoke = System.Array.IndexOf(args, "-volleyKeepSmoke") >= 0;
            monitor.Note($"=== volley capture: {player.name}, {Repeats} {side} broadsides per variant, {QualitySettings.vSyncCount} vsync ===");
            foreach (var (name, off, on) in variants)
            {
                off?.Invoke();
                for (int k = 0; k < Repeats; k++)
                {
                    monitor.RestartWindow();
                    yield return Wait(QuietWindow);
                    monitor.FlushNow("quiet " + name);
                    float deadline = Time.realtimeSinceStartup + 8f;
                    while (guns.RipplePending(side) && Time.realtimeSinceStartup < deadline)
                        yield return null;
                    if (!keepSmoke || k == 0) GunSmoke.Instance?.ClearAll();
                    if (readyAt?.GetValue(guns) is float[] ready) ready[(int)side] = 0f;
                    if (singleReady?.GetValue(guns) is float[] perGunReady)
                        System.Array.Fill(perGunReady, float.NegativeInfinity);
                    bool fired = guns.Fire(side);
                    if (!fired) Debug.LogWarning($"[VolleyPerf] {name}: won't fire — {guns.WontFireReason(side)}");
                    monitor.RestartWindow();
                    yield return Wait(volleyWindow);
                    monitor.FlushNow((fired ? "volley " : "skipped ") + name);
                }
                on?.Invoke();
            }
            cam.Director = null;
            QualitySettings.vSyncCount = wasSync;
            Application.targetFrameRate = wasTargetFrameRate;
            Debug.Log("[VolleyPerf] done");
        }

        static IEnumerator Wait(float seconds)
        {
            float until = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < until) yield return null;
        }

        static readonly List<Renderer> hidden = new List<Renderer>();

        static void PowderShown(bool on)
        {
            if (GunSmoke.Instance != null) GunSmoke.Instance.ShowPowderSmoke = on;
        }

        static void SpritesShown(bool on)
        {
            if (GunSmoke.Instance != null) GunSmoke.Instance.ShowJetSprites = on;
        }

        static void SpriteHalfResolution(bool on)
        {
            if (GunSmoke.Instance != null) GunSmoke.Instance.HalfResolutionJets = on;
        }

        static void SmokeShown(bool on)
        {
            PowderShown(on);
            if (on) { foreach (var r in hidden) if (r != null) r.enabled = true; hidden.Clear(); return; }
            if (GunSmoke.Instance == null) return;
            foreach (var r in GunSmoke.Instance.GetComponentsInChildren<Renderer>())
                if (r.enabled) { r.enabled = false; hidden.Add(r); }
        }

        static float lampsWere;

        static void Glow(bool on)
        {
            // the glow list read by the sails', the sea's and the smoke's shaders: empty = nothing to loop over; the ships'
            // own lanterns on their sails off too
            foreach (var g in Object.FindObjectsByType<SailingGame.Weather.NightGlow>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                g.enabled = on;
            if (!on)
            {
                lampsWere = Shader.GetGlobalFloat("_ShipLampsOn");
                Shader.SetGlobalFloat("_GlowCount", 0f);
                Shader.SetGlobalFloat("_ShipLampsOn", 0f);
            }
            else
            {
                // what was handed in while it stood still (the sources are cleared by its LateUpdate)
                var list = typeof(SailingGame.Weather.NightGlow).GetField("sources", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)?.GetValue(null) as System.Collections.IList;
                list?.Clear();
                Shader.SetGlobalFloat("_ShipLampsOn", lampsWere);
            }
        }

        static void Aim(bool on)
        {
            foreach (var a in Object.FindObjectsByType<ShipAiming>(FindObjectsSortMode.None)) a.enabled = on;
        }
    }
}
