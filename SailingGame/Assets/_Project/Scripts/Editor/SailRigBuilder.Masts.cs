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
                               List<Transform> pivots, Transform rigRoot, List<Mesh> generated, List<YardRope> yardRopes,
                               List<ShipSails.Sail> sails, List<Island> mizzenStructure)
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
            var jibLuffs = new List<Line3>();
            var mizzenSpars = new List<Line3>();
            foreach (var sail in sails)
            {
                if (sail.name == "Jib" || sail.name == "FlyingJib")
                    jibLuffs.Add(new Line3 { a = sail.p0, b = sail.p1 });
                if (sail.kind == ShipSails.SailKind.Gaff)
                {
                    mizzenSpars.Add(new Line3 { a = sail.p1, b = sail.p2 });
                    mizzenSpars.Add(new Line3 { a = sail.p0, b = sail.p3 });
                }
            }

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

            bool IsMastPlatform(Island island, int mast)
            {
                if (!island.src.matName.Contains("Plank") || island.Size.y > 0.4f || island.Size.x < 1.25f)
                    return false;
                // An aft lip or crosspiece can protrude beyond the narrow mast column.
                return Mathf.Abs(island.Center.x - axis[mast].x) < 0.35f &&
                    Mathf.Abs(island.bounds.min.z - axis[mast].y) < MastColumnAlong + 0.25f &&
                    Mathf.Abs(island.bounds.max.z - axis[mast].y) < MastColumnAlong + 0.25f;
            }

            bool IsFixedHelm(Island island)
            {
                // The imported wheel and its stand sit directly abaft the mizzen.
                // Their upper handles overlap the mast and standing-rig search bounds.
                if (count == 0 || !island.src.matName.Contains("WoodPlain_02")) return false;
                Bounds b = island.bounds;
                Vector2 mizzen = axis[count - 1];
                float aft = (mizzen.y - b.center.z) * hull.bowSign;
                return aft - b.extents.z >= 1.2f && aft + b.extents.z <= 2.3f &&
                    Mathf.Abs(b.center.x - mizzen.x) + b.extents.x <= 1.1f &&
                    b.min.y >= 2.85f && b.max.y <= 4.95f;
            }

            bool IsFixedDeckRope(Island island) => IsRope(island) &&
                (island.src.matName.Contains("CannonRope") ||
                 (island.bounds.max.y < hull.deckY + 5.5f && island.Size.z > 8f));

            var shroudLines = new List<(Line3 line, int mast)>();
            foreach (var island in islands)
            {
                if (island.used || !IsRope(island) || IsFixedDeckRope(island) || island.Size.y < 3.5f) continue;
                var source = island.src;
                foreach (int triangle in island.triStarts)
                for (int edge = 0; edge < 3; edge++)
                {
                    Vector3 low = source.local[source.tris[triangle + edge]];
                    Vector3 high = source.local[source.tris[triangle + (edge + 1) % 3]];
                    if (low.y > high.y) (low, high) = (high, low);
                    if (high.y - low.y < 3.5f) continue;
                    for (int mi = 0; mi < count; mi++)
                    {
                        if (low.y > breakY[mi] + 3.5f || Mathf.Abs(low.x - axis[mi].x) < 1.4f ||
                            Mathf.Abs(high.x - axis[mi].x) > 1.3f || Mathf.Abs(high.z - axis[mi].y) > 1.8f) continue;
                        shroudLines.Add((new Line3 { a = low, b = high }, mi));
                        break;
                    }
                }
            }

            int ShroudFittingOwner(Island island)
            {
                bool rung = IsRope(island) && island.Size.y <= 0.75f && island.Size.x <= 5f && island.Size.z <= 2f;
                if (!rung && (island.Size.x > 0.9f || island.Size.y > 0.9f || island.Size.z > 0.9f)) return -1;
                foreach (var (line, mast) in shroudLines)
                {
                    if (island.bounds.min.y < breakY[mast] + 2f ||
                        Mathf.Abs(island.Center.x - axis[mast].x) < 0.7f) continue;
                    if (TouchesShroud(island.Center, line)) return mast;
                    if (!rung) continue;
                    foreach (int vertex in IslandVertices(island))
                        if (TouchesShroud(island.src.local[vertex], line)) return mast;
                }
                return -1;

                bool TouchesShroud(Vector3 p, Line3 line)
                {
                    float along = Vector3.Dot(p - line.a, line.Dir);
                    return along > 0f && along < line.Len && OffLine(line, p) < 0.42f;
                }
            }

            var wreck = new List<Island>[count];
            var tops = new float[count];
            for (int mi = 0; mi < count; mi++) { wreck[mi] = new List<Island>(); tops[mi] = breakY[mi]; }

            // ---- 1. What falls: the mast through the cut (triangles above it) and every piece in the mast's column above it
            foreach (var isl in islands)
            {
                if (isl.used || IsSail(isl) || IsRope(isl) || IsFixedHelm(isl) || ShroudFittingOwner(isl) >= 0) continue;
                for (int mi = 0; mi < count; mi++)
                {
                    float by = breakY[mi];
                    if (Tall(isl) && Mathf.Abs(isl.Center.z - axis[mi].y) < MastColumnAlong &&
                        Mathf.Abs(isl.Center.x - axis[mi].x) < 1f && isl.bounds.min.y < by && isl.bounds.max.y > by)
                    {
                        // Keep the whole shaft here and remove it from the static import.
                        // Its long triangles must be cut through the pivot, not assigned by their centre.
                        wreck[mi].Add(isl);
                        isl.used = true;
                        tops[mi] = Mathf.Max(tops[mi], isl.bounds.max.y);
                        break;
                    }
                    if (isl.bounds.min.y > by + 1f && (InColumn(isl.bounds, mi) || IsMastPlatform(isl, mi)))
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
            var jibLeads = new List<Island>();
            var mizzenLeads = new List<Island>();
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (var isl in islands)
                {
                    if (isl.used || IsSail(isl) || IsFixedHelm(isl) || IsFixedDeckRope(isl) ||
                        isl.bounds.max.y < hull.deckY + 1.5f) continue;
                    bool isRope = IsRope(isl);
                    int shroudOwner = ShroudFittingOwner(isl);
                    if (!isRope && shroudOwner < 0 &&
                        (isl.bounds.min.y < hull.deckY + 4.5f || isl.Size.x > 1.2f || isl.Size.y > 1.2f || isl.Size.z > 1.2f))
                        continue;
                    if (pass == 1 && isl.bounds.min.y < hull.deckY + 3f) continue;
                    // Imported gaff and boom leads start well abaft the mast's column.
                    if (pass == 0 && IsRope(isl) && IsMizzenLead(isl, mizzenSpars))
                    {
                        mizzenLeads.Add(isl);
                        isl.used = true;
                        continue;
                    }
                    int mask = shroudOwner >= 0 ? 1 << shroudOwner : 0;
                    foreach (int v in IslandVertices(isl))
                    {
                        Vector3 p = isl.src.local[v];
                        var c = Cell3(p);
                        for (int mi = 0; mi < count; mi++)
                            if ((mask & (1 << mi)) == 0 && p.y > breakY[mi] + 0.3f && Near3(cells[mi], c)) mask |= 1 << mi;
                        if (pass == 1 && shroudOwner < 0)
                            foreach (var kv in riggingCells)
                                if ((mask & kv.Key) != kv.Key && Near3(kv.Value, c)) mask |= kv.Key;
                    }
                    // The imported aft leads run down to the deck from the jib's
                    // stay, so they can miss both the mast and the elevated rigging pass.
                    if (pass == 0 && mask == 0 && IsRope(isl) && IsAftJibLead(isl, jibLuffs, hull.bowSign))
                    {
                        jibLeads.Add(isl);
                        isl.used = true;
                        continue;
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
                var wreckObject = MakePart(pivot, "Wreck", wreck[mi], Vector3.zero, Quaternion.identity, generated);
                if (wreckObject.TryGetComponent(out MeshFilter wreckFilter) && wreckFilter.sharedMesh.bounds.min.y < 0f)
                {
                    var source = wreckFilter.sharedMesh;
                    var stumpMesh = ShipMasts.ClipMastAtHeight(source, Matrix4x4.identity, 0f, false);
                    var movingMesh = ShipMasts.ClipMastAtHeight(source, Matrix4x4.identity, 0f, true);
                    stumpMesh.name = pivot.name + "_Stump";
                    movingMesh.name = source.name;
                    generated.Remove(source);
                    generated.Add(stumpMesh);
                    generated.Add(movingMesh);
                    wreckFilter.sharedMesh = movingMesh;

                    var stump = new GameObject(pivot.name + "_Stump");
                    stump.transform.SetParent(rigRoot, false);
                    stump.transform.localPosition = pivot.localPosition;
                    stump.AddComponent<MeshFilter>().sharedMesh = stumpMesh;
                    stump.AddComponent<MeshRenderer>().sharedMaterials = wreckObject.GetComponent<MeshRenderer>().sharedMaterials;
                    Object.DestroyImmediate(source);
                }
                string prefix = $"Mast{mi + 1}_Yard";
                foreach (var y in pivots)
                    if (y.name.StartsWith(prefix)) y.SetParent(pivot, true);
                foreach (var y in masts[mi]) tops[mi] = Mathf.Max(tops[mi], y.y);
                Transform lowerSpars = null;
                if (mi == count - 1 && mizzenStructure.Count > 0)
                    lowerSpars = MakePart(pivot, "MizzenSpars", mizzenStructure, Vector3.zero, Quaternion.identity, generated);
                mastObjects[mi] = new ShipMasts.Mast
                {
                    name = pivot.name, pivot = pivot, length = tops[mi] - breakY[mi],
                    lowerSpars = lowerSpars, rigging = new List<GameObject>(),
                };
            }
            int ropes = 0;
            if (jibLeads.Count > 0)
            {
                var leads = MakePart(rigRoot, "JibLeads", jibLeads, Vector3.zero, Quaternion.identity, generated);
                mastObjects[0].rigging.Add(leads.gameObject);
                Debug.Log($"[Masts] {ship.name}: {jibLeads.Count} imported aft jib leads");
            }
            if (mizzenLeads.Count > 0)
            {
                var leads = MakePart(rigRoot, "MizzenLeads", mizzenLeads, Vector3.zero, Quaternion.identity, generated);
                mastObjects[count - 1].rigging.Add(leads.gameObject);
                Debug.Log($"[Masts] {ship.name}: {mizzenLeads.Count} imported mizzen leads");
            }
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
            Debug.Log($"Masts: {count} masts, {ropes} rigging ropes, {ropesFollowing} ropes follow the yards ({ropeEntries.Count} objects).");
        }

        static bool IsAftJibLead(Island rope, List<Line3> luffs, float bow)
        {
            if (rope.Size.y < 1.3f || rope.Size.z < 1f || luffs.Count == 0) return false;
            Vector3 high = Vector3.down * float.MaxValue, low = Vector3.up * float.MaxValue;
            foreach (int vertex in IslandVertices(rope))
            {
                Vector3 p = rope.src.local[vertex];
                if (p.y > high.y) high = p;
                if (p.y < low.y) low = p;
            }
            if ((high.z - low.z) * bow < 1f) return false;
            foreach (var luff in luffs)
            {
                float along = Vector3.Dot(high - luff.a, luff.Dir);
                if (along >= -0.5f && along <= luff.Len && OffLine(luff, high) < 0.5f) return true;
            }
            return false;
        }

        static bool IsMizzenLead(Island rope, List<Line3> spars)
        {
            if (rope.Size.y < 1.5f || spars.Count == 0) return false;
            float highY = rope.bounds.max.y - 0.12f;
            foreach (int vertex in IslandVertices(rope))
            {
                Vector3 p = rope.src.local[vertex];
                if (p.y < highY) continue;
                foreach (var spar in spars)
                {
                    float along = Vector3.Dot(p - spar.a, spar.Dir);
                    if (along >= 0.6f * spar.Len && along <= spar.Len + 0.25f && OffLine(spar, p) < 0.55f)
                        return true;
                }
            }
            return false;
        }
    }
}
