using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Ship
{
    /// <summary>
    /// Stays, shrouds and braces made fast to a mast (or to its part above a cap) that is gone must not hang in the air
    /// (MECHANICS.md -> M2.11): each rope of every rigging mesh knows the parts of masts it touches; when one of them falls,
    /// the rope is taken out of its mesh (its vertices put in one point), and it is back when the mast is.
    /// </summary>
    public partial class ShipMasts
    {
        // How near a mast's axis an end of a rope is to count as made fast to it, m (topmasts stand before the lower ones)
        const float FastWithin = 1.6f;

        class RopeMesh
        {
            public MeshFilter filter;       // null = a rope of ShipYardRopes
            public int yardRope;
            public Mesh own;
            public Vector3[] rest, now;
            public int[] parts;             // per vertex: what its rope is made fast to (bit = mast * 3 + part: 0 lower, 1 topmast, 2 topgallant)
            public int down;                // what it was last drawn without
        }

        List<RopeMesh> ropeMeshes;
        ShipYardRopes yardRopes;
        // The same model's ships: worked out once
        static readonly Dictionary<Mesh, int[]> RopeParts = new Dictionary<Mesh, int[]>();

        /// <summary>Finds what every rope hangs on (all the masts standing).</summary>
        void FindRopes()
        {
            ropeMeshes = new List<RopeMesh>();
            if (SailingGame.Core.Looks.Off) return;
            yardRopes = GetComponent<ShipYardRopes>();
            var seen = new HashSet<MeshFilter>();
            if (yardRopes != null)
                for (int k = 0; k < yardRopes.ropes.Length; k++)
                {
                    var r = yardRopes.ropes[k];
                    if (r?.filter == null || yardRopes.RestOf(k) is not { } rest) continue;
                    seen.Add(r.filter);
                    var parts = PartsOf(r.source, rest, r.filter.transform);
                    if (parts != null) ropeMeshes.Add(new RopeMesh { yardRope = k, parts = parts });
                }
            foreach (var m in masts)
                foreach (var go in m.rigging)
                {
                    if (go == null) continue;
                    foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
                    {
                        if (!seen.Add(mf) || mf.sharedMesh == null || !mf.sharedMesh.isReadable) continue;
                        var parts = PartsOf(mf.sharedMesh, null, mf.transform);
                        if (parts != null) ropeMeshes.Add(new RopeMesh { filter = mf, parts = parts });
                    }
                }
        }

        /// <summary>Per vertex: the parts of masts its rope is made fast to; null = none of the ropes is.</summary>
        int[] PartsOf(Mesh mesh, Vector3[] v, Transform at)
        {
            if (RopeParts.TryGetValue(mesh, out var known)) return known;
            v ??= mesh.vertices;
            // Ropes: vertices joined by triangles or in one place
            var root = new int[v.Length];
            var first = new Dictionary<Vector3, int>(v.Length);
            for (int i = 0; i < v.Length; i++)
            {
                if (first.TryGetValue(v[i], out int j)) root[i] = j;
                else { first[v[i]] = i; root[i] = i; }
            }
            int Find(int i)
            {
                while (root[i] != i) i = root[i] = root[root[i]];
                return i;
            }
            var tris = mesh.triangles;
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = Find(tris[t]), b = Find(tris[t + 1]), c = Find(tris[t + 2]);
                root[b] = a;
                root[Find(c)] = a;
            }
            var mask = new int[v.Length];
            bool any = false;
            for (int mi = 0; mi < masts.Length && mi < 10; mi++)
            {
                if (masts[mi].pivot == null) continue;
                Matrix4x4 toMast = masts[mi].pivot.worldToLocalMatrix * at.localToWorldMatrix;
                float top = HasPart(mi, PartTopgallant) ? parts[mi, PartTopgallant].cutY : float.MaxValue;
                float mid = HasPart(mi, PartTopmast) ? parts[mi, PartTopmast].cutY : float.MaxValue;
                for (int i = 0; i < v.Length; i++)
                {
                    Vector3 p = toMast.MultiplyPoint3x4(v[i]);
                    if (p.y < 0.3f || p.y > masts[mi].length + 1.5f || p.x * p.x + p.z * p.z > FastWithin * FastWithin) continue;
                    mask[Find(i)] |= 1 << (mi * 3 + (p.y > top ? 2 : p.y > mid ? 1 : 0));
                    any = true;
                }
            }
            if (any) for (int i = 0; i < v.Length; i++) mask[i] = mask[Find(i)];
            return RopeParts[mesh] = any ? mask : null;
        }

        /// <summary>The parts of masts that are gone changed: the ropes that were made fast to them go, the others are back.</summary>
        void UpdateRopes()
        {
            if (ropeMeshes == null || state == null) return;
            int down = 0;
            for (int i = 0; i < masts.Length && i < 10; i++)
            {
                if (state[i].down) down |= 7 << (i * 3);
                if (IsPartDown(i, PartTopmast)) down |= 6 << (i * 3);
                if (IsPartDown(i, PartTopgallant)) down |= 4 << (i * 3);
            }
            foreach (var r in ropeMeshes)
            {
                if (r.down == down) continue;
                r.down = down;
                if (r.filter == null) { if (yardRopes != null) yardRopes.SetGone(r.yardRope, r.parts, down); continue; }
                if (r.own == null)
                {
                    var source = r.filter.sharedMesh;
                    r.rest = source.vertices;
                    r.now = new Vector3[r.rest.Length];
                    r.own = Instantiate(source);
                    r.own.name = source.name + " (ropes)";
                    r.filter.sharedMesh = r.own;
                }
                for (int i = 0; i < r.rest.Length; i++) r.now[i] = (r.parts[i] & down) != 0 ? r.rest[0] : r.rest[i];
                r.own.SetVertices(r.now, 0, r.now.Length, MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
            }
        }

        /// <summary>A rigging group is on its mast(s): every mast it belongs to stands.</summary>
        bool RiggingStands(GameObject go)
        {
            for (int i = 0; i < masts.Length; i++)
                if (state[i].down && masts[i].rigging.Contains(go)) return false;
            return true;
        }

        /// <summary>The stay a jib or staysail is set on is gone: a mast, or the part of it, that holds one of its ends.</summary>
        bool StayGone(int s)
        {
            var sail = sails.sails[s];
            if (sailMast == null || sail.frame != null) return false;
            return EndGone(sailMast[s], sail.p1) || EndGone(sailFoot[s], sail.p0);
        }

        bool EndGone(int mast, Vector3 end)
        {
            if (mast < 0) return false;
            if (IsDown(mast)) return true;
            for (int k = 0; k < 2; k++) if (IsPartDown(mast, k) && OnPart(mast, parts[mast, k], end)) return true;
            return false;
        }

        bool OnPart(int mast, Part p, Vector3 end) => masts[mast].pivot.InverseTransformPoint(transform.TransformPoint(end)).y > p.cutY;

        void OnDestroy()
        {
            if (ropeMeshes != null) foreach (var r in ropeMeshes) if (r.own != null) Destroy(r.own);
        }
    }
}
