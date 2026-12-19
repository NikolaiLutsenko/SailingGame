using System;
using UnityEngine;

namespace SailingGame.Ship
{
    /// <summary>
    /// Ropes led to a yardarm (braces, lifts): when the yard is braced round, the rope's end at the yardarm goes with it
    /// and the rope stretches from its other end (a rope between two yards follows both). Set up by the rig builder;
    /// any ship. The mesh is rebuilt only while a yard moves.
    /// </summary>
    public class ShipYardRopes : MonoBehaviour
    {
        [Serializable]
        public class Rope
        {
            public MeshFilter filter;
            public Mesh source;                     // the built mesh (yards square); each ship stretches its own copy
            public Transform yardA, yardB;          // the yard at each end (null = that end stays put)
            public Vector3[] endsA, endsB;          // each rope's two ends (A at yardA), in this object's space
            public Matrix4x4 restA, restB;          // each yard's pose seen from the rope, as built (yards square)
        }

        public Rope[] ropes = Array.Empty<Rope>();

        class State
        {
            public Mesh mesh;
            public Vector3[] rest, verts;
            public bool[] gone;                     // ropes taken out: made fast to a mast that fell (ShipMasts.UpdateRopes)
            public float[] t;                       // 0 at end A .. 1 at end B
            public int[] ropeOf, mastA, mastB;
            public Vector3[] shiftA, shiftB;
            public Matrix4x4 invA, invB, lastA, lastB;
            public bool dirty = true;
        }

        State[] states;

        void Awake()
        {
            states = new State[ropes.Length];
            var leads = SailRopeLeads.Of(GetComponent<ShipHull>(), GetComponent<ShipSails>());
            for (int i = 0; i < ropes.Length; i++)
            {
                var r = ropes[i];
                if (r.filter == null) continue;
                if (r.source == null) r.source = r.filter.sharedMesh;
                if (r.source == null) continue;
                var mesh = Instantiate(r.source);   // own copy: ships share the built mesh
                mesh.name = r.source.name + " (stretched)";
                mesh.MarkDynamic();
                r.filter.sharedMesh = mesh;
                var st = new State { mesh = mesh, rest = mesh.vertices };
                st.t = new float[st.rest.Length];
                st.ropeOf = new int[st.rest.Length];
                var shift = new Vector3[r.endsA.Length];
                // Braces led elsewhere than in the model: those cut through sails (SailRopeLeads)
                if (leads?.braces != null)
                    foreach (var lead in leads.braces)
                        if (lead.rope == r.filter.name && lead.index < shift.Length)
                            shift[lead.index] = r.filter.transform.InverseTransformPoint(transform.TransformPoint(lead.to)) - r.endsB[lead.index];
                // Each vertex: how far along the nearest of the ropes it is
                for (int v = 0; v < st.rest.Length; v++)
                {
                    Vector3 p = st.rest[v];
                    float bestD = float.MaxValue;
                    int rope = -1;
                    for (int k = 0; k < r.endsA.Length; k++)
                    {
                        Vector3 ab = r.endsB[k] - r.endsA[k];
                        float t = Mathf.Clamp01(Vector3.Dot(p - r.endsA[k], ab) / Mathf.Max(ab.sqrMagnitude, 1e-4f));
                        float d = (r.endsA[k] + ab * t - p).sqrMagnitude;
                        if (d < bestD) { bestD = d; st.t[v] = t; rope = k; }
                    }
                    st.ropeOf[v] = rope;
                    if (rope >= 0) st.rest[v] = p + shift[rope] * st.t[v];
                }
                st.verts = (Vector3[])st.rest.Clone();
                st.invA = r.restA.inverse;
                st.invB = r.restB.inverse;
                states[i] = st;
            }
        }

        void OnDestroy()
        {
            if (states == null) return;
            foreach (var st in states) if (st != null && st.mesh != null) Destroy(st.mesh);
        }

        /// <summary>The vertices of rope mesh i as built (yards square); null = it has none.</summary>
        public Vector3[] RestOf(int i) => states != null && states[i] != null ? states[i].rest : null;

        /// <summary>Of rope mesh i only those ropes are drawn that are made fast to nothing in <paramref name="down"/>.</summary>
        public void SetGone(int i, int[] parts, int down)
        {
            var st = states[i];
            st.gone ??= new bool[st.rest.Length];
            for (int v = 0; v < st.gone.Length; v++) st.gone[v] = (parts[v] & down) != 0;
            st.dirty = true;
        }

        public void UpdateStandingEnds(int i, ShipMasts masts)
        {
            var st = states[i];
            var rope = ropes[i];
            if (st == null || rope.filter == null) return;
            Matrix4x4 toShip = transform.worldToLocalMatrix * rope.filter.transform.localToWorldMatrix;
            Matrix4x4 toRope = toShip.inverse;
            if (rope.yardA == null) UpdateStandingEnd(rope.endsA, ref st.mastA, ref st.shiftA);
            if (rope.yardB == null) UpdateStandingEnd(rope.endsB, ref st.mastB, ref st.shiftB);
            st.dirty = true;

            void UpdateStandingEnd(Vector3[] ends, ref int[] atMast, ref Vector3[] offsets)
            {
                if (atMast == null)
                {
                    atMast = new int[ends.Length];
                    offsets = new Vector3[ends.Length];
                    for (int j = 0; j < ends.Length; j++) atMast[j] = masts.RopeEndMast(toShip.MultiplyPoint3x4(ends[j]));
                }
                for (int j = 0; j < ends.Length; j++)
                    offsets[j] = toRope.MultiplyVector(masts.RopeEndShift(atMast[j], toShip.MultiplyPoint3x4(ends[j])));
            }
        }

        static bool Same(in Matrix4x4 a, in Matrix4x4 b)
        {
            for (int k = 0; k < 16; k++) if (Mathf.Abs(a[k] - b[k]) > 1e-4f) return false;
            return true;
        }

        void LateUpdate()
        {
            using var perfTimer = SailingGame.Core.PerfTimer.Measure("YardRopes");
            if (states == null) return;
            for (int i = 0; i < ropes.Length; i++)
            {
                var st = states[i];
                var r = ropes[i];
                if (st == null || !r.filter.gameObject.activeInHierarchy) continue;
                Matrix4x4 toRope = r.filter.transform.worldToLocalMatrix;
                Matrix4x4 a = r.yardA != null ? toRope * r.yardA.localToWorldMatrix * st.invA : Matrix4x4.identity;
                Matrix4x4 b = r.yardB != null ? toRope * r.yardB.localToWorldMatrix * st.invB : Matrix4x4.identity;
                if (!st.dirty && Same(a, st.lastA) && Same(b, st.lastB)) continue;
                st.dirty = false;
                st.lastA = a;
                st.lastB = b;
                for (int v = 0; v < st.rest.Length; v++)
                {
                    Vector3 p = st.rest[v];
                    float t = st.t[v];
                    Vector3 moved = p;
                    if (st.gone != null && st.gone[v]) { st.verts[v] = st.rest[0]; continue; }
                    if (r.yardA != null) moved += (1f - t) * (a.MultiplyPoint3x4(p) - p);
                    if (r.yardB != null) moved += t * (b.MultiplyPoint3x4(p) - p);
                    int rope = st.ropeOf[v];
                    if (rope >= 0)
                    {
                        if (st.shiftA != null) moved += (1f - t) * st.shiftA[rope];
                        if (st.shiftB != null) moved += t * st.shiftB[rope];
                    }
                    st.verts[v] = moved;
                }
                st.mesh.vertices = st.verts;
                st.mesh.RecalculateBounds();
            }
        }
    }
}
