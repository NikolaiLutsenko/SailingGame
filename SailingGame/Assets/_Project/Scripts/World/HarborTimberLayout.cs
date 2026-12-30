using System;
using System.Collections.Generic;
using System.Linq;
using SailingGame.MapGen;
using UnityEngine;

namespace SailingGame.World
{
    // Grow from the existing boardwalk connections. All heights come from the finished terrain.
    static class HarborTimberLayout
    {
        const float ShipLength = 60f, ShipBeam = 14f, CoastalLength = 39f, CoastalBeam = 10f;

        internal readonly struct Run
        {
            public readonly Vector2 start, end;
            public readonly float width;
            public readonly bool landing;
            public float Length => Vector2.Distance(start, end);
            public Vector2 Along => (end - start).normalized;
            public Vector2 Side => new Vector2(Along.y, -Along.x);
            public Vector2 Center => (start + end) * .5f;

            public Run(Vector2 start, Vector2 end, float width, bool landing = false)
            {
                this.start = start;
                this.end = end;
                this.width = width;
                this.landing = landing;
            }
        }

        internal sealed class Layout
        {
            public readonly List<Run> decks = new List<Run>();
            public readonly List<Run> berths = new List<Run>();
            public bool[] replaced;
            public int wings, landings, coastalBerths;
        }

        internal static Layout Grow(Transform[] roots, HarborDistrict district, Vector2 mapOrigin, Func<Vector2, float> height)
        {
            var layout = new Layout { replaced = new bool[roots.Length] };
            float draft = district.depth > 0f ? Mathf.Min(9.5f, district.depth - .8f) : 9.5f;
            var protectedWater = new List<Run>();
            int stones = district.piers.Count(p => !p.timber && !p.decorative);
            foreach (var area in district.navigation.Take(1 + stones).Concat(district.navigation.Skip(1 + stones + roots.Length * 3)))
                protectedWater.Add(Box(area));
            foreach (var berth in district.Berths().Take(stones)) protectedWater.Add(Box(berth));
            var solids = new List<Run>();
            foreach (var pier in district.piers.Where(p => !p.timber && !p.decorative))
                solids.Add(Box(HarborDistrict.At(pier, 0f, -5f, pier.smallStone ? 66f : 100f, 12f)));

            var trunkIds = new int[roots.Length];
            Array.Fill(trunkIds, -1);
            for (int i = 0; i < roots.Length; i++)
            {
                Vector2 at = Flat(roots[i].position), forward = Flat(roots[i].forward);
                Vector2 split = at + forward * 23f;
                float width = i == 0 ? 6.2f : i == 1 ? 8.2f : 7.3f;
                var head = new Run(at - 3f * forward, split, width);
                var stem = default(Run);
                float outward = Mathf.Sign(Vector2.Dot(new Vector2(forward.y, -forward.x), at - Box(district.navigation[0]).Center));
                float variation = Mathf.Abs(Mathf.Sin(at.x * .041f + at.y * .019f)) * 24f;
                float preferred = (i == 0 ? 141f : i == 1 ? 213f : 247f) + variation;
                foreach (float reach in new[] { preferred, preferred - 27f, preferred - 51f, 113f })
                {
                    foreach (float turn in new[] { outward * (i == 0 ? 13f : 9f), 0f, -outward * 8f })
                    {
                        Vector2 direction = Flat(Quaternion.Euler(0f, turn, 0f) * roots[i].forward);
                        var candidate = new Run(split, split + direction * reach, width);
                        if (!DeckFits(candidate, false, -1)) continue;
                        // Reserve the stems of piers that have yet to grow.
                        if (roots.Skip(i + 1).Any(root => Intersects(candidate,
                            new Run(Flat(root.position) + 18f * Flat(root.forward), Flat(root.position) + 109f * Flat(root.forward), 9f)))) continue;
                        stem = candidate;
                        break;
                    }
                    if (stem.Length > 0f) break;
                }
                if (stem.Length <= 0f) continue;
                layout.replaced[i] = true;
                layout.decks.Add(head);
                layout.decks.Add(stem);
                solids.Add(head);
                trunkIds[i] = solids.Count;
                solids.Add(stem);
            }

            var workingWings = new List<Run>();
            for (int wave = 0; wave < 2; wave++)
                for (int i = 0; i < roots.Length; i++)
                {
                    int trunkId = trunkIds[i];
                    if (trunkId < 0 || (i == 0 && wave == 1)) continue;
                    var trunk = solids[trunkId];
                    float outward = Mathf.Sign(Vector2.Dot(trunk.Side, trunk.Center - Box(district.navigation[0]).Center));
                    float preferred = wave == 0 ? (i == 0 ? 76f : i == 1 ? 111f : 122f) : (i == 1 ? 83f : 96f);
                    bool built = false;
                    foreach (float reach in new[] { preferred, preferred - 12f, 73f, 61f })
                    {
                        foreach (float fraction in wave == 0 ? new[] { .66f, .79f, .53f, .91f } : new[] { .88f, .43f, .31f, .96f })
                        {
                            foreach (float side in wave == 0 ? new[] { outward, -outward } : new[] { -outward, outward })
                            {
                                var at = Vector2.Lerp(trunk.start, trunk.end, fraction) + trunk.Side * (side * (trunk.width * .5f - .18f));
                                var wing = new Run(at, at + trunk.Side * (side * reach), wave == 0 ? 5.6f : 4.4f);
                                if (!DeckFits(wing, false, trunkId)) continue;
                                solids.Add(wing);
                                bool usable = HasBerth(wing) && workingWings.All(HasBerth);
                                if (usable)
                                {
                                    workingWings.Add(wing);
                                    layout.decks.Add(wing);
                                    layout.wings++;
                                    built = true;
                                    break;
                                }
                                solids.RemoveAt(solids.Count - 1);
                            }
                            if (built) break;
                        }
                        if (built) break;
                    }
                }

            // Shorter boat landings have their own shallow-water threshold and never count as ship berths.
            for (int i = 0; i < roots.Length; i++)
            {
                int trunkId = trunkIds[i];
                if (trunkId < 0) continue;
                var trunk = solids[trunkId];
                foreach (float side in new[] { i % 2 == 0 ? -1f : 1f, i % 2 == 0 ? 1f : -1f })
                {
                    var at = trunk.start + trunk.Along * (13f + i * 6f) + trunk.Side * (side * (trunk.width * .5f - .18f));
                    var landing = new Run(at, at + trunk.Side * side * (21f + i * 10f), 3.2f, true);
                    if (height(landing.end) > -2.5f || !DeckFits(landing, true, trunkId)) continue;
                    solids.Add(landing);
                    if (!workingWings.All(HasBerth)) { solids.RemoveAt(solids.Count - 1); continue; }
                    layout.decks.Add(landing);
                    layout.landings++;
                    break;
                }
            }

            var approaches = new List<Run>();
            var faces = workingWings.Concat(trunkIds.Where(i => i >= 0).Select(i => solids[i]));
            foreach (Run face in faces)
                foreach (Run berth in FaceSlots(face))
                {
                    if (approaches.Any(lane => Intersects(lane, berth)) || !Approach(berth, layout.berths, out var approach)) continue;
                    layout.berths.Add(berth);
                    if (berth.width < ShipBeam) layout.coastalBerths++;
                    approaches.Add(approach);
                }
            return layout;

            bool HasBerth(Run wing) => FaceSlots(wing).Any(b => Approach(b, Array.Empty<Run>(), out _));

            Run Box(HarborDistrict.Area area)
            {
                var a = area.Point(0, -area.length * .5f);
                var b = area.Point(0, area.length * .5f);
                return new Run(new Vector2(a.x, a.z) - mapOrigin, new Vector2(b.x, b.z) - mapOrigin, area.width);
            }

            bool DeckFits(Run run, bool shallow, int parent)
            {
                for (int j = 0; j < solids.Count; j++)
                    if (j != parent && Intersects(run, solids[j], 1f)) return false;
                if (protectedWater.Any(area => Intersects(run, area, 1.5f))) return false;
                return Sample(run, shallow ? -.2f : -.45f);
            }

            bool Sample(Run box, float maximum)
            {
                int steps = Mathf.Max(1, Mathf.CeilToInt(box.Length / 4f));
                int across = Mathf.Max(1, Mathf.CeilToInt(box.width / 4f));
                for (int i = 0; i <= steps; i++)
                {
                    Vector2 at = Vector2.Lerp(box.start, box.end, i / (float)steps);
                    for (int j = 0; j <= across; j++)
                        if (height(at + box.Side * (box.width * (j / (float)across - .5f))) > maximum) return false;
                }
                return true;
            }

            bool Approach(Run berth, IReadOnlyList<Run> occupied, out Run lane)
            {
                lane = default;
                bool coastal = berth.width < ShipBeam;
                float depth = coastal ? Mathf.Min(4.2f, draft) : draft;
                float radius = coastal ? 22f : 33f;
                if (Blocked(berth, occupied) || !Sample(berth, -depth)) return false;
                foreach (float sign in new[] { 1f, -1f })
                    for (float shift = 0f; shift <= 8f; shift += 8f)
                    {
                        Vector2 outboard = berth.Side * shift;
                        var move = new Run(berth.start + outboard * .5f, berth.end + outboard * .5f, berth.width + shift);
                        if (Blocked(move, occupied) || !Sample(move, -depth)) continue;
                        for (float distance = Mathf.Max(30f, berth.Length * .75f); distance <= 260f; distance += 12f)
                        {
                            Vector2 turn = berth.Center + outboard + sign * distance * berth.Along;
                            var sweep = new Run(berth.Center + outboard - sign * (.5f * berth.Length) * berth.Along, turn, berth.width);
                            if (Blocked(sweep, occupied) || !Sample(sweep, -depth)) break;
                            if (!CanTurn(turn, radius, depth, occupied)) continue;
                            lane = new Run(sweep.start, sweep.end, sweep.width + shift);
                            return true;
                        }
                    }
                return false;
            }

            bool Blocked(Run run, IReadOnlyList<Run> occupied) => solids.Any(deck => Intersects(run, deck)) || occupied.Any(b => Intersects(run, b, 1f));

            bool CanTurn(Vector2 center, float radius, float depth, IReadOnlyList<Run> occupied)
            {
                // A conservative square covers the full turning circle, including corners of the hull footprint.
                var room = new Run(center - Vector2.up * radius, center + Vector2.up * radius, 2f * radius);
                return !Blocked(room, occupied) && Sample(room, -depth);
            }
        }

        static IEnumerable<Run> FaceSlots(Run deck) => Slots(deck, ShipLength, ShipBeam).Concat(Slots(deck, CoastalLength, CoastalBeam));

        static IEnumerable<Run> Slots(Run deck, float length, float beam)
        {
            foreach (float side in new[] { -1f, 1f })
                for (float along = length * .5f + 5f; along <= deck.Length - length * .5f - 2f; along += length + 5f)
                {
                    Vector2 at = deck.start + along * deck.Along + side * (deck.width * .5f + beam * .5f + 2f) * deck.Side;
                    Vector2 half = deck.Along * (length * .5f);
                    yield return side > 0f ? new Run(at - half, at + half, beam) : new Run(at + half, at - half, beam);
                }
        }

        static bool Intersects(Run a, Run b, float margin = 0f)
        {
            bool Separates(Vector2 axis)
            {
                float Size(Run r) => (Mathf.Abs(Vector2.Dot(r.end - r.start, axis)) + r.width * Mathf.Abs(Vector2.Dot(r.Side, axis))) * .5f;
                return Mathf.Abs(Vector2.Dot(a.Center - b.Center, axis)) > Size(a) + Size(b) + margin;
            }
            return !Separates(a.Along) && !Separates(a.Side) && !Separates(b.Along) && !Separates(b.Side);
        }

        static Vector2 Flat(Vector3 p) => new Vector2(p.x, p.z);
    }
}
