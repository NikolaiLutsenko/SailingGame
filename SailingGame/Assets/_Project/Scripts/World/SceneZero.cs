using System;
using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SailingGame.World
{
    /// <summary>
    /// The scene's zero follows the career's ship (MECHANICS.md M22.15, #347): far from it floats grow coarse, and the world is
    /// 200 km wide. When she is past <see cref="From"/> along an axis, everything in the scene is set back by a <see cref="Period"/>
    /// within one frame, before any other Update. Objects with a place are moved here; who keeps places of its own hears
    /// <see cref="Moved"/>.
    /// </summary>
    [DefaultExecutionOrder(-31000)]
    sealed class SceneZero : MonoBehaviour
    {
        /// <summary>The waves' three tiles, 500, 85 and 12 m (OceanFFT.lengthScales), all come round after it, m: the sea is the same
        /// before and after. Other tiles: another number.</summary>
        const float Period = 25500f;
        /// <summary>Over a half of the period: set back, she is not at once past it the other way. Floats there still tell 2 mm
        /// apart, and most voyages never come to it (the user, 2026-12-27; it was 14 km).</summary>
        internal static float From = 30000f;

        /// <summary>Every place in the scene has changed by this, m.</summary>
        internal static event Action<Vector3> Moved;

        static readonly int SeaFromId = Shader.PropertyToID("_SeaFrom");
        static Vector3 total;   // what the places have changed by since the voyage began
        /// <summary>A place in the scene less this is the same number the whole voyage.</summary>
        internal static Vector3 Total => total;

        /// <summary>The plants change their level by a grain of their place (FloraFade, IslandFlora.Gather): what to add to it.</summary>
        internal static float LevelPhase { get; private set; }

        static float Phase(double x, double z)
        {
            double p = -(total.x * x + total.z * z);
            return (float)(p - Math.Floor(p));
        }

        internal Transform ship;

        void Awake() => Set(Vector3.zero);
        void OnDestroy() => Set(Vector3.zero);

        /// <summary>Patterns with no period (foam, shoals, the plants' grains) are taken from where they were (SceneZero.hlsl).</summary>
        static void Set(Vector3 by)
        {
            total = by;
            LevelPhase = Phase(0.1370, 0.0713);
            Shader.SetGlobalVector(SeaFromId, new Vector4(-by.x, -by.z, LevelPhase, Phase(0.317, 0.173)));
        }

        void Update()
        {
            if (ship == null) return;
            Vector3 at = ship.position;
            if (Mathf.Abs(at.x) < From && Mathf.Abs(at.z) < From) return;
            var map = IslandMap.Instance;
            // not amid a window being brought, a fight or a shot: all of these pass
            if (map == null || !map.MayMove || FarIslands.Pending || CannonballSystem.Instance != null && CannonballSystem.Instance.Count > 0) return;
            foreach (var t in ShipTeam.All) if (t != null && t.transform != ship && t.Fighting) return;
            float Back(float x) => Mathf.Abs(x) < From ? 0f : -Mathf.Sign(x) * Period;
            Move(new Vector3(Back(at.x), 0f, Back(at.z)));
        }

        void Move(Vector3 by)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // a ship is drawn between two steps of the physics: her body's own place is kept apart
            var bodies = FindObjectsByType<Rigidbody>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            var places = new (Vector3 at, Quaternion turn)[bodies.Length];
            for (int i = 0; i < bodies.Length; i++) places[i] = (bodies[i].position, bodies[i].rotation);

            var roots = new List<GameObject>();
            for (int i = 0; i < SceneManager.sceneCount; i++) Carry(SceneManager.GetSceneAt(i), roots, by);
            var lasting = new GameObject("~");   // the scene of what outlives scenes has no other way in
            DontDestroyOnLoad(lasting);
            Carry(lasting.scene, roots, by);
            Destroy(lasting);

            Physics.SyncTransforms();
            for (int i = 0; i < bodies.Length; i++)
            {
                bodies[i].position = places[i].at + by;
                bodies[i].rotation = places[i].turn;
            }

            foreach (var p in FindObjectsByType<ParticleSystem>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                int n = p.particleCount;
                if (n == 0 || p.main.simulationSpace != ParticleSystemSimulationSpace.World) continue;
                var all = new ParticleSystem.Particle[n];
                n = p.GetParticles(all);
                for (int i = 0; i < n; i++) all[i].position += by;
                p.SetParticles(all, n);
            }
            Set(total + by);
            Moved?.Invoke(by);
            Debug.Log(FormattableString.Invariant($"[Stream] the scene's zero moved by {-by.x:F0}, {-by.z:F0} m in {clock.Elapsed.TotalMilliseconds:F1} ms: {bodies.Length} bodies; the ship at {ship.position.x:F0}, {ship.position.z:F0}"));
        }

        static void Carry(Scene scene, List<GameObject> roots, Vector3 by)
        {
            if (!scene.isLoaded) return;
            scene.GetRootGameObjects(roots);
            foreach (var r in roots) Carry(r.transform, by);
        }

        /// <summary>What stands at the zero itself is only a holder: its children are looked at, not it. The land's own go by
        /// themselves: their meshes may be laid out from the zero.</summary>
        static void Carry(Transform t, Vector3 by)
        {
            if (t is RectTransform || t.TryGetComponent<IslandMap>(out _) || t.TryGetComponent<FarIslands>(out _)) return;
            if (t.position != Vector3.zero) { t.position += by; return; }
            for (int i = 0; i < t.childCount; i++) Carry(t.GetChild(i), by);
        }
    }
}
