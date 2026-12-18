using System.Collections.Generic;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.CameraControl
{
    /// <summary>
    /// Your own sails don't hide the enemy: where they stand between the camera and an enemy ship (with
    /// <see cref="includeSpars"/> also the masts, yards, furled canvas and ropes) they thin out (a fine dither, see RigFade.hlsl) over a soft box round her, and fill in again when she is
    /// clear. Only the picked enemy (2026-12-10, the user; <see cref="onlyLocked"/> off: up to four, the locked one first,
    /// then the nearest). Shadows stay whole.
    /// On the gameplay camera; <see cref="ShipCamera"/> adds it if it is missing.
    /// </summary>
    [DefaultExecutionOrder(1000)]   // after the camera has moved this frame
    public class RigSeeThrough : MonoBehaviour
    {
        [Tooltip("What is left of the rig in front of an enemy, 0..1")]
        [Range(0f, 1f)] public float opacity = 0.3f;
        [Tooltip("The thinned oval is this much bigger than the enemy as seen")]
        public float padding = 0.8f;
        [Tooltip("Soft edge of the oval, in its half sizes")]
        public float softness = 0.25f;
        [Tooltip("Seconds to thin out / fill in")]
        public float fadeTime = 0.25f;
        [Tooltip("Enemies farther than this are left alone, m")]
        public float maxDistance = 2000f;
        [Tooltip("Only the enemy the camera is locked on")]
        public bool onlyLocked = true;
        [Tooltip("Thin out the masts, yards, furled canvas and ropes too (off: only the set sails)")]
        public bool includeSpars;

        const uint RigBit = 1u;
        const int MaxSpots = 4;

        static readonly int SpotsId = Shader.PropertyToID("_RigFadeSpots");
        static readonly int DepthsId = Shader.PropertyToID("_RigFadeDepths");
        static readonly int WeightsId = Shader.PropertyToID("_RigFadeWeights");
        static readonly int OpacityId = Shader.PropertyToID("_RigFadeOpacity");
        static readonly int SoftnessId = Shader.PropertyToID("_RigFadeSoftness");

        class Spot
        {
            public ShipTeam ship;
            public float weight;
            public Vector4 rect;
            public float depth;
            public bool wanted;
        }

        Camera cam;
        ShipCamera orbit;
        GameObject rigShip;
        readonly List<Renderer> rigRenderers = new List<Renderer>();
        int sailCount = -1;
        bool markedSpars;
        readonly List<Spot> spots = new List<Spot>();
        readonly Dictionary<ShipTeam, Bounds> localBounds = new Dictionary<ShipTeam, Bounds>();
        readonly List<ShipTeam> candidates = new List<ShipTeam>();
        readonly Vector4[] spotArray = new Vector4[MaxSpots];
        readonly Vector3[] corners = new Vector3[8];

        void OnEnable()
        {
            cam = GetComponent<Camera>();
            orbit = GetComponent<ShipCamera>();
        }

        void OnDisable()
        {
            spots.Clear();
            Shader.SetGlobalVector(WeightsId, Vector4.zero);
            MarkRig(null);
        }

        void LateUpdate()
        {
            if (cam == null) return;
            var player = orbit != null && orbit.target != null ? orbit.target.GetComponentInParent<ShipTeam>() : null;
            MarkRig(player != null ? player.gameObject : null);
            if (player == null) { Shader.SetGlobalVector(WeightsId, Vector4.zero); return; }

            // Who gets a box: the locked enemy first, then the nearest others in view
            candidates.Clear();
            Vector3 camPos = cam.transform.position;
            foreach (var s in ShipTeam.All)
            {
                if (s == null || s == player || s.team == player.team || !s.isActiveAndEnabled) continue;
                if ((s.transform.position - camPos).sqrMagnitude > maxDistance * maxDistance) continue;
                candidates.Add(s);
            }
            Transform locked = orbit != null ? orbit.PickedEnemy : null;
            sortLocked = locked;
            sortFrom = camPos;
            candidates.Sort(byPriority ??= ByPriority);

            foreach (var sp in spots) sp.wanted = false;
            int taken = 0;
            foreach (var s in candidates)
            {
                if (taken >= MaxSpots) break;
                if (onlyLocked && (locked == null || s.transform != locked)) continue;
                if (!Project(s, out Vector4 rect, out float depth)) continue;
                Spot sp = null;
                foreach (var x in spots) if (x.ship == s) { sp = x; break; }
                if (sp == null) { sp = new Spot { ship = s }; spots.Add(sp); }
                sp.wanted = true;
                sp.rect = rect;
                sp.depth = depth;
                taken++;
            }

            // Ease each box in and out; a ship gone from view keeps its last box while it fills in
            float step = fadeTime > 0f ? Time.unscaledDeltaTime / fadeTime : 1f;
            for (int i = spots.Count - 1; i >= 0; i--)
            {
                var sp = spots[i];
                if (sp.ship == null) { spots.RemoveAt(i); continue; }
                sp.weight = Mathf.MoveTowards(sp.weight, sp.wanted ? 1f : 0f, step);
                if (!sp.wanted && sp.weight <= 0f) spots.RemoveAt(i);
            }
            spots.Sort((a, b) => b.weight.CompareTo(a.weight));

            Vector4 depths = Vector4.zero, weights = Vector4.zero;
            for (int k = 0; k < MaxSpots; k++)
            {
                if (k < spots.Count)
                {
                    spotArray[k] = spots[k].rect;
                    depths[k] = spots[k].depth;
                    weights[k] = Mathf.SmoothStep(0f, 1f, spots[k].weight);
                }
                else spotArray[k] = new Vector4(0f, 0f, 1e-4f, 1e-4f);
            }
            Shader.SetGlobalVectorArray(SpotsId, spotArray);
            Shader.SetGlobalVector(DepthsId, depths);
            Shader.SetGlobalVector(WeightsId, weights);
            Shader.SetGlobalFloat(OpacityId, opacity);
            Shader.SetGlobalFloat(SoftnessId, Mathf.Max(softness, 0.01f));
        }

        Transform sortLocked;
        Vector3 sortFrom;
        System.Comparison<ShipTeam> byPriority;

        int ByPriority(ShipTeam a, ShipTeam b)
        {
            bool la = sortLocked != null && a.transform == sortLocked, lb = sortLocked != null && b.transform == sortLocked;
            if (la != lb) return la ? -1 : 1;
            return (a.transform.position - sortFrom).sqrMagnitude.CompareTo((b.transform.position - sortFrom).sqrMagnitude);
        }

        /// <summary>The enemy's box on the camera's image plane (x/z, y/z of the view) and the distance to her nearest point.</summary>
        bool Project(ShipTeam s, out Vector4 rect, out float depth)
        {
            rect = default;
            depth = 0f;
            if (!localBounds.TryGetValue(s, out Bounds b)) localBounds[s] = b = ShipBounds(s);
            if (b.size == Vector3.zero) return false;

            Vector3 c = b.center, e = b.extents;
            int n = 0;
            for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                    for (int z = -1; z <= 1; z += 2)
                        corners[n++] = s.transform.TransformPoint(c + Vector3.Scale(e, new Vector3(x, y, z)));

            Matrix4x4 view = cam.worldToCameraMatrix;
            Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = -min;
            float near = float.MaxValue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 v = view.MultiplyPoint3x4(corners[i]);
                float d = -v.z;
                if (d < cam.nearClipPlane) return false;   // partly behind the camera: nothing of ours is in front of her
                Vector2 p = new Vector2(v.x, v.y) / d;
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
                near = Mathf.Min(near, d);
            }
            // Off screen altogether: no box
            float tanY = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad), tanX = tanY * cam.aspect;
            if (max.x < -tanX || min.x > tanX || max.y < -tanY || min.y > tanY) return false;

            Vector2 centre = (min + max) * 0.5f, half = (max - min) * 0.5f * padding;
            rect = new Vector4(centre.x, centre.y, Mathf.Max(half.x, 1e-4f), Mathf.Max(half.y, 1e-4f));
            depth = near;
            return true;
        }

        /// <summary>The ship's size in her own space, from her meshes (cached the first time she is seen).</summary>
        static Bounds ShipBounds(ShipTeam s)
        {
            bool any = false;
            Bounds b = default;
            var t = s.transform;
            foreach (var r in s.GetComponentsInChildren<Renderer>())
            {
                if (!(r is MeshRenderer || r is SkinnedMeshRenderer) || !r.enabled) continue;
                // Flags and their halyards have oversized culling bounds for their animation.
                var material = r.sharedMaterial;
                if (material != null && material.shader.name == ShipPennants.ShaderName) continue;

                Bounds local = r.localBounds;
                Matrix4x4 toShip = t.worldToLocalMatrix * r.localToWorldMatrix;
                Vector3 centre = local.center, extents = local.extents;
                for (int x = -1; x <= 1; x += 2)
                    for (int y = -1; y <= 1; y += 2)
                        for (int z = -1; z <= 1; z += 2)
                        {
                            Vector3 p = toShip.MultiplyPoint3x4(centre + Vector3.Scale(extents, new Vector3(x, y, z)));
                            if (!any) { b = new Bounds(p, Vector3.zero); any = true; }
                            else b.Encapsulate(p);
                        }
            }
            return any ? b : new Bounds(Vector3.zero, Vector3.zero);
        }

        /// <summary>The per-renderer value the shaders read (unity_RendererUserValue).</summary>
        static void SetUserValue(Renderer r, uint value)
        {
            if (r == null) return;
            if (r is MeshRenderer mr) mr.SetShaderUserValue(value);
            else if (r is SkinnedMeshRenderer smr) smr.SetShaderUserValue(value);
        }

        /// <summary>Flags the renderers of the player's rig for the shaders (and clears the old ship's when it changes).</summary>
        void MarkRig(GameObject ship)
        {
            var sails = ship != null ? ship.GetComponent<ShipSails>() : null;
            int sc = sails != null ? sails.SailRenderers.Count : 0;
            // the sails' canvases are made at their start: catch them then
            if (ship == rigShip && sc == sailCount && includeSpars == markedSpars) return;
            markedSpars = includeSpars;

            foreach (var r in rigRenderers) SetUserValue(r, 0u);
            rigRenderers.Clear();
            rigShip = ship;
            sailCount = sc;
            if (ship == null) return;

            var seen = new HashSet<Renderer>();
            void Add(Renderer r)
            {
                if (r == null || !(r is MeshRenderer || r is SkinnedMeshRenderer) || !seen.Add(r)) return;
                SetUserValue(r, RigBit);
                rigRenderers.Add(r);
            }
            void AddTree(Transform root)
            {
                if (root == null) return;
                foreach (var r in root.GetComponentsInChildren<Renderer>(true)) Add(r);
            }

            if (sails != null) foreach (var r in sails.SailRenderers) Add(r);
            if (!includeSpars) return;

            // Masts, yards, furled canvas and ropes are built under "Rig"; shrouds and stays are listed by ShipMasts
            foreach (var t in ship.GetComponentsInChildren<Transform>(true))
                if (t.name == "Rig") AddTree(t);
            var masts = ship.GetComponent<ShipMasts>();
            if (masts != null)
                foreach (var m in masts.masts)
                {
                    AddTree(m.pivot);
                    foreach (var go in m.rigging) if (go != null) AddTree(go.transform);
                }
            if (sails != null)
                foreach (var s in sails.sails) if (s.furled != null) AddTree(s.furled);
        }
    }
}
