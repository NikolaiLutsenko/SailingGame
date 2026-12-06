using System.Collections.Generic;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// The ends of the yards (any ship): blocks and short rope ends hanging at a yardarm turn with the yard;
    /// ropes led to a yardarm (braces, lifts) keep their other end where it is and stretch to follow the yardarm
    /// (<see cref="SailingGame.Ship.ShipYardRopes"/>). Without this they hang in the air where the yardarm was
    /// once the yards are braced round to the wind.
    /// </summary>
    public static partial class SailRigBuilder
    {
        const float YardarmPieceMaxSize = 1.3f;   // blocks, thimbles, short rope ends
        const float YardarmReachOut = 1.3f;       // beyond the yard's end
        const float YardarmReachBelow = 1.8f;     // hanging under the yard
        const float YardarmReachAbove = 0.8f;
        const float RopeEndAtYardarm = 1.2f;      // a rope's end this close to a yardarm is led to it
        const float RopeMinLength = 1.5f;

        class YardRope
        {
            public Island island;
            public Yard yardA, yardB;     // the yard at each end (null = that end stays put)
            public Vector3 endA, endB;    // the rope's two ends, ship space
        }

        static Vector3 YardTip(Yard y, int end) => new Vector3(end == 0 ? y.xMin : y.xMax, y.y, y.z);

        /// <summary>Small pieces around the outer part of a yard (not at the mast) go with the yard.</summary>
        static void CollectYardarmPieces(List<Island> islands, List<Yard> yards)
        {
            int taken = 0;
            foreach (var isl in islands)
            {
                if (isl.used || isl.src.matName.Contains(SailMaterial)) continue;
                if (Mathf.Max(isl.Size.x, Mathf.Max(isl.Size.y, isl.Size.z)) > YardarmPieceMaxSize) continue;
                Vector3 c = isl.Center;
                Yard best = null;
                float bestDy = float.MaxValue;
                foreach (var y in yards)
                {
                    if (Mathf.Abs(c.z - y.z) > 1f) continue;
                    if (c.y < y.y - YardarmReachBelow || c.y > y.y + YardarmReachAbove) continue;
                    if (c.x < y.xMin - YardarmReachOut || c.x > y.xMax + YardarmReachOut) continue;
                    if (Mathf.Abs(c.x - y.Center.x) < y.HalfLength * 0.45f) continue;   // at the mast: not the yardarm
                    float dy = Mathf.Abs(c.y - y.y);
                    if (dy < bestDy) { bestDy = dy; best = y; }
                }
                if (best == null) continue;
                best.parts.Add(isl);
                isl.used = true;
                taken++;
            }
            Debug.Log($"Rig: {taken} pieces at the yardarms go with the yards.");
        }

        /// <summary>Ropes with an end at a yardarm: they will stretch to follow it. Marked used.</summary>
        static List<YardRope> FindYardRopes(List<Island> islands, List<Yard> yards)
        {
            var result = new List<YardRope>();
            foreach (var isl in islands)
            {
                if (isl.used || !isl.src.matName.Contains("Rope")) continue;
                if (isl.Size.magnitude < RopeMinLength) continue;
                // The two ends: the vertex farthest from the centre, then the one farthest from that
                var s = isl.src;
                Vector3 centre = isl.Center, a = centre, b = centre;
                float best = -1f;
                foreach (int v in IslandVertices(isl))
                {
                    float d = (s.local[v] - centre).sqrMagnitude;
                    if (d > best) { best = d; a = s.local[v]; }
                }
                best = -1f;
                foreach (int v in IslandVertices(isl))
                {
                    float d = (s.local[v] - a).sqrMagnitude;
                    if (d > best) { best = d; b = s.local[v]; }
                }
                if ((b - a).magnitude < RopeMinLength) continue;
                Yard ya = YardAt(a, yards), yb = YardAt(b, yards);
                if (ya == null && yb == null) continue;
                if (ya != null && ya == yb) continue;   // lies along one yard: already part of it, or a footrope
                // The yard end first (a rope between two yards: either way)
                if (ya == null) { (ya, yb) = (yb, ya); (a, b) = (b, a); }
                result.Add(new YardRope { island = isl, yardA = ya, yardB = yb, endA = a, endB = b });
                isl.used = true;
            }
            Debug.Log($"Rig: {result.Count} ropes are led to the yardarms.");
            return result;
        }

        static Yard YardAt(Vector3 p, List<Yard> yards)
        {
            Yard best = null;
            float bestD = RopeEndAtYardarm;
            foreach (var y in yards)
                for (int end = 0; end < 2; end++)
                {
                    float d = Vector3.Distance(p, YardTip(y, end));
                    if (d < bestD) { bestD = d; best = y; }
                }
            return best;
        }
    }
}
