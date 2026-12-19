using System;
using System.Collections.Generic;
using SailingGame.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Ship
{
    /// <summary>Braces and lifts on standing yards. The sail controller tells us when a yard actually turns.</summary>
    public class ShipYardRopes : MonoBehaviour
    {
        [Serializable]
        public class Rope
        {
            public MeshFilter filter;
            public Mesh source;
            public Transform yardA, yardB;
            public Vector3[] endsA, endsB;
            public Matrix4x4 restA, restB;

            [SerializeField] internal int[] vertexRopes, damageMasks;
            [SerializeField] internal float[] along;
            [SerializeField] internal int anyMask, wholeMask;

#if UNITY_EDITOR
            internal void Bake(int[] masks)
            {
                source = filter.sharedMesh;
                damageMasks = masks;
                anyMask = 0;
                wholeMask = ~0;
                foreach (int mask in masks) { anyMask |= mask; wholeMask &= mask; }
                if (anyMask == wholeMask) damageMasks = null;
                if (!source.isReadable) return;

                Vector3[] vertices = source.vertices;
                along = new float[vertices.Length];
                vertexRopes = new int[vertices.Length];
                for (int i = 0; i < vertices.Length; i++)
                {
                    float bestDistance = float.PositiveInfinity;
                    vertexRopes[i] = -1;
                    for (int k = 0; k < endsA.Length; k++)
                    {
                        Vector3 span = endsB[k] - endsA[k];
                        float fraction = Mathf.Clamp01(Vector3.Dot(vertices[i] - endsA[k], span) /
                            Mathf.Max(span.sqrMagnitude, 1e-4f));
                        float distance = (endsA[k] + span * fraction - vertices[i]).sqrMagnitude;
                        if (distance >= bestDistance) continue;
                        bestDistance = distance;
                        vertexRopes[i] = k;
                        along[i] = fraction;
                    }
                }
            }
#endif
        }

        public Rope[] ropes = Array.Empty<Rope>();

        class State
        {
            public Rope rope;
            public Renderer renderer, shadowRenderer;
            public Mesh mesh;
            public Vector3[] rest, vertices;
            public Matrix4x4 inverseA, inverseB, poseA = Matrix4x4.identity, poseB = Matrix4x4.identity;
            public bool movedA, movedB;
        }

        State[] states;
        readonly Dictionary<Transform, List<State>> ropesByYard = new Dictionary<Transform, List<State>>();
        readonly HashSet<State> pending = new HashSet<State>();
        int hiddenMask;

        void Awake()
        {
            if (Looks.Off) return;
            states = new State[ropes.Length];
            var leads = SailRopeLeads.Of(GetComponent<ShipHull>(), GetComponent<ShipSails>());
            for (int i = 0; i < ropes.Length; i++)
            {
                var r = ropes[i];
                if (r?.filter == null || r.source == null || !r.filter.TryGetComponent(out Renderer renderer)) continue;
                var st = states[i] = new State { rope = r, renderer = renderer };
                if (r.along == null || r.along.Length != r.source.vertexCount) continue;

                st.mesh = Instantiate(r.source);
                st.mesh.name = r.source.name + " (stretched)";
                st.mesh.MarkDynamic();
                r.filter.sharedMesh = st.mesh;
                st.rest = r.source.vertices;
                st.vertices = new Vector3[st.rest.Length];
                st.inverseA = r.restA.inverse;
                st.inverseB = r.restB.inverse;
                AddYard(r.yardA, st);
                if (r.yardB != r.yardA) AddYard(r.yardB, st);

                // Preserve the authored corrections to braces that would otherwise cross a sail.
                var shifts = new Vector3[r.endsA.Length];
                if (leads?.braces != null)
                    foreach (var lead in leads.braces)
                        if (lead.rope == r.filter.name && lead.index >= 0 && lead.index < shifts.Length)
                            shifts[lead.index] = r.filter.transform.InverseTransformPoint(transform.TransformPoint(lead.to)) -
                                r.endsB[lead.index];
                for (int v = 0; v < st.rest.Length; v++)
                {
                    int line = r.vertexRopes[v];
                    if (line >= 0) st.rest[v] += shifts[line] * r.along[v];
                }
                pending.Add(st);
            }
            ApplyPending();
        }

        void Start()
        {
            if (states == null) return;
            foreach (var st in states)
            {
                if (st == null) continue;
                var shadow = st.rope.filter.transform.Find("ShadowLod");
                if (shadow == null) continue;
                var shadowFilter = shadow.GetComponent<MeshFilter>();
                st.shadowRenderer = shadow.GetComponent<Renderer>();
                if (shadowFilter != null && st.mesh != null) shadowFilter.sharedMesh = st.mesh;
            }
        }

        void AddYard(Transform yard, State st)
        {
            if (yard == null) return;
            if (!ropesByYard.TryGetValue(yard, out var list)) ropesByYard.Add(yard, list = new List<State>());
            list.Add(st);
        }

        internal void YardTurned(Transform yard)
        {
            if (!isActiveAndEnabled || !ropesByYard.TryGetValue(yard, out var ropesOnYard)) return;
            foreach (var st in ropesOnYard)
            {
                st.movedA |= st.rope.yardA == yard;
                st.movedB |= st.rope.yardB == yard;
                pending.Add(st);
            }
        }

        internal void SetHidden(int mask, int changed)
        {
            if (states == null) return;
            hiddenMask = mask;
            foreach (var st in states)
            {
                if (st == null || (st.rope.anyMask & changed) == 0) continue;
                bool hideWhole = (st.rope.wholeMask & mask) != 0;
                st.renderer.forceRenderingOff = hideWhole;
                if (st.shadowRenderer != null) st.shadowRenderer.forceRenderingOff = hideWhole;
                if (!hideWhole && st.mesh != null) pending.Add(st);
            }
            ApplyPending();
        }

        internal void ApplyPending()
        {
            if (pending.Count == 0) return;
            using var perfTimer = PerfTimer.Measure("YardRopes");
            foreach (var st in pending)
            {
                if (st.renderer.forceRenderingOff) continue;
                var r = st.rope;
                if (st.movedA || st.movedB)
                {
                    Matrix4x4 toRope = r.filter.transform.worldToLocalMatrix;
                    if (st.movedA) st.poseA = toRope * r.yardA.localToWorldMatrix * st.inverseA;
                    if (st.movedB) st.poseB = toRope * r.yardB.localToWorldMatrix * st.inverseB;
                    st.movedA = st.movedB = false;
                }
                int[] masks = r.damageMasks;
                for (int v = 0; v < st.rest.Length; v++)
                {
                    if (masks != null && masks.Length != 0 && (masks[v] & hiddenMask) != 0)
                    {
                        st.vertices[v] = st.rest[0];
                        continue;
                    }
                    Vector3 rest = st.rest[v];
                    float t = r.along[v];
                    st.vertices[v] = Vector3.LerpUnclamped(st.poseA.MultiplyPoint3x4(rest), st.poseB.MultiplyPoint3x4(rest), t);
                }
                st.mesh.SetVertices(st.vertices, 0, st.vertices.Length, MeshUpdateFlags.DontValidateIndices);
                st.mesh.RecalculateBounds();
            }
            pending.Clear();
        }

        void OnDestroy()
        {
            if (states == null) return;
            foreach (var st in states) if (st != null && st.mesh != null) Destroy(st.mesh);
        }
    }
}
