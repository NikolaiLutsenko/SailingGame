using System.Collections.Generic;
using SailingGame.Combat;
using SailingGame.Ship;
using UnityEngine;

namespace SailingGame.EditorTools
{
    public static partial class SailRigBuilder
    {
        /// <summary>
        /// How to find the guns in a model that is one solid mesh. A barrel is a long, thin piece of one of the
        /// barrel materials; the carriage is the pieces of the carriage materials under and behind it.
        /// Ropes and ring bolts fixed to the bulwark are left on the hull.
        /// </summary>
        public class CannonSpec
        {
            public string[] barrelMaterials = { "CannonMetal" };
            public string[] carriageMaterials = { "CannonSides", "CannonSupport", "CannonAxel", "CannonWheels", "CannonMetal" };
            [Tooltip("A gun is part of a broadside if it points within this angle of straight out of the side, degrees; " +
                     "others (bow / stern chasers) don't fire")]
            public float broadsideCone = 25f;
            public float minBarrelLength = 1.2f;
            // Barrel width (across the bore) is at most this part of its length
            public float maxWidthToLength = 0.45f;
            // Carriage pieces: how far from the bore axis (horizontally) and how far below / above it
            public float carriageReach = 0.8f;
            public float carriageBelow = 1.3f, carriageAbove = 0.3f;
        }

        class Barrel
        {
            public Island island;
            public readonly List<Island> parts = new List<Island>();
            public Vector3 breech, muzzle, dir;
            public float length, muzzleRadius;
            public Broadside side;
        }

        static void BuildCannons(GameObject ship, ShipHull hull, List<Island> islands, CannonSpec spec, List<Mesh> generated,
                                 HelmSpec helmSpec)
        {
            bool HasMat(Island i, string[] names)
            {
                foreach (var n in names) if (i.src.matName.Contains(n)) return true;
                return false;
            }
            var centre = new Vector2(hull.centerX, (hull.zMin + hull.zMax) * 0.5f);
            Vector3 starboard = new Vector3(hull.bowSign, 0f, 0f);

            // ---------- barrels: long, thin pieces
            var barrels = new List<Barrel>();
            foreach (var isl in islands)
            {
                if (isl.used || !HasMat(isl, spec.barrelMaterials)) continue;
                if (Mathf.Max(isl.Size.x, isl.Size.y, isl.Size.z) < spec.minBarrelLength) continue;
                var pts = new List<Vector3>();
                foreach (int v in IslandVertices(isl)) pts.Add(isl.src.local[v]);
                Vector3 mean = Vector3.zero;
                foreach (var p in pts) mean += p;
                mean /= pts.Count;
                Vector3 axis = PrincipalAxis3(pts, mean);
                float tMin = float.MaxValue, tMax = float.MinValue, width = 0f;
                foreach (var p in pts)
                {
                    float t = Vector3.Dot(p - mean, axis);
                    tMin = Mathf.Min(tMin, t);
                    tMax = Mathf.Max(tMax, t);
                    width = Mathf.Max(width, Vector3.Cross(p - mean, axis).magnitude * 2f);
                }
                float length = tMax - tMin;
                if (length < spec.minBarrelLength || width > length * spec.maxWidthToLength) continue;
                if (Mathf.Abs(axis.y) > 0.5f) continue;   // guns lie roughly level: an upright piece is a fitting

                // The muzzle is the end further out from the middle of the ship
                Vector3 a = mean + axis * tMin, b = mean + axis * tMax;
                float Out(Vector3 p) => Vector2.Distance(new Vector2(p.x, p.z), centre);
                if (Out(a) > Out(b)) { (a, b) = (b, a); axis = -axis; }
                float radius = 0f;
                foreach (var p in pts)
                    if (Vector3.Dot(p - a, axis) > length - 0.15f) radius = Mathf.Max(radius, Vector3.Cross(p - b, axis).magnitude);

                float across = Vector3.Dot(new Vector3(axis.x, 0f, axis.z).normalized, starboard);
                float broadside = Mathf.Cos(spec.broadsideCone * Mathf.Deg2Rad);
                var barrel = new Barrel
                {
                    island = isl, breech = a, muzzle = b, dir = axis, length = length,
                    muzzleRadius = Mathf.Max(radius, 0.05f),
                    // Only guns looking out of the side fire in broadsides; bow / stern chasers (angled fore or aft) do not
                    side = across > broadside ? Broadside.Starboard : across < -broadside ? Broadside.Port : Broadside.Other,
                };
                barrel.parts.Add(isl);
                isl.used = true;
                barrels.Add(barrel);
            }
            if (barrels.Count == 0)
            {
                Debug.LogWarning("Cannons: no barrels found in the model.");
                return;
            }

            // ---------- carriage pieces (and loose bits of the barrel): each goes to the nearest gun that reaches it
            int carriagePieces = 0;
            foreach (var isl in islands)
            {
                if (isl.used || !HasMat(isl, spec.carriageMaterials)) continue;
                if (Mathf.Max(isl.Size.x, isl.Size.y, isl.Size.z) > 3f) continue;
                Vector3 c = isl.Center;
                Barrel best = null;
                float bestDist = float.MaxValue;
                foreach (var br in barrels)
                {
                    float t = Vector3.Dot(c - br.breech, br.dir);
                    bool onBarrel = HasMat(isl, spec.barrelMaterials) &&
                                    Vector3.Cross(c - br.breech, br.dir).magnitude < br.muzzleRadius + 0.2f &&
                                    t > -0.3f && t < br.length + 0.3f;
                    if (!onBarrel)
                    {
                        // Under and behind the barrel; not out at the gun port (bulwark fittings stay on the hull)
                        if (t < -1.2f || t > br.length * 0.75f) continue;
                        float dy = c.y - br.breech.y;
                        if (dy < -spec.carriageBelow || dy > spec.carriageAbove) continue;
                    }
                    Vector3 flatDir = new Vector3(br.dir.x, 0f, br.dir.z).normalized;
                    Vector3 off = c - br.breech;
                    off.y = 0f;
                    float d = Vector3.Cross(off, flatDir).magnitude;
                    if (!onBarrel && d > spec.carriageReach) continue;
                    if (d < bestDist) { bestDist = d; best = br; }
                }
                if (best == null) continue;
                best.parts.Add(isl);
                isl.used = true;
                carriagePieces++;
            }

            // ---------- objects: Cannons / Cannon_<Side>_NN (pivot at the breech, +Z out of the muzzle) / Gun
            var root = new GameObject("Cannons").transform;
            root.SetParent(ship.transform, false);
            barrels.Sort((x, y) => (y.breech.z * hull.bowSign).CompareTo(x.breech.z * hull.bowSign)); // bow first
            var result = new List<Cannon>();
            var perSide = new int[3];
            var rudder = helmSpec != null ? ship.GetComponent<ShipRudder>() : null;
            var aftGuns = helmSpec != null ? new List<Cannon>(2) : null;
            foreach (var br in barrels)
            {
                string name = $"Cannon_{br.side}_{++perSide[(int)br.side]:00}";
                var pivot = new GameObject(name).transform;
                pivot.SetParent(root, false);
                pivot.localPosition = br.breech;
                pivot.localRotation = Quaternion.LookRotation(br.dir, Vector3.up);
                var gun = MakePart(pivot, "Gun", br.parts, Vector3.zero, Quaternion.identity, generated);
                var cannon = new Cannon
                {
                    name = name, pivot = pivot, gun = gun, length = br.length, muzzleRadius = br.muzzleRadius, side = br.side,
                };
                result.Add(cannon);
                if (aftGuns != null && br.side != Broadside.Other &&
                    Mathf.Abs(br.breech.z - helmSpec.aftGunStation) < 0.5f &&
                    Mathf.Abs(br.breech.y - helmSpec.tiller.y) < 0.55f)
                    aftGuns.Add(cannon);
            }

            var comp = ship.GetComponent<ShipCannons>();
            if (comp == null) comp = ship.AddComponent<ShipCannons>();
            comp.cannons = result.ToArray();
            if (aftGuns != null)
            {
                if (aftGuns.Count == 2 && aftGuns[0].side != aftGuns[1].side && rudder != null)
                {
                    Vector3 firstAt = aftGuns[0].pivot.localPosition;
                    Vector3 secondAt = aftGuns[1].pivot.localPosition;
                    ClearTillerSweep(hull, rudder, aftGuns[0], aftGuns[1]);
                    MoveAftGunRopes(hull, root, islands, generated, aftGuns[0], firstAt, aftGuns[1], secondAt);
                }
                else Debug.LogError($"[HelmWheel] {ship.name}: did not find the two opposed aft guns for tiller clearance.");
            }
            Debug.Log($"Cannons: {result.Count} guns (port {perSide[0]}, starboard {perSide[1]}, other {perSide[2]}), " +
                      $"{carriagePieces} carriage pieces, barrel length {barrels[0].length:F2} m.");
        }

        static bool IsCannonBreeching(string material) =>
            material.EndsWith("_CannonRope", System.StringComparison.Ordinal);

        static void MoveAftGunRopes(ShipHull hull, Transform root, List<Island> islands, List<Mesh> generated,
                                    Cannon first, Vector3 firstAt, Cannon second, Vector3 secondAt)
        {
            Material rope = null;
            foreach (var island in islands)
                if (island.src.matName.EndsWith("_Rope_02", System.StringComparison.Ordinal))
                {
                    rope = island.src.material;
                    break;
                }
            var firstParts = new List<Island>();
            var secondParts = new List<Island>();
            foreach (var island in islands)
            {
                if (island.used || !IsCannonBreeching(island.src.matName)) continue;
                Vector3 p = island.Center;
                if (Mathf.Abs(p.z - (firstAt.z + secondAt.z) * 0.5f) > 1.36f ||
                    p.y < firstAt.y - 1.05f || p.y > firstAt.y + 0.36f) continue;
                bool onFirstSide = (p.x - hull.centerX) * (firstAt.x - hull.centerX) >= 0f;
                (onFirstSide ? firstParts : secondParts).Add(island);
                island.used = true;
                if (rope != null) island.src.material = rope;
            }
            Move(first, firstAt, firstParts);
            Move(second, secondAt, secondParts);

            void Move(Cannon gun, Vector3 home, List<Island> parts)
            {
                if (parts.Count == 0)
                {
                    Debug.LogWarning($"[HelmWheel] {hull.name}: no breeching ropes found for {gun.name}.");
                    return;
                }
                var rig = MakePart(root, gun.name + "_Breeching", parts, Vector3.zero, Quaternion.identity, generated);
                rig.localPosition = gun.pivot.localPosition - home;
                Debug.Log($"[HelmWheel] {hull.name}: moved {parts.Count} breeching pieces with {gun.name}.");
            }
        }

        static void ClearTillerSweep(ShipHull hull, ShipRudder rudder, Cannon first, Cannon second)
        {
            float bow = hull.bowSign;
            float station = Mathf.Min(first.pivot.localPosition.z * bow - TillerClearance(hull, first.gun, rudder),
                second.pivot.localPosition.z * bow - TillerClearance(hull, second.gun, rudder));
            foreach (var gun in new[] { first, second })
            {
                Vector3 at = gun.pivot.localPosition;
                float shift = at.z * bow - station;
                at.z = station * bow;
                gun.pivot.localPosition = at;
                Debug.Log($"[HelmWheel] {hull.name}: {gun.name} moved {shift:F2} m aft to station {at.z:F2}.");
            }
        }

        static float TillerClearance(ShipHull hull, Transform gun, ShipRudder rudder)
        {
            Transform ship = hull.transform;
            var tiller = rudder.pivot.Find("Tiller").GetComponent<MeshFilter>();
            Matrix4x4 hingeToShip = ship.worldToLocalMatrix * rudder.pivot.localToWorldMatrix;
            Matrix4x4 tillerToHinge = rudder.pivot.worldToLocalMatrix * tiller.transform.localToWorldMatrix;
            Vector3[] tillerVertices = tiller.sharedMesh.vertices;
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            for (int step = -6; step <= 6; step++)
            {
                float angle = rudder.maxAngle * step / 6f;
                Matrix4x4 pose = hingeToShip * Matrix4x4.Rotate(Quaternion.AngleAxis(angle, Vector3.up)) * tillerToHinge;
                foreach (var vertex in tillerVertices)
                {
                    float y = pose.MultiplyPoint3x4(vertex).y;
                    minY = Mathf.Min(minY, y);
                    maxY = Mathf.Max(maxY, y);
                }
            }
            minY -= 0.06f;
            maxY += 0.06f;

            Matrix4x4 toShip = ship.worldToLocalMatrix * gun.localToWorldMatrix;
            Mesh mesh = gun.GetComponent<MeshFilter>().sharedMesh;
            Vector3[] vertices = mesh.vertices;
            for (int i = 0; i < vertices.Length; i++) vertices[i] = toShip.MultiplyPoint3x4(vertices[i]);

            Vector3 stock = ship.InverseTransformPoint(rudder.pivot.position);
            Vector3 stockUp = ship.InverseTransformDirection(rudder.pivot.up);
            float tan = Mathf.Tan(rudder.maxAngle * Mathf.Deg2Rad);
            // Leave clearance around the timber at the height of the sweep.
            // Wheels and the lower carriage can safely sit underneath it.
            const float edgeClearance = 0.27f;
            float shift = 0f;
            foreach (var point in vertices) Consider(point);
            int[] triangles = mesh.triangles;
            for (int i = 0; i + 2 < triangles.Length; i += 3)
            {
                ConsiderEdge(vertices[triangles[i]], vertices[triangles[i + 1]]);
                ConsiderEdge(vertices[triangles[i + 1]], vertices[triangles[i + 2]]);
                ConsiderEdge(vertices[triangles[i + 2]], vertices[triangles[i]]);
            }
            return shift;

            void Consider(Vector3 point)
            {
                if (point.y < minY - 0.0001f || point.y > maxY + 0.0001f) return;
                Vector3 axle = stock + stockUp * ((point.y - stock.y) / stockUp.y);
                float inner = Mathf.Max(0f, Mathf.Abs(point.x - axle.x) - edgeClearance);
                shift = Mathf.Max(shift, (point.z - axle.z) * hull.bowSign - inner / tan);
            }

            void ConsiderEdge(Vector3 a, Vector3 b)
            {
                float height = b.y - a.y;
                if (Mathf.Abs(height) < 0.0001f) return;
                float low = (minY - a.y) / height, high = (maxY - a.y) / height;
                if (low > 0f && low < 1f) Consider(Vector3.LerpUnclamped(a, b, low));
                if (high > 0f && high < 1f) Consider(Vector3.LerpUnclamped(a, b, high));
            }
        }

        /// <summary>Main direction of a point cloud (power iteration on the covariance).</summary>
        static Vector3 PrincipalAxis3(List<Vector3> pts, Vector3 mean)
        {
            float xx = 0, xy = 0, xz = 0, yy = 0, yz = 0, zz = 0;
            foreach (var p in pts)
            {
                var d = p - mean;
                xx += d.x * d.x; xy += d.x * d.y; xz += d.x * d.z;
                yy += d.y * d.y; yz += d.y * d.z; zz += d.z * d.z;
            }
            // Start from the longest bounding direction so the iteration converges to the right axis
            Vector3 v = xx >= yy && xx >= zz ? Vector3.right : yy >= zz ? Vector3.up : Vector3.forward;
            for (int i = 0; i < 32; i++)
            {
                var n = new Vector3(xx * v.x + xy * v.y + xz * v.z, xy * v.x + yy * v.y + yz * v.z, xz * v.x + yz * v.y + zz * v.z);
                if (n.sqrMagnitude < 1e-12f) break;
                v = n.normalized;
            }
            return v;
        }
    }
}
