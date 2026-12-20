using System;
using System.Collections.Generic;
using SailingGame.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.Ship
{
    public partial class ShipMasts
    {
        const int BowspritMask = 1 << 30;

        [Serializable]
        class RiggingMesh
        {
            public MeshFilter filter;
            public Renderer renderer;
            public int anyMask, wholeMask;
            public int[] vertexMasks;

            [NonSerialized] public Mesh source, hiddenMesh;
            [NonSerialized] public MeshFilter shadow;
            [NonSerialized] public Renderer shadowRenderer;
            [NonSerialized] public Vector3[] rest, vertices;
        }

        [SerializeField] RiggingMesh[] standingRig = Array.Empty<RiggingMesh>();
        [SerializeField] int[] foreSailFootMasts = Array.Empty<int>();
        ShipYardRopes yardRopes;
        int hiddenRigMask;
        bool updatingLeanSails;

        // A change in damage or repair is the only reason to change the visibility of standing rigging.
        void RefreshRigging()
        {
            if (Looks.Off || state == null) return;
            int mask = BowspritDown ? BowspritMask : 0;
            for (int i = 0; i < masts.Length && i < 10; i++)
            {
                var st = state[i];
                if (st.down || st.leanTarget != Quaternion.identity || st.lean != Quaternion.identity)
                    mask |= 7 << (i * 3);
                if (IsPartDown(i, PartTopmast)) mask |= 6 << (i * 3);
                if (IsPartDown(i, PartTopgallant)) mask |= 4 << (i * 3);
            }

            int changed = hiddenRigMask ^ mask;
            if (changed == 0) return;
            hiddenRigMask = mask;
            foreach (var rig in standingRig)
            {
                if (rig.filter == null || rig.renderer == null || (rig.anyMask & changed) == 0) continue;
                int down = rig.anyMask & mask;
                bool hideWhole = (rig.wholeMask & down) != 0;
                rig.renderer.forceRenderingOff = hideWhole;
                if (rig.shadowRenderer != null) rig.shadowRenderer.forceRenderingOff = hideWhole;
                if (hideWhole || rig.vertexMasks == null || rig.vertexMasks.Length == 0) continue;
                if (down == 0)
                {
                    if (rig.source != null)
                    {
                        rig.filter.sharedMesh = rig.source;
                        if (rig.shadow != null) rig.shadow.sharedMesh = rig.source;
                    }
                    continue;
                }

                if (rig.hiddenMesh == null)
                {
                    rig.source = rig.filter.sharedMesh;
                    rig.rest = rig.source.vertices;
                    rig.vertices = new Vector3[rig.rest.Length];
                    rig.hiddenMesh = Instantiate(rig.source);
                    rig.hiddenMesh.name = rig.source.name + " (damaged rigging)";
                }
                for (int v = 0; v < rig.rest.Length; v++)
                    rig.vertices[v] = (rig.vertexMasks[v] & down) != 0 ? rig.rest[0] : rig.rest[v];
                rig.hiddenMesh.SetVertices(rig.vertices, 0, rig.vertices.Length,
                    MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                rig.filter.sharedMesh = rig.hiddenMesh;
                if (rig.shadow != null) rig.shadow.sharedMesh = rig.hiddenMesh;
            }

            if (yardRopes != null) yardRopes.SetHidden(mask, changed);
        }

        void FindRiggingShadows()
        {
            if (Looks.Off) return;
            foreach (var rig in standingRig)
            {
                if (rig.filter == null) continue;
                var shadow = rig.filter.transform.Find("ShadowLod");
                if (shadow == null) continue;
                rig.shadow = shadow.GetComponent<MeshFilter>();
                rig.shadowRenderer = shadow.GetComponent<Renderer>();
            }
        }

        internal bool SailRiggingHidden(int sail)
        {
            if (hiddenRigMask == 0 || sailMast == null) return false;
            int head = sailMast[sail], foot = sailFoot[sail];
            if (foot < 0) foot = ForeSailFootMast(sail);
            // Fallen sails are already frozen. An intact but leaning spar also loses its sheets.
            return Leaning(head) || Leaning(foot);

            bool Leaning(int i) => i >= 0 && (state[i].leanTarget != Quaternion.identity || state[i].lean != Quaternion.identity);
        }

        void UpdateForeSailLean()
        {
            if (Looks.Off || sails == null || sailMast == null) return;
            bool anyLean = false;
            foreach (var mast in state) anyLean |= !mast.down && mast.lean != Quaternion.identity;
            if (anyLean || updatingLeanSails) sails.MoveForeSailsWithMasts(this, sailMast, sailFoot);
            updatingLeanSails = anyLean;
        }

        internal int ForeSailFootMast(int sail) => sail < foreSailFootMasts.Length ? foreSailFootMasts[sail] : -1;

        internal Vector3 MastLeanShift(int mast, Vector3 point)
        {
            if (mast < 0 || IsDown(mast) || state[mast].lean == Quaternion.identity) return Vector3.zero;
            var parent = masts[mast].pivot.parent;
            var st = state[mast];
            Vector3 at = parent.InverseTransformPoint(transform.TransformPoint(point));
            Vector3 delta = st.lean * (at - st.homePos) + st.homePos - at;
            return transform.InverseTransformVector(parent.TransformVector(delta));
        }

        bool StayGone(int s)
        {
            var sail = sails.sails[s];
            if (BowspritDown && jibs.Contains(s)) return true;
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
            foreach (var rig in standingRig) if (rig.hiddenMesh != null) Destroy(rig.hiddenMesh);
            foreach (var slice in bowspritSlices) Destroy(slice);
            foreach (var fracture in fractureMeshes) Destroy(fracture);
        }

#if UNITY_EDITOR
        const float FastWithin = 1.6f;

        // Run on the finished ship model, before the resting rig transforms can change.
        public void BakeRigging()
        {
            var shipSails = GetComponent<ShipSails>();
            var shipHull = GetComponent<ShipHull>();
            var filters = GetComponentsInChildren<MeshFilter>(true);
            bool hasBowsprit = MeasureBowsprit(shipHull, filters, null, out var heel, out var tip, out _);
            var cuts = new (float mid, float top)[masts.Length];
            for (int i = 0; i < masts.Length; i++) cuts[i] = MastCuts(shipSails, masts[i].pivot);

            var owners = new Dictionary<MeshFilter, int>();
            for (int i = 0; i < masts.Length && i < 10; i++)
                foreach (var group in masts[i].rigging)
                {
                    if (group == null) continue;
                    foreach (var filter in group.GetComponentsInChildren<MeshFilter>(true))
                    {
                        owners.TryGetValue(filter, out int previous);
                        owners[filter] = previous | (1 << i);
                    }
                }

            var yards = GetComponent<ShipYardRopes>();
            var braceFilters = new HashSet<MeshFilter>();
            if (yards != null)
                foreach (var rope in yards.ropes)
                {
                    if (rope?.filter == null || rope.filter.sharedMesh == null) continue;
                    braceFilters.Add(rope.filter);
                    owners.TryGetValue(rope.filter, out int ownerBits);
                    int yardMask = YardBit(rope.yardA) | YardBit(rope.yardB);
                    int[] mask = FindRiggingMask(rope.filter, ownerBits, yardMask);
                    rope.Bake(mask);
                }

            var bindings = new List<RiggingMesh>();
            foreach (var filter in filters)
            {
                if (braceFilters.Contains(filter)) continue;
                if (!owners.TryGetValue(filter, out int bits))
                {
                    string name = filter.name;
                    if (!name.StartsWith("Shrouds_", StringComparison.Ordinal) &&
                        !name.StartsWith("Ratlines_", StringComparison.Ordinal) &&
                        !name.StartsWith("Stays_", StringComparison.Ordinal) &&
                        !name.StartsWith("Rigging_Mast", StringComparison.Ordinal)) continue;
                    int nearest = NearestMast(filter, name);
                    if (nearest >= 0) bits = 1 << nearest;
                }
                if (filter.sharedMesh == null || !filter.TryGetComponent(out Renderer renderer)) continue;
                int[] mask = FindRiggingMask(filter, bits, 0);
                int any = 0, whole = ~0;
                foreach (int value in mask) { any |= value; whole &= value; }
                if (any == 0) continue;
                bindings.Add(new RiggingMesh
                {
                    filter = filter, renderer = renderer, anyMask = any, wholeMask = whole,
                    vertexMasks = any == whole ? null : mask,
                });
            }
            standingRig = bindings.ToArray();

            foreSailFootMasts = new int[shipSails == null ? 0 : shipSails.sails.Length];
            for (int i = 0; i < foreSailFootMasts.Length; i++)
            {
                var sail = shipSails.sails[i];
                bool staysail = sail.frame == null && sail.kind == ShipSails.SailKind.Staysail;
                foreSailFootMasts[i] = staysail ? MastAt(sail.FootFast) : -1;
            }
            Debug.Log($"[Rigging] {name}: {standingRig.Length} standing meshes, {yards?.ropes.Length ?? 0} brace meshes baked", this);

            int MastAt(Vector3 point)
            {
                Vector3 world = transform.TransformPoint(point);
                float closest = FastWithin * FastWithin;
                int best = -1;
                for (int i = 0; i < masts.Length; i++)
                {
                    var pivot = masts[i].pivot;
                    if (pivot == null) continue;
                    Vector3 at = pivot.InverseTransformPoint(world);
                    float distance = at.x * at.x + at.z * at.z;
                    if (at.y < 0.8f || at.y > masts[i].length + 1.5f || distance >= closest) continue;
                    closest = distance;
                    best = i;
                }
                return best;
            }

            int YardBit(Transform yard)
            {
                if (yard == null) return 0;
                if (hasBowsprit && yard.name.IndexOf("sprit", StringComparison.OrdinalIgnoreCase) >= 0) return BowspritMask;
                for (int i = 0; i < masts.Length && i < 10; i++)
                {
                    var pivot = masts[i].pivot;
                    if (pivot == null || !yard.IsChildOf(pivot)) continue;
                    for (int j = 0; shipSails != null && j < shipSails.sails.Length; j++)
                        if (shipSails.sails[j].frame == yard)
                        {
                            int tier = shipSails.SailTier(j);
                            return PieceBit(i, tier == 1 && !float.IsNaN(cuts[i].top) ? 2 :
                                tier < 3 && !float.IsNaN(cuts[i].mid) ? 1 : 0);
                        }
                    return AtHeight(i, pivot.InverseTransformPoint(yard.position).y);
                }
                return 0;
            }

            int AtHeight(int mast, float height) =>
                PieceBit(mast, height > cuts[mast].top ? 2 : height > cuts[mast].mid ? 1 : 0);

            int[] FindRiggingMask(MeshFilter filter, int bits, int fixedMask)
            {
                Mesh mesh = filter.sharedMesh;
                int count = mesh.vertexCount;
                var masks = new int[count];
                int ownerMask = fixedMask;
                for (int i = 0; i < masts.Length && i < 10; i++)
                    if ((bits & (1 << i)) != 0) ownerMask |= PieceBit(i, 0);
                if (hasBowsprit && filter.name.StartsWith("JibLeads", StringComparison.Ordinal))
                    ownerMask |= BowspritMask;
                if (!mesh.isReadable)
                {
                    Array.Fill(masks, ownerMask);
                    return masks;
                }

                Vector3[] vertices = mesh.vertices;
                int[] roots = new int[count];
                var first = new Dictionary<Vector3, int>(count);
                for (int v = 0; v < count; v++)
                {
                    if (first.TryGetValue(vertices[v], out int same)) roots[v] = same;
                    else { first.Add(vertices[v], v); roots[v] = v; }
                }
                int[] triangles = mesh.triangles;
                for (int t = 0; t + 2 < triangles.Length; t += 3)
                {
                    int root = Root(triangles[t]);
                    roots[Root(triangles[t + 1])] = root;
                    roots[Root(triangles[t + 2])] = root;
                }

                Matrix4x4 toShip = transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                if (hasBowsprit)
                    for (int v = 0; v < count; v++)
                        if (AtBowsprit(toShip.MultiplyPoint3x4(vertices[v]), heel, tip)) masks[Root(v)] |= BowspritMask;

                int singleOwner = bits != 0 && (bits & (bits - 1)) == 0 ? Mathf.RoundToInt(Mathf.Log(bits, 2f)) : -1;
                // Short, disconnected pieces such as ratlines may never reach the mast axis.
                var lowest = singleOwner >= 0 ? new float[count] : null;
                if (lowest != null) Array.Fill(lowest, float.PositiveInfinity);
                for (int i = 0; i < masts.Length && i < 10; i++)
                {
                    var pivot = masts[i].pivot;
                    if (pivot == null) continue;
                    Matrix4x4 toMast = pivot.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                    for (int v = 0; v < count; v++)
                    {
                        Vector3 at = toMast.MultiplyPoint3x4(vertices[v]);
                        if (i == singleOwner)
                        {
                            int root = Root(v);
                            lowest[root] = Mathf.Min(lowest[root], at.y);
                        }
                        if (at.y < 0.3f || at.y > masts[i].length + 1.5f ||
                            at.x * at.x + at.z * at.z > FastWithin * FastWithin) continue;
                        masks[Root(v)] |= AtHeight(i, at.y);
                    }
                }

                for (int v = 0; v < count; v++)
                {
                    if (roots[v] != v) continue;
                    if (masks[v] == 0)
                        masks[v] = lowest != null && !float.IsPositiveInfinity(lowest[v]) ? AtHeight(singleOwner, lowest[v]) : ownerMask;
                    // Authored ownership also hides the mesh on a full fall or lean, even for
                    // short pieces whose geometry never reaches one of the recorded masts.
                    masks[v] |= ownerMask;
                }
                for (int v = 0; v < count; v++) masks[v] = masks[Root(v)];
                return masks;

                int Root(int v)
                {
                    while (roots[v] != v) v = roots[v] = roots[roots[v]];
                    return v;
                }
            }
        }

        static int PieceBit(int mast, int tier) => 1 << (mast * 3 + tier);

        int NearestMast(MeshFilter filter, string rig)
        {
            if (filter.sharedMesh == null) return -1;
            if ((rig.StartsWith("Shrouds_", StringComparison.Ordinal) || rig.StartsWith("Ratlines_", StringComparison.Ordinal)) &&
                masts.Length == 3)
            {
                if (rig.Contains("_Fore")) return 0;
                if (rig.Contains("_Main")) return 1;
                if (rig.Contains("_Mizzen")) return 2;
            }
            Vector3 world = filter.transform.TransformPoint(filter.sharedMesh.bounds.center);
            float distance = float.PositiveInfinity;
            int nearest = -1;
            for (int i = 0; i < masts.Length && i < 10; i++)
            {
                if (masts[i].pivot == null) continue;
                float d = Mathf.Abs(masts[i].pivot.InverseTransformPoint(world).z);
                if (d >= distance) continue;
                distance = d;
                nearest = i;
            }
            return nearest;
        }
#endif
    }
}
