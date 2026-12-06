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

        static void BuildCannons(GameObject ship, ShipHull hull, List<Island> islands, CannonSpec spec, List<Mesh> generated)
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
            foreach (var br in barrels)
            {
                string name = $"Cannon_{br.side}_{++perSide[(int)br.side]:00}";
                var pivot = new GameObject(name).transform;
                pivot.SetParent(root, false);
                pivot.localPosition = br.breech;
                pivot.localRotation = Quaternion.LookRotation(br.dir, Vector3.up);
                var gun = MakePart(pivot, "Gun", br.parts, Vector3.zero, Quaternion.identity, generated);
                result.Add(new Cannon
                {
                    name = name, pivot = pivot, gun = gun, length = br.length, muzzleRadius = br.muzzleRadius, side = br.side,
                });
            }

            var comp = ship.GetComponent<ShipCannons>();
            if (comp == null) comp = ship.AddComponent<ShipCannons>();
            comp.cannons = result.ToArray();
            Debug.Log($"Cannons: {result.Count} guns (port {perSide[0]}, starboard {perSide[1]}, other {perSide[2]}), " +
                      $"{carriagePieces} carriage pieces, barrel length {barrels[0].length:F2} m.");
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
