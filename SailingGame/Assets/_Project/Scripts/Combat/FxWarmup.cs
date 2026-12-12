using System.Collections;
using System.Collections.Generic;
using SailingGame.UI;
using UnityEngine;

namespace SailingGame.Combat
{
    /// <summary>
    /// The first broadside and the first hits of a battle used to stall the game for 100–165 ms (perf.log 2026-12-08):
    /// on Direct3D 12 the GPU builds a pipeline state the first time each material is drawn (smoke, flash, splinters,
    /// splashes, the ball, the marks on a hull). While the ship choice window is up at the start, everything a battle
    /// draws is drawn once behind it, a few frames long, and cleared away: one particle in every particle system that is
    /// only fed by hand (the effects; the sea's own spray is already on screen), one ball, one of each hull mark.
    /// Created on its own in every scene; once a run. MECHANICS.md → M15.
    /// </summary>
    public class FxWarmup : MonoBehaviour
    {
        const int Frames = 3;
        static bool done;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            if (done || FindAnyObjectByType<FxWarmup>() != null) return;
            new GameObject("FX Warmup").AddComponent<FxWarmup>();
        }

        IEnumerator Start()
        {
            // Wait for the ship choice window, or the main menu's black curtain while its world is made (M11.8); without
            // either, no warm-up (it would show)
            for (int i = 0; i < 10 && !Hidden; i++) yield return null;
            if (!Hidden || done || SailingGame.Core.Looks.Off) { Destroy(gameObject); yield break; }   // the arena draws nothing (M20.8)
            done = true;
            yield return null;   // the window drawn at least once

            var fed = new List<ParticleSystem>();
            for (int f = 0; f < Frames; f++)
            {
                var cam = Camera.main;
                if (cam == null) break;
                // Behind the middle of the window, 40 m off
                Vector3 at = cam.transform.position + cam.transform.forward * 40f;
                if (f == 0)
                {
                    var ep = new ParticleSystem.EmitParams { startSize = 0.5f, startLifetime = 5f, velocity = Vector3.zero, startColor = Color.white };
                    foreach (var ps in FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None))
                    {
                        if (ps.emission.enabled) continue;   // the systems that run on their own are already drawn
                        var main = ps.main;
                        ep.position = main.simulationSpace == ParticleSystemSimulationSpace.Local ? ps.transform.InverseTransformPoint(at) : at;
                        ep.applyShapeToPosition = false;
                        ps.Emit(ep, 1);
                        fed.Add(ps);
                    }
                }
                CannonballSystem.Instance?.WarmUp(at);
                HitEffects.Instance?.WarmUp(at + cam.transform.right * 0.5f, cam);
                yield return new WaitForEndOfFrame();
            }
            foreach (var ps in fed) if (ps != null) ps.Clear(false);
            Debug.Log($"[Warmup] drew {fed.Count} effect particle systems, the ball and the hull marks once behind the ship choice window or the menu's curtain");
            Destroy(gameObject);
        }

        static bool Hidden => ShipSelectWindow.IsOpen || MainMenu.Covered || QuickStart.Covering;
    }
}
