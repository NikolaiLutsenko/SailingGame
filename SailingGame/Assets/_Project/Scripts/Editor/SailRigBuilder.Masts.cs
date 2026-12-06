using System.Collections.Generic;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Masts that can be shot away (any ship): each mast is cut through a little above the deck (a slightly different
    /// height for each mast). Everything above the cut that stands on that mast — the mast pieces, tops, crosstrees,
    /// caps, the yards (their pivots move under the mast), the gaff, flags — goes into one object turning about the cut.
    /// The standing rigging (shrouds and stays reaching down to the deck or to another mast) goes into separate objects
    /// that disappear when the mast falls. <see cref="ShipMasts"/> drives the fall.
    /// </summary>
    public static partial class SailRigBuilder
    {
        const float MastBreakAboveDeck = 2.2f;     // + 0..0.8 m, per mast
        const float MastColumnAlong = 1.6f;        // pieces within this distance along the ship belong to the mast
        const float MastColumnAcross = 6f;         // ... and this far to either side (crosstrees, the tops)

        const float RigCell = 0.35f;
        static Vector3Int Cell3(Vector3 p) => new Vector3Int(Mathf.FloorToInt(p.x / RigCell), Mathf.FloorToInt(p.y / RigCell), Mathf.FloorToInt(p.z / RigCell));

        static void AddCells3(Island isl, HashSet<Vector3Int> cells, float minY)
        {
            foreach (int v in IslandVertices(isl))
            {
                Vector3 p = isl.src.local[v];
                if (p.y > minY) cells.Add(Cell3(p));
            }
        }

        static bool Near3(HashSet<Vector3Int> cells, Vector3Int c)
        {
            if (cells.Count == 0) return false;
            for (int a = -1; a <= 1; a++)
            for (int b = -1; b <= 1; b++)
            for (int d = -1; d <= 1; d++)
                if (cells.Contains(new Vector3Int(c.x + a, c.y + b, c.z + d))) return true;
            return false;
        }

        static float MastHash(int i) => Mathf.Repeat(Mathf.Sin(i * 12.9898f + 3.1f) * 43758.5453f, 1f);

        static void BuildMasts(GameObject ship, ShipHull hull, List<Island> islands, List<List<Yard>> masts,
                               List<Transform> pivots, Transform rigRoot, List<Mesh> generated, List<YardRope> yardRopes)
        {
            int count = masts.Count;
            var axis = new Vector2[count];       // (x, z) of each mast
            var breakY = new float[count];
            var lowestYard = new float[count];
            for (int mi = 0; mi < count; mi++)
            {
                float z = 0f, low = float.MaxValue;
                foreach (var y in masts[mi]) { z += y.z; low = Mathf.Min(low, y.y); }
                axis[mi] = new Vector2(hull.centerX, z / masts[mi].Count);
                lowestYard[mi] = low;
                breakY[mi] = Mathf.Min(hull.deckY + MastBreakAboveDeck + 0.8f * MastHash(mi), low - 1.5f);
            }

            bool IsRope(Island i) => i.src.matName.Contains("Rope");
            bool IsSail(Island i) => i.src.matName.Contains(SailMaterial);
            bool Tall(Island i) => i.Size.y > 3f && i.Size.x < 1.5f && i.Size.z < 1.5f;

            // The lower mast standing up through the deck gives the true axis
            for (int mi = 0; mi < count; mi++)
            {
                Island best = null;
                foreach (var isl in islands)
                {
                    if (isl.used || IsRope(isl) || IsSail(isl) || !Tall(isl)) continue;
                    if (Mathf.Abs(isl.Center.z - axis[mi].y) > MastColumnAlong || Mathf.Abs(isl.Center.x - axis[mi].x) > 1f) continue;
                    if (isl.bounds.min.y > breakY[mi] || isl.bounds.max.y < breakY[mi]) continue;
                    if (best == null || isl.Size.y > best.Size.y) best = isl;
                }
                if (best != null) axis[mi] = new Vector2(best.Center.x, best.Center.z);
            }

            bool InColumn(Bounds b, int mi) =>
                b.min.z > axis[mi].y - MastColumnAlong && b.max.z < axis[mi].y + MastColumnAlong &&
                b.min.x > axis[mi].x - MastColumnAcross && b.max.x < axis[mi].x + MastColumnAcross;

            var wreck = new List<Island>[count];
            var tops = new float[count];
            for (int mi = 0; mi < count; mi++) { wreck[mi] = new List<Island>(); tops[mi] = breakY[mi]; }
            int cutTris = 0;

            // ---- 1. What falls: the mast through the cut (triangles above it) and every piece in the mast's column above it
            foreach (var isl in islands)
            {
                if (isl.used || IsSail(isl)) continue;
                var s = isl.src;
                for (int mi = 0; mi < count; mi++)
                {
                    float by = breakY[mi];
                    if (!IsRope(isl) && Tall(isl) && Mathf.Abs(isl.Center.z - axis[mi].y) < MastColumnAlong &&
                        Mathf.Abs(isl.Center.x - axis[mi].x) < 1f && isl.bounds.min.y < by && isl.bounds.max.y > by)
                    {
                        var part = new Island { src = s, bounds = isl.bounds };
                        foreach (int t in isl.triStarts)
                        {
                            if (s.removed[t / 3]) continue;
                            float cy = (s.local[s.tris[t]].y + s.local[s.tris[t + 1]].y + s.local[s.tris[t + 2]].y) / 3f;
                            if (cy <= by) continue;
                            part.triStarts.Add(t);
                            s.removed[t / 3] = true;
                        }
                        if (part.triStarts.Count > 0) { wreck[mi].Add(part); cutTris += part.triStarts.Count; }
                        tops[mi] = Mathf.Max(tops[mi], isl.bounds.max.y);
                        break;
                    }
                    if (InColumn(isl.bounds, mi) && isl.bounds.min.y > by + 1f)
                    {
                        wreck[mi].Add(isl);
                        isl.used = true;
                        tops[mi] = Mathf.Max(tops[mi], isl.bounds.max.y);
                        break;
                    }
                }
            }

            // ---- 2. Space taken by each falling mast (its pieces, yards, furled sails), in small cells
            var cells = new HashSet<Vector3Int>[count];
            for (int mi = 0; mi < count; mi++)
            {
                cells[mi] = new HashSet<Vector3Int>();
                foreach (var isl in wreck[mi]) AddCells3(isl, cells[mi], breakY[mi]);
                foreach (var y in masts[mi])
                {
                    foreach (var isl in y.parts) AddCells3(isl, cells[mi], breakY[mi]);
                    foreach (var isl in y.bundle) AddCells3(isl, cells[mi], breakY[mi]);
                }
            }

            // ---- 3. Rigging: anything left up in the rig that touches a falling mast (shrouds, stays, braces from the
            // yardarms, blocks...) disappears when any mast it touches falls. A second pass catches what hangs on those
            // (blocks on a stay) — only pieces entirely up in the air, so nothing on deck goes with them.
            var rigging = new Dictionary<int, List<Island>>();
            var riggingCells = new Dictionary<int, HashSet<Vector3Int>>();
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (var isl in islands)
                {
                    if (isl.used || IsSail(isl) || isl.bounds.max.y < hull.deckY + 1.5f) continue;
                    if (pass == 1 && isl.bounds.min.y < hull.deckY + 3f) continue;
                    int mask = 0;
                    foreach (int v in IslandVertices(isl))
                    {
                        Vector3 p = isl.src.local[v];
                        var c = Cell3(p);
                        for (int mi = 0; mi < count; mi++)
                            if ((mask & (1 << mi)) == 0 && p.y > breakY[mi] + 0.3f && Near3(cells[mi], c)) mask |= 1 << mi;
                        if (pass == 1)
                            foreach (var kv in riggingCells)
                                if ((mask & kv.Key) != kv.Key && Near3(kv.Value, c)) mask |= kv.Key;
                    }
                    if (mask == 0) continue;
                    if (!rigging.TryGetValue(mask, out var list)) { rigging[mask] = list = new List<Island>(); }
                    list.Add(isl);
                    isl.used = true;
                    if (pass == 0)
                    {
                        if (!riggingCells.TryGetValue(mask, out var rc)) riggingCells[mask] = rc = new HashSet<Vector3Int>();
                        AddCells3(isl, rc, float.MinValue);
                    }
                }
            }
            // Objects: one per mast (pivot on the cut), the yards move under it; rigging stays on the ship
            var mastObjects = new ShipMasts.Mast[count];
            for (int mi = 0; mi < count; mi++)
            {
                var pivot = new GameObject($"Mast{mi + 1}").transform;
                pivot.SetParent(rigRoot, false);
                pivot.localPosition = new Vector3(axis[mi].x, breakY[mi], axis[mi].y);
                MakePart(pivot, "Wreck", wreck[mi], Vector3.zero, Quaternion.identity, generated);
                string prefix = $"Mast{mi + 1}_Yard";
                foreach (var y in pivots)
                    if (y.name.StartsWith(prefix)) y.SetParent(pivot, true);
                foreach (var y in masts[mi]) tops[mi] = Mathf.Max(tops[mi], y.y);
                mastObjects[mi] = new ShipMasts.Mast
                {
                    name = pivot.name, pivot = pivot, length = tops[mi] - breakY[mi], rigging = new List<GameObject>(),
                };
            }
            int ropes = 0;
            foreach (var kv in rigging)
            {
                string name = "Rigging";
                for (int mi = 0; mi < count; mi++) if ((kv.Key & (1 << mi)) != 0) name += $"_Mast{mi + 1}";
                var go = MakePart(rigRoot, name, kv.Value, Vector3.zero, Quaternion.identity, generated).gameObject;
                for (int mi = 0; mi < count; mi++) if ((kv.Key & (1 << mi)) != 0) mastObjects[mi].rigging.Add(go);
                ropes += kv.Value.Count;
            }

            // Ropes led to a yardarm: stretched to follow their yard(s) (ShipYardRopes), one object per yard(s) and
            // masts they hang on; gone when their yard's mast, or any mast they touch, falls
            var ropeGroups = new Dictionary<(Yard, Yard, int), List<YardRope>>();
            foreach (var r in yardRopes)
            {
                int mask = 0;
                for (int mi = 0; mi < count; mi++)
                    if (masts[mi].Contains(r.yardA) || masts[mi].Contains(r.yardB)) mask |= 1 << mi;
                foreach (int v in IslandVertices(r.island))
                {
                    Vector3 p = r.island.src.local[v];
                    var c = Cell3(p);
                    for (int mi = 0; mi < count; mi++)
                        if ((mask & (1 << mi)) == 0 && p.y > breakY[mi] + 0.3f && Near3(cells[mi], c)) mask |= 1 << mi;
                }
                var key = (r.yardA, r.yardB, mask);
                if (!ropeGroups.TryGetValue(key, out var group)) ropeGroups[key] = group = new List<YardRope>();
                group.Add(r);
            }
            var ropeEntries = new List<ShipYardRopes.Rope>();
            int ropesFollowing = 0;
            foreach (var kv in ropeGroups)
            {
                var (yardA, yardB, mask) = kv.Key;
                var parts = new List<Island>();
                var endsA = new List<Vector3>();
                var endsB = new List<Vector3>();
                foreach (var r in kv.Value) { parts.Add(r.island); endsA.Add(r.endA); endsB.Add(r.endB); }
                var t = MakePart(rigRoot, $"YardRopes{ropeEntries.Count + 1}", parts, Vector3.zero, Quaternion.identity, generated);
                var entry = new ShipYardRopes.Rope
                {
                    filter = t.GetComponent<MeshFilter>(), source = t.GetComponent<MeshFilter>()?.sharedMesh, endsA = endsA.ToArray(), endsB = endsB.ToArray(),
                    yardA = yardA != null ? yardA.pivot : null, yardB = yardB != null ? yardB.pivot : null,
                };
                // Rest pose of each yard seen from the rope (rope objects sit at the rig root, identity)
                if (entry.yardA != null) entry.restA = t.worldToLocalMatrix * entry.yardA.localToWorldMatrix;
                if (entry.yardB != null) entry.restB = t.worldToLocalMatrix * entry.yardB.localToWorldMatrix;
                if (entry.filter == null || (entry.yardA == null && entry.yardB == null)) continue;
                ropeEntries.Add(entry);
                ropesFollowing += kv.Value.Count;
                for (int mi = 0; mi < count; mi++) if ((mask & (1 << mi)) != 0) mastObjects[mi].rigging.Add(t.gameObject);
            }
            var ropeComp = ship.GetComponent<ShipYardRopes>();
            if (ropeComp == null) ropeComp = ship.AddComponent<ShipYardRopes>();
            ropeComp.ropes = ropeEntries.ToArray();

            var comp = ship.GetComponent<ShipMasts>();
            if (comp == null) comp = ship.AddComponent<ShipMasts>();
            comp.masts = mastObjects;
            for (int mi = 0; mi < count; mi++)
                Debug.Log($"Masts: Mast{mi + 1} cut at {breakY[mi] - hull.deckY:F1} m above the deck, {mastObjects[mi].length:F1} m above the cut, " +
                          $"{wreck[mi].Count} pieces, {mastObjects[mi].rigging.Count} rigging groups");
            Debug.Log($"Masts: {count} masts, {cutTris} mast triangles cut, {ropes} rigging ropes, {ropesFollowing} ropes follow the yards ({ropeEntries.Count} objects).");
        }
    }
}
