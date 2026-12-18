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
        const int BowspritMask = 1 << 30;

        class RopeMesh
        {
            public MeshFilter filter;       // null = a rope of ShipYardRopes
            public int yardRope;
            public Mesh own;
            public Vector3[] rest, now;
            public RopeLayout layout;
            public Vector3[] shiftA, shiftB;
            public bool[] snapped, hidden;
            public Renderer fallback;
            public bool fallbackEnabled;
            public int fallbackMask, down;                // what it was last drawn without
        }

        sealed class RopeLayout
        {
            public int[] parts, roots;
            public int mask;
            public float[] along;
            public RopeEnds[] ends;
        }

        struct RopeEnds
        {
            public Vector3 a, b, localA, localB;
            public int pieceA, pieceB, unresolvedMask;
        }

        List<RopeMesh> ropeMeshes;
        ShipYardRopes yardRopes;
        bool ropesLean;
        float nextWreckRopePose;
        // The same model's ships: worked out once
        static readonly Dictionary<(Mesh mesh, int mast, Vector3Int origin, Vector3Int up, Vector3Int right), RopeLayout> RopeParts =
            new Dictionary<(Mesh, int, Vector3Int, Vector3Int, Vector3Int), RopeLayout>();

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
                    var parts = PartsOf(r.source, rest, r.filter.transform, -1);
                    if (parts != null) ropeMeshes.Add(new RopeMesh { yardRope = k, layout = parts });
                }
            for (int mast = 0; mast < masts.Length && mast < 10; mast++)
                foreach (var go in masts[mast].rigging)
                {
                    if (go == null || go.name == "JibLeads") continue;
                    foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true)) TrackStandingRope(mf, mast, seen);
                }

            // Some imported variants have named rigging but no corresponding entry on the mast.
            foreach (var mf in GetComponentsInChildren<MeshFilter>(true))
            {
                if (seen.Contains(mf) || mf.sharedMesh == null) continue;
                string rig = mf.name;
                if (!rig.StartsWith("Shrouds_") && !rig.StartsWith("Ratlines_") && !rig.StartsWith("Stays_") && !rig.StartsWith("Rigging_Mast"))
                    continue;
                int owner = FindImportedRigOwner(mf, rig);
                if (owner >= 0) TrackStandingRope(mf, owner, seen);
            }
        }

        void TrackStandingRope(MeshFilter filter, int mast, HashSet<MeshFilter> seen)
        {
            if (!seen.Add(filter) || filter.sharedMesh == null) return;
            if (filter.sharedMesh.isReadable)
            {
                var layout = PartsOf(filter.sharedMesh, null, filter.transform, mast);
                if (layout != null)
                {
                    ropeMeshes.Add(new RopeMesh { filter = filter, layout = layout });
                    return;
                }
            }
            if (filter.TryGetComponent(out Renderer renderer))
                ropeMeshes.Add(new RopeMesh { filter = filter, fallback = renderer, fallbackEnabled = renderer.enabled, fallbackMask = 7 << (mast * 3) });
        }

        int FindImportedRigOwner(MeshFilter filter, string rig)
        {
            if ((rig.StartsWith("Shrouds_") || rig.StartsWith("Ratlines_")) && masts.Length == 3)
            {
                if (rig.Contains("_Fore")) return 0;
                if (rig.Contains("_Main")) return 1;
                if (rig.Contains("_Mizzen")) return 2;
            }
            Vector3 world = filter.transform.TransformPoint(filter.sharedMesh.bounds.center);
            float closest = float.PositiveInfinity;
            int best = -1;
            for (int i = 0; i < masts.Length && i < 10; i++)
            {
                if (masts[i].pivot == null) continue;
                float distance = Mathf.Abs(masts[i].pivot.InverseTransformPoint(world).z);
                if (distance >= closest) continue;
                closest = distance;
                best = i;
            }
            return best;
        }

        RopeLayout PartsOf(Mesh mesh, Vector3[] v, Transform at, int owner)
        {
            Matrix4x4 toShip = transform.worldToLocalMatrix * at.localToWorldMatrix;
            var key = (mesh, owner, Vector3Int.RoundToInt(toShip.MultiplyPoint3x4(Vector3.zero) * 20f),
                Vector3Int.RoundToInt(toShip.MultiplyVector(Vector3.up) * 1000f),
                Vector3Int.RoundToInt(toShip.MultiplyVector(Vector3.right) * 1000f));
            if (RopeParts.TryGetValue(key, out var known)) return known;
            bool fixedRope = v == null;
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
            if (HasBowsprit)
            {
                for (int i = 0; i < v.Length; i++)
                {
                    if (!AtBowsprit(toShip.MultiplyPoint3x4(v[i]))) continue;
                    mask[Find(i)] |= BowspritMask;
                    any = true;
                }
            }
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
            if (!any && owner < 0) return RopeParts[key] = null;
            for (int i = 0; i < v.Length; i++) root[i] = Find(i);
            for (int i = 0; i < v.Length; i++) mask[i] = mask[root[i]];
            var layout = new RopeLayout { parts = mask };
            bool ownShrouds = at.name.StartsWith("Shrouds_", System.StringComparison.Ordinal)
                || at.name.StartsWith("Ratlines_", System.StringComparison.Ordinal)
                || (owner >= 0 && at.name == $"Rigging_Mast{owner + 1}");
            if (fixedRope) BuildFixedRopeEnds(layout, root, v, toShip, owner, ownShrouds, at.name == "MizzenLeads");
            foreach (int bits in mask) layout.mask |= bits;
            return RopeParts[key] = layout;
        }

        void BuildFixedRopeEnds(RopeLayout layout, int[] roots, Vector3[] vertices, Matrix4x4 toShip, int owner,
                                bool ownShrouds, bool mizzenLeads)
        {
            int releaseMask = mizzenLeads && owner >= 0 ? 1 << (owner * 3) : 0;
            var spar = releaseMask != 0 ? masts[owner].lowerSpars : null;
            ShipSails.Sail sail = null;
            if (spar != null && sails != null)
                foreach (var candidate in sails.sails)
                    if (candidate.kind == ShipSails.SailKind.Gaff && candidate.frame == spar)
                    {
                        sail = candidate;
                        break;
                    }
            Matrix4x4 toHull = sail != null ? transform.worldToLocalMatrix * spar.localToWorldMatrix : Matrix4x4.identity;
            Vector3 peak = sail != null ? toHull.MultiplyPoint3x4(sail.p2) : Vector3.zero;
            Vector3 clew = sail != null ? toHull.MultiplyPoint3x4(sail.p3) : Vector3.zero;

            // Seek the two far ends of each connected rope. The span between them supplies a weight per vertex.
            int count = vertices.Length;
            var endA = (int[])roots.Clone();
            var endB = (int[])roots.Clone();
            for (int i = 0; i < count; i++)
            {
                int root = roots[i];
                Vector3 from = vertices[root];
                if ((vertices[i] - from).sqrMagnitude > (vertices[endA[root]] - from).sqrMagnitude) endA[root] = i;
            }
            for (int i = 0; i < count; i++)
            {
                int root = roots[i];
                Vector3 from = vertices[endA[root]];
                if ((vertices[i] - from).sqrMagnitude > (vertices[endB[root]] - from).sqrMagnitude) endB[root] = i;
            }

            layout.roots = roots;
            layout.along = new float[count];
            layout.ends = new RopeEnds[count];
            for (int i = 0; i < count; i++)
            {
                int root = roots[i];
                Vector3 a = vertices[endA[root]], b = vertices[endB[root]];
                Vector3 span = b - a;
                layout.along[i] = Mathf.Clamp01(Vector3.Dot(vertices[i] - a, span) / Mathf.Max(0.0001f, span.sqrMagnitude));
                if (root != i) continue;
                Vector3 shipA = toShip.MultiplyPoint3x4(a), shipB = toShip.MultiplyPoint3x4(b);
                int pieceA = PieceAt(shipA), pieceB = PieceAt(shipB);
                int fallback = UnresolvedRopeMask(owner, shipA, pieceA, ownShrouds)
                    | UnresolvedRopeMask(owner, shipB, pieceB, ownShrouds);
                layout.ends[i] = new RopeEnds
                {
                    a = shipA, b = shipB, pieceA = pieceA, pieceB = pieceB, unresolvedMask = fallback | releaseMask,
                    localA = FixedRopeLocal(pieceA, shipA), localB = FixedRopeLocal(pieceB, shipB)
                };
            }
            if (releaseMask != 0)
                for (int i = 0; i < layout.parts.Length; i++) layout.parts[i] |= releaseMask;
            BindShroudPanels(layout, vertices, toShip, owner, ownShrouds);

            int PieceAt(Vector3 point)
            {
                const float tipDistanceSq = 0.65f * 0.65f;
                if (sail != null && ((point - peak).sqrMagnitude < tipDistanceSq ||
                                     (point - clew).sqrMagnitude < tipDistanceSq))
                    return owner * 3;
                return FixedRopePiece(point);
            }
        }

        int UnresolvedRopeMask(int owner, Vector3 point, int piece, bool ownShrouds)
        {
            if (owner < 0 || hull == null || masts[owner].pivot == null || point.y <= hull.deckY + 1.3f) return 0;
            if (piece >= 0 && (!ownShrouds || piece / 3 == owner)) return 0;
            float h = masts[owner].pivot.InverseTransformPoint(transform.TransformPoint(point)).y;
            int tier = HasPart(owner, PartTopgallant) && h > parts[owner, PartTopgallant].cutY ? 2
                : HasPart(owner, PartTopmast) && h > parts[owner, PartTopmast].cutY ? 1 : 0;
            return 1 << (owner * 3 + tier);
        }

        sealed class ShroudPanel
        {
            public int root = -1, count;
            public Vector3 bottom, top, minBottom, maxBottom, minTop, maxTop;

            public void Add(int id, Vector3 low, Vector3 high)
            {
                if (root < 0)
                {
                    root = id;
                    minBottom = maxBottom = low;
                    minTop = maxTop = high;
                }
                minBottom = Vector3.Min(minBottom, low);
                maxBottom = Vector3.Max(maxBottom, low);
                minTop = Vector3.Min(minTop, high);
                maxTop = Vector3.Max(maxTop, high);
                bottom += low;
                top += high;
                count++;
            }

            public bool ContainsRung(Vector3 low, Vector3 high)
            {
                if (root < 0 || high.y - low.y > 0.75f || (high - low).sqrMagnitude > 40f) return false;
                Vector3 centre = (low + high) * 0.5f;
                float t = Mathf.InverseLerp(bottom.y, top.y, centre.y);
                if (t <= 0.025f || t >= 0.99f) return false;
                Vector3 min = Vector3.Lerp(minBottom, minTop, t) - new Vector3(1.1f, 0f, 1.4f);
                Vector3 max = Vector3.Lerp(maxBottom, maxTop, t) + new Vector3(1.1f, 0f, 1.4f);
                return centre.x >= min.x && centre.x <= max.x && centre.z >= min.z && centre.z <= max.z;
            }
        }

        void BindShroudPanels(RopeLayout layout, Vector3[] vertices, Matrix4x4 toShip, int owner, bool ownShrouds)
        {
            if (owner < 0 || masts[owner].pivot == null) return;
            var pivot = masts[owner].pivot;
            Matrix4x4 toMast = pivot.worldToLocalMatrix * transform.localToWorldMatrix;
            Matrix4x4 mastToShip = toMast.inverse;
            float cap = HasPart(owner, PartTopmast) ? parts[owner, PartTopmast].cutY : masts[owner].length * 0.72f;
            var panels = new[] { new ShroudPanel(), new ShroudPanel() };
            var panelOf = new ShroudPanel[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                if (layout.roots[i] != i) continue;
                var ends = layout.ends[i];
                Vector3 low = toMast.MultiplyPoint3x4(ends.a), high = toMast.MultiplyPoint3x4(ends.b);
                if (low.y > high.y) (low, high) = (high, low);
                if (low.y > Mathf.Max(3.5f, cap * 0.2f) || Mathf.Abs(low.x) < 1.1f || high.y - low.y < cap * 0.48f ||
                    high.y < cap * 0.66f || high.y > cap + 0.8f || Mathf.Abs(high.x) > Mathf.Max(2.8f, cap * 0.13f) ||
                    Mathf.Abs(high.z) > Mathf.Max(2.6f, cap * 0.15f)) continue;
                var panel = panels[low.x < 0f ? 0 : 1];
                panel.Add(i, low, high);
                panelOf[i] = panel;
            }

            if (ownShrouds)
                for (int side = 0; side < panels.Length; side++)
                    if (panels[side].root < 0)
                        SeedImportedShroudPanel(layout, toMast, cap, side, panels[side], panelOf);

            int bit = 1 << (owner * 3);
            foreach (var panel in panels)
            {
                if (panel.root < 0) continue;
                panel.bottom /= panel.count;
                panel.top /= panel.count;
                Vector3 foot = mastToShip.MultiplyPoint3x4(panel.bottom), peak = mastToShip.MultiplyPoint3x4(panel.top);
                layout.ends[panel.root] = new RopeEnds { a = foot, b = peak, pieceA = -1, pieceB = owner * 3, localA = foot, localB = panel.top };
            }
            for (int i = 0; i < vertices.Length; i++)
            {
                if (layout.roots[i] != i || panelOf[i] != null) continue;
                var ends = layout.ends[i];
                Vector3 low = toMast.MultiplyPoint3x4(ends.a), high = toMast.MultiplyPoint3x4(ends.b);
                if (low.y > high.y) (low, high) = (high, low);
                var panel = panels[low.x + high.x < 0f ? 0 : 1];
                if (!panel.ContainsRung(low, high)) continue;
                panelOf[i] = panel;
            }
            Matrix4x4 localToMast = toMast * toShip;
            for (int i = 0; i < vertices.Length; i++)
            {
                int root = layout.roots[i];
                var panel = panelOf[root];
                if (panel == null)
                {
                    layout.parts[i] |= layout.ends[root].unresolvedMask;
                    continue;
                }
                layout.roots[i] = panel.root;
                layout.parts[i] = bit;
                layout.along[i] = Mathf.InverseLerp(panel.bottom.y, panel.top.y, localToMast.MultiplyPoint3x4(vertices[i]).y);
            }
        }

        static void SeedImportedShroudPanel(RopeLayout layout, Matrix4x4 toMast, float cap, int side,
                                            ShroudPanel panel, ShroudPanel[] panelOf)
        {
            // Reconstruct the lower set from the shortest deck-to-mast tier when the imported cap does not match.
            float tierTop = float.PositiveInfinity;
            for (int i = 0; i < layout.ends.Length; i++)
                if (IsCandidate(i, out _, out Vector3 high)) tierTop = Mathf.Min(tierTop, high.y);
            if (float.IsPositiveInfinity(tierTop)) return;
            for (int i = 0; i < layout.ends.Length; i++)
            {
                if (!IsCandidate(i, out Vector3 low, out Vector3 high) || high.y > tierTop + 2f) continue;
                panel.Add(i, low, high);
                panelOf[i] = panel;
            }

            bool IsCandidate(int i, out Vector3 low, out Vector3 high)
            {
                var ends = layout.ends[i];
                low = toMast.MultiplyPoint3x4(ends.a);
                high = toMast.MultiplyPoint3x4(ends.b);
                if (low.y > high.y) (low, high) = (high, low);
                return layout.roots[i] == i && panelOf[i] == null
                    && (low.x < 0f ? 0 : 1) == side && Mathf.Abs(low.x) >= 0.8f
                    && low.y <= Mathf.Max(5f, cap * 0.28f) && high.y - low.y >= Mathf.Max(5f, cap * 0.26f)
                    && Mathf.Abs(high.x) <= Mathf.Abs(low.x) * 0.85f;
            }
        }

        internal int RopeEndMast(Vector3 point)
        {
            Vector3 world = transform.TransformPoint(point);
            float nearest = FastWithin * FastWithin;
            int best = -1;
            for (int i = 0; i < masts.Length; i++)
            {
                var pivot = masts[i].pivot;
                if (pivot == null) continue;
                var st = state[i];
                Vector3 at = Quaternion.Inverse(st.homeRot) * (pivot.parent.InverseTransformPoint(world) - st.homePos);
                float fromAxis = at.x * at.x + at.z * at.z;
                if (at.y < 0.8f || at.y > masts[i].length + 1.5f || fromAxis >= nearest) continue;
                nearest = fromAxis;
                best = i;
            }
            return best;
        }

        internal Vector3 RopeEndShift(int mast, Vector3 point)
        {
            if (mast < 0 || IsDown(mast) || state[mast].lean == Quaternion.identity) return Vector3.zero;
            var parent = masts[mast].pivot.parent;
            var st = state[mast];
            Vector3 at = parent.InverseTransformPoint(transform.TransformPoint(point));
            Vector3 delta = st.lean * (at - st.homePos) + st.homePos - at;
            return transform.InverseTransformVector(parent.TransformVector(delta));
        }

        int FixedRopePiece(Vector3 point)
        {
            if (AtBowsprit(point)) return 30;
            int mast = RopeEndMast(point);
            if (mast < 0 || mast >= 10) return -1;
            float h = masts[mast].pivot.InverseTransformPoint(transform.TransformPoint(point)).y;
            if (HasPart(mast, PartTopgallant) && h > parts[mast, PartTopgallant].cutY) return mast * 3 + 2;
            if (HasPart(mast, PartTopmast) && h > parts[mast, PartTopmast].cutY) return mast * 3 + 1;
            return mast * 3;
        }

        Transform FixedRopePivot(int piece)
        {
            if (piece < 0) return null;
            if (piece == 30) return bowsprit;
            int mast = piece / 3, tier = piece % 3;
            return tier == 0 ? masts[mast].pivot : parts[mast, tier - 1].pivot;
        }

        Vector3 FixedRopeLocal(int piece, Vector3 point)
        {
            var pivot = FixedRopePivot(piece);
            return pivot != null ? pivot.InverseTransformPoint(transform.TransformPoint(point)) : point;
        }

        Vector3 FixedRopePosition(int piece, Vector3 rest, Vector3 local)
        {
            var pivot = FixedRopePivot(piece);
            return pivot != null ? transform.InverseTransformPoint(pivot.TransformPoint(local)) : rest;
        }

        bool ManagedStandingRig(GameObject rig)
        {
            if (ropeMeshes == null) return false;
            foreach (var rope in ropeMeshes)
                if (rope.filter != null && rope.layout?.ends != null && rope.filter.transform.IsChildOf(rig.transform)) return true;
            return false;
        }

        bool WreckRopesMoving()
        {
            if (BowspritDown && (BowspritRaising || bowspritFallAge < 5f)) return true;
            for (int i = 0; i < masts.Length; i++)
            {
                var st = state[i];
                if (st.down && (st.raising || !st.landed || Time.time - st.landedAt < 1.5f)) return true;
                for (int p = 0; p < 2; p++)
                {
                    if (!IsPartDown(i, p)) continue;
                    var part = parts[i, p];
                    if (part.raising || (st.down ? !part.settled : part.movingFor < 5f)) return true;
                }
            }
            return false;
        }

        /// <summary>A surviving fixed rope follows its ends until it exceeds twice its original length.</summary>
        void UpdateRopes(bool leanChanged = false, bool followWreck = false)
        {
            if (ropeMeshes == null || state == null) return;
            if (leanChanged)
            {
                bool anyLean = false;
                foreach (var mast in state) anyLean |= !mast.down && mast.lean != Quaternion.identity;
                leanChanged = anyLean || ropesLean;
                ropesLean = anyLean;
                if (leanChanged && sails != null) sails.MoveForeSailsWithMasts(this, sailMast, sailFoot);
            }
            int down = BowspritDown ? BowspritMask : 0;
            for (int i = 0; i < masts.Length && i < 10; i++)
            {
                if (state[i].down) down |= 7 << (i * 3);
                if (IsPartDown(i, PartTopmast)) down |= 6 << (i * 3);
                if (IsPartDown(i, PartTopgallant)) down |= 4 << (i * 3);
            }

            foreach (var r in ropeMeshes)
            {
                if (r.fallback != null)
                {
                    int missing = r.fallbackMask & down;
                    bool wholeMast = missing == r.fallbackMask;
                    r.fallback.enabled = r.fallbackEnabled && !wholeMast;
                    continue;
                }
                bool maskChanged = r.down != down;
                bool move = leanChanged || (followWreck && (r.layout.mask & down) != 0 && r.filter != null);
                if (!maskChanged && !move) continue;
                r.down = down;
                var layout = r.layout;
                if (r.filter == null)
                {
                    if (yardRopes == null) continue;
                    if (maskChanged) yardRopes.SetGone(r.yardRope, layout.parts, down);
                    if (leanChanged) yardRopes.UpdateStandingEnds(r.yardRope, this);
                    continue;
                }
                if (layout.ends == null) continue;
                if (r.own == null)
                {
                    var source = r.filter.sharedMesh;
                    r.rest = source.vertices;
                    r.now = new Vector3[r.rest.Length];
                    r.shiftA = new Vector3[r.rest.Length];
                    r.shiftB = new Vector3[r.rest.Length];
                    r.hidden = new bool[r.rest.Length];
                    r.snapped = new bool[r.rest.Length];
                    r.own = Instantiate(source);
                    r.own.name = source.name + " (ropes)";
                    r.own.MarkDynamic();
                    r.filter.sharedMesh = r.own;
                }

                Matrix4x4 toRope = r.filter.transform.worldToLocalMatrix * transform.localToWorldMatrix;
                for (int i = 0; i < layout.ends.Length; i++)
                {
                    if (layout.roots[i] != i) continue;
                    var ends = layout.ends[i];
                    int affected = layout.parts[i] & down;
                    int tipA = ends.pieceA < 0 ? 0 : 1 << ends.pieceA;
                    int tipB = ends.pieceB < 0 ? 0 : 1 << ends.pieceB;
                    Vector3 a = FixedRopePosition(ends.pieceA, ends.a, ends.localA);
                    Vector3 b = FixedRopePosition(ends.pieceB, ends.b, ends.localB);
                    if (affected == 0) r.snapped[i] = false;
                    else if (((tipA | tipB) & affected) != 0 && (a - b).sqrMagnitude > 4f * (ends.a - ends.b).sqrMagnitude)
                        r.snapped[i] = true;
                    r.hidden[i] = affected != 0 && (r.snapped[i] || ((tipA | tipB) & affected) == 0 || (ends.unresolvedMask & down) != 0);
                    r.shiftA[i] = toRope.MultiplyVector(a - ends.a);
                    r.shiftB[i] = toRope.MultiplyVector(b - ends.b);
                }
                for (int i = 0; i < r.rest.Length; i++)
                {
                    int root = layout.roots[i];
                    r.now[i] = r.hidden[root] ? r.rest[0] : r.rest[i] + Vector3.Lerp(r.shiftA[root], r.shiftB[root], layout.along[i]);
                }
                r.own.SetVertices(r.now, 0, r.now.Length, MeshUpdateFlags.DontValidateIndices);
                r.own.RecalculateBounds();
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
            if (ropeMeshes != null) foreach (var r in ropeMeshes) if (r.own != null) Destroy(r.own);
            foreach (var slice in bowspritSlices) Destroy(slice);
            foreach (var fracture in fractureMeshes) Destroy(fracture);
        }
    }
}
