using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace SailingGame.MapGen
{
    /// <summary>Fits piers and individually reachable moorings to the finished harbor floor.</summary>
    static class HarborDocks
    {
        const int Cells = 217;
        const float Step = 5f, Left = -540f, Back = -120f;
        const float YardGap = 4.5f, HullGap = 2.5f;
        const int LineShipTarget = 3;

        // Hull, widest yard in the neutral pose, and required depth. Sizes are from the game's models.
        static readonly (float length, float beam, float yard, float depth)[] Ships =
        {
            (20f, 6f, 8f, 2.5f), (54.994f, 12.511f, 23.028f, 6.2f),
            (67.408f, 15.8f, 31.889f, 7.52f), (68.584f, 15.8f, 38.113f, 9.5f)
        };

        readonly struct Box
        {
            public readonly Vector2 at, along;
            public readonly float length, width;
            public Vector2 Side => new Vector2(-along.Y, along.X);
            public Vector2 Start => at - along * (length / 2);
            public Vector2 End => at + along * (length / 2);

            public Box(Vector2 at, Vector2 along, float length, float width)
            {
                this.at = at;
                this.along = along;
                this.length = length;
                this.width = width;
            }

            public Box(Vector2 from, Vector2 to, float width)
                : this((from + to) / 2, Vector2.Normalize(to - from), Vector2.Distance(from, to), width) { }

            public Box Widen(float w) => new Box(at, along, length, w);

            public bool Hits(Box other, float gap = 0f)
            {
                Vector2 delta = at - other.at;
                Box self = this;
                bool Separate(Vector2 axis) => MathF.Abs(Vector2.Dot(delta, axis)) >=
                    self.Extent(axis) + other.Extent(axis) + gap - .001f;
                return !Separate(along) && !Separate(Side) && !Separate(other.along) && !Separate(other.Side);
            }

            public float Extent(Vector2 axis) => (MathF.Abs(Vector2.Dot(along, axis)) * length +
                                                   MathF.Abs(Vector2.Dot(Side, axis)) * width) / 2;

            public bool Contains(Vector2 p, float pad)
            {
                var d = p - at;
                return MathF.Abs(Vector2.Dot(d, along)) <= length / 2 + pad && MathF.Abs(Vector2.Dot(d, Side)) <= width / 2 + pad;
            }
        }

        sealed class Slot
        {
            public Box hull, rig, sweep, turning;
            public int ship;
            public bool central;
        }

        internal static HarborDistrict.TimberLayout Fit(HarborDistrict district, float mx, float mz, Func<float, float, float> ground)
        {
            var work = new Plan(district, mx, mz, ground);
            return work.Fit();
        }

        sealed class Plan
        {
            readonly HarborDistrict district;
            readonly Vector2 origin, right, sea;
            readonly float[] floor = new float[Cells * Cells];
            readonly Func<float, float, float> surface;
            readonly List<Box> decks = new List<Box>(), waters = new List<Box>();
            readonly List<Slot> slots = new List<Slot>();
            readonly List<HarborDistrict.TimberRun> runs = new List<HarborDistrict.TimberRun>();
            readonly bool[][] exits = new bool[Ships.Length][];
            readonly HarborDistrict.Pier[] stone;
            readonly bool[] basin = new bool[Cells * Cells];
            readonly int[] queue = new int[Cells * Cells], nearest = new int[Cells * Cells];
            readonly float[] clearance = new float[Cells * Cells];
            int service;

            internal Plan(HarborDistrict district, float mx, float mz, Func<float, float, float> ground)
            {
                this.district = district;
                surface = (x, z) => ground(x - mx, z - mz);
                stone = district.piers.Where(p => !p.timber && !p.decorative).ToArray();
                var quay = stone.Length == 0 ? district.piers[0] : stone[stone.Length / 2];
                origin = new Vector2(quay.x, quay.z);
                float yaw = quay.yaw * MathF.PI / 180f;
                sea = new Vector2(MathF.Sin(yaw), MathF.Cos(yaw));
                right = new Vector2(sea.Y, -sea.X);
                for (int i = 0; i < floor.Length; i++) floor[i] = Height(Point(i));
                foreach (var p in stone)
                    decks.Add(At(HarborDistrict.At(p, 0, -5f, p.smallStone ? 66f : 101f, 11f)));
                var turn = At(district.navigation[0]);
                Paint(turn, basin);
                service = district.depth >= 9.4f ? 3 : district.depth >= 7.52f ? 2 : district.depth >= 6.2f ? 1 : 0;
                while (service > 0 && !HasApproach(service)) service--;

                // The original plan supplies the ocean route. Reserve a sailing lane, leaving the edges of its basin available.
                float lane = Ships[service].beam + 14f;
                Vector2 entrance = turn.at + turn.along * (turn.length * .28f);
                waters.Add(new Box(entrance, turn.along, turn.length * .45f, lane));
                int stems = district.piers.Count(p => p.timber && !p.decorative);
                foreach (var channel in district.navigation.Skip(1 + stone.Length + stems * 3))
                {
                    var box = At(channel);
                    waters.Add(new Box(box.at, box.along, box.length, MathF.Min(lane, box.width)));
                }
            }

            internal HarborDistrict.TimberLayout Fit()
            {
                if (service == 0) return SmallPort();
                float left = -28f, rightEdge = 28f;
                if (stone.Length > 0)
                {
                    left = stone.Min(p => Local(p.x, p.z).X - (p.smallStone ? 33f : 50f));
                    rightEdge = stone.Max(p => Local(p.x, p.z).X + (p.smallStone ? 33f : 50f));
                    Central(left, rightEdge);
                }
                var sides = new List<(int side, Box trunk)>();
                foreach (int side in new[] { -1, 1 })
                {
                    float bank = side < 0 ? left : rightEdge;
                    if (SidePier(side, bank, out var trunk)) sides.Add((side, trunk));
                }
                if (stone.Length > 1)
                    foreach (var side in sides.OrderByDescending(s => s.trunk.length))
                        if (IntermediatePier(side.side, side.side < 0 ? left : rightEdge)) break;
                foreach (var side in sides) GrowWings(side.side, side.trunk);
                foreach (var side in sides) SmallLandings(side.side, side.trunk);
                return Result();
            }

            HarborDistrict.TimberLayout SmallPort()
            {
                // Shallow village ports need a landing and a few boat places, rather than the full trading-port structure.
                var historic = district.piers.FirstOrDefault(p => p.timber && !p.decorative);
                Vector2 p = historic == null ? Vector2.Zero : Local(historic.x, historic.z);
                if (Shore(p.X, out var coast)) p = coast;
                foreach (float length in new[] { 53f, 42f, 33f, 70f })
                {
                    var landing = new Box(p, p + Vector2.UnitY * length, 3.9f);
                    if (!TryPier(new[] { landing }, false, 1.65f, 0, 0)) continue;
                    Fill(landing, false, 0, 0, 2);
                    break;
                }
                return Result();
            }

            HarborDistrict.TimberLayout Result() => runs.Count == 0 || slots.Count == 0 ? null :
                new HarborDistrict.TimberLayout
                {
                    runs = runs.ToArray(),
                    moorings = slots.Select(s =>
                    {
                        var p = World(s.hull.at);
                        return new HarborDistrict.Mooring { x = p.X, z = p.Y, yaw = Yaw(s.hull.along),
                            width = s.hull.width, length = s.hull.length, requiredDepth = Ships[s.ship].depth,
                            shipClass = s.ship, central = s.central };
                    }).ToArray()
                };

            void Central(float left, float rightEdge)
            {
                float pitch = Ships[service].yard + YardGap + 1f;
                float frontage = rightEdge - left;
                int count = Math.Min(stone.Length > 1 ? 8 : 3, Math.Max(1, 1 + (int)((frontage - 24f) / pitch)));
                float center = (left + rightEdge) / 2;
                var roots = Enumerable.Range(0, count).Select(i =>
                    new Vector2(center + (i - .5f * (count - 1)) * pitch + (Variation(i * 17f) - .5f) * pitch * .19f, 4f)).ToList();
                var fingers = new List<Box>();

                // Allocate the largest berths first, then use the existing decks for frigates before adding any more piers.
                // A frontage segment with no useful berth never consumes a pier just to complete the row.
                for (int ship = service; ship >= 1; ship--)
                {
                    int target = ship >= 2 ? LineShipTarget : Math.Max(1, (int)MathF.Round(frontage / 72f));
                    int Occupied() => ship >= 2 ? LineShips : slots.Count(s => s.central && s.ship == 1);
                    foreach (var existing in fingers)
                    {
                        if (Occupied() >= target) break;
                        Fill(existing, true, ship, ship, target - Occupied());
                    }
                    float width = MathF.Min(8f, Ships[ship].beam * .49f);
                    var candidates = roots.Select(root => (root, spans: Reaches(root, width, ship))).Where(c => c.spans.Length > 0)
                        .OrderBy(c => (c.spans[0] - Ships[ship].length) * .42f + MathF.Abs(c.root.X - center) * .16f + Variation(c.root.X) * 25f);
                    foreach (var option in candidates.ToArray())
                    {
                        if (Occupied() >= target) break;
                        foreach (float length in option.spans)
                        {
                            var pier = new Box(option.root, option.root + Vector2.UnitY * length, width);
                            if (!TryPier(new[] { pier }, true, 2.8f, ship, ship)) continue;
                            fingers.Add(pier);
                            roots.Remove(option.root);
                            break;
                        }
                    }
                }
                var quay = new Box(new Vector2((left + rightEdge) / 2, 2f), Vector2.UnitX, rightEdge - left, 10f);
                Fill(quay, true, service, 1, 3, 1);
                CentralLandings(fingers, roots, frontage);
            }

            float[] Reaches(Vector2 root, float width, int ship)
            {
                var size = Ships[ship];
                float maximum = 0f;
                for (float f = 19f; f <= 191f; f += Step)
                {
                    var reach = new Box(root, root + Vector2.UnitY * f, width);
                    if (Height(reach.End) > -.25f || waters.Any(w => w.Hits(reach, 2f))) break;
                    maximum = f;
                }
                var choices = new List<float>();
                float reserve = 12f + Variation(root.X) * MathF.Min(53f, size.length * .8f);
                for (float length = size.length + 8f; length <= maximum; length += Step)
                {
                    var mouth = root + Vector2.UnitY * (length - size.length / 2 - 2f);
                    float side = width / 2 + HullGap + size.beam / 2;
                    var face = new Box(mouth + Vector2.UnitX * side, Vector2.UnitY, size.length, size.beam);
                    var other = new Box(mouth - Vector2.UnitX * side, Vector2.UnitY, size.length, size.beam);
                    if (Water(face, size.depth) || Water(other, size.depth)) choices.Add(length);
                }
                if (choices.Count == 0) return Array.Empty<float>();
                float desired = MathF.Min(maximum, choices[0] + reserve);
                return choices.OrderBy(length => MathF.Abs(length - desired)).ToArray();
            }

            void CentralLandings(List<Box> fingers, List<Vector2> roots, float frontage)
            {
                var options = new List<(Box arm, Box? parent, float value)>();
                foreach (var finger in fingers)
                {
                    for (float along = 22f; along <= finger.length - 4f; along += 24f)
                        foreach (int side in new[] { -1, 1 })
                        {
                            Vector2 outward = finger.Side * side;
                            Vector2 at = finger.Start + finger.along * along + outward * (finger.width * .5f - .4f);
                            float length = 28f + Variation(at.X + at.Y * .3f) * 17f;
                            var arm = new Box(at, at + outward * length, 3.6f);
                            float room = decks.Where(d => !d.at.Equals(finger.at)).Select(d => Vector2.Distance(d.at, arm.End) - d.width / 2).DefaultIfEmpty(40f).Min();
                            options.Add((arm, finger, MathF.Min(44f, room) + Variation(at.X + at.Y) * 10f));
                        }
                }
                foreach (var at in roots)
                    foreach (float length in Reaches(at, 4.1f, 0).Take(2))
                        if (length <= 66f)
                            options.Add((new Box(at, at + Vector2.UnitY * length, 4.1f), null, 12f + Variation(at.X) * 18f));
                int target = Math.Min(5, (int)(frontage / 60f));
                foreach (var option in options.OrderByDescending(c => c.value))
                {
                    if (target <= 0) break;
                    if (TryPier(new[] { option.arm }, true, 2.8f, 0, 0, option.parent, landing: true))
                    {
                        target--;
                    }
                }
            }

            bool IntermediatePier(int side, float bank)
            {
                foreach (float offset in new[] { 43f, 58f })
                {
                    if (!Shore(bank + side * offset, out var root)) continue;
                    foreach (float length in new[] { 91f, 72f })
                    {
                        var pier = new Box(root, root + new Vector2(-side * 12f, length), 5.8f);
                        if (TryPier(new[] { pier }, false, 2.1f, 1, 1)) return true;
                    }
                }
                return false;
            }

            float Variation(float v)
            {
                ulong seed = unchecked((ulong)(long)MathF.Round(origin.X * 4f));
                ulong coordinate = unchecked((ulong)(long)MathF.Round((origin.Y + v) * 32f));
                return (MapHash.Hash(seed, coordinate) & 0xffff) / 65535f;
            }

            bool SidePier(int side, float bank, out Box trunk)
            {
                trunk = default;
                int outer = Math.Min(service, LineShips >= LineShipTarget ? 1 : 3);
                for (int ship = outer; ship >= 0; ship--)
                    foreach (float reach in stone.Length > 1 ? new[] { 248f, 203f, 158f, 117f } : new[] { 156f, 120f, 91f })
                        foreach (float shift in new[] { 6f, 19f, -8f, 35f })
                        {
                            float search = MathF.Abs(bank) + 190f;
                            float rootX = Edge(side, search, 70f, ship) + side * shift;
                            if (side * (rootX - bank) < 26f) rootX = bank + side * (42f + shift);
                            if (!Shore(rootX, out var root)) continue;
                            var end = new Vector2(Edge(side, search, reach, ship) + side * shift, reach);
                            var elbow = new Vector2(Edge(side, search, reach * .52f, ship) + side * shift, reach * .52f);
                            var middle = Vector2.Lerp(root, end, .5f);
                            var pieces = Vector2.Distance(elbow, middle) < 13f
                                ? new[] { new Box(root, end, 7.5f) }
                                : new[] { new Box(root, elbow, 7.5f), new Box(elbow, end, 7.5f) };
                            if (pieces.Any(p => p.length < 20f)) continue;
                            var access = ShoreAccess(root, 2.1f);
                            if (!access.HasValue || !TryPier(pieces, false, 2.1f, ship, ship, access: access)) continue;
                            trunk = pieces[pieces.Length - 1];
                            foreach (var piece in pieces) Fill(piece, false, outer, 1, 2, side);
                            return true;
                        }
                return false;
            }

            float Edge(int side, float search, float y, int ship)
            {
                float shallow = side * search;
                for (float distance = search; distance >= 30f; distance -= 5f)
                    if (Height(new Vector2(side * distance, y)) <= -Ships[ship].depth)
                    {
                        shallow = side * distance;
                        break;
                    }
                return shallow;
            }

            Box? ShoreAccess(Vector2 root, float deckHeight)
            {
                for (float length = 6f; length <= 26f; length += 4f)
                {
                    var bank = root - Vector2.UnitY * length;
                    float ground = Height(bank);
                    if (ground < .25f || MathF.Abs(ground + .12f - deckHeight) > .2f * length) continue;
                    var access = new Box(bank, root, 3.2f);
                    if (decks.Any(d => d.Hits(access)) || waters.Any(w => w.Hits(access)) ||
                        slots.Any(s => Obstructs(access, s))) continue;
                    bool clear = true;
                    for (float step = 2f; step < length; step += 2f)
                    {
                        float fraction = step / length;
                        float ramp = deckHeight + (ground + .12f - deckHeight) * fraction;
                        if (Height(Vector2.Lerp(root, bank, fraction)) > ramp + .25f) { clear = false; break; }
                    }
                    if (clear) return access;
                }
                return null;
            }

            void GrowWings(int side, Box trunk)
            {
                foreach (float at in new[] { .76f, .45f })
                {
                    Vector2 root = Vector2.Lerp(trunk.Start, trunk.End, at) + side * trunk.Side * (trunk.width / 2 - .4f);
                    foreach (float length in new[] { 87f, 68f, 55f })
                    {
                        var arm = new Box(root, root + side * trunk.Side * length, 5f);
                        if (TryPier(new[] { arm }, false, 2.1f, Math.Min(1, service), Math.Min(1, service), trunk)) break;
                    }
                }
            }

            void SmallLandings(int side, Box trunk)
            {
                foreach (float fraction in new[] { .2f, .48f, .72f })
                {
                    Vector2 outward = -side * trunk.Side;
                    Vector2 root = Vector2.Lerp(trunk.Start, trunk.End, fraction) + outward * (trunk.width / 2 - .4f);
                    var landing = new Box(root, root + outward * (22f + 16f * fraction), 3.4f);
                    TryPier(new[] { landing }, false, 1.65f, 0, 0, trunk, landing: true);
                }
                Fill(trunk, false, 0, 0, 4, -side);
            }

            bool TryPier(Box[] pieces, bool central, float height, int least, int most, Box? joint = null,
                         bool landing = false, Box? access = null)
            {
                foreach (var box in pieces)
                {
                    if (waters.Any(w => box.Hits(w, 2f)) || slots.Any(s => Obstructs(box, s))) return false;
                    var beyondRoot = new Box(box.Start + box.along * MathF.Min(12f, box.length * .4f), box.End, box.width);
                    if (!Water(beyondRoot, .25f)) return false;
                    // The first metres can touch their parent or the stone face to make a continuous deck.
                    if (decks.Any(d => (!joint.HasValue || !d.at.Equals(joint.Value.at)) && d.Hits(beyondRoot, 1f))) return false;
                }
                int previous = decks.Count;
                decks.AddRange(pieces);
                if (access.HasValue) decks.Add(access.Value);
                Array.Clear(exits, 0, exits.Length);
                bool keep = OldSlotsConnected();
                if (keep)
                {
                    keep = false;
                    foreach (var piece in pieces.OrderByDescending(p => p.length))
                        if (Fill(piece, central, most, least, 1) > 0) { keep = true; break; }
                    // A small decorative landing is allowed in the shallows without assigning it an occupied place.
                    keep |= landing;
                }
                if (!keep)
                {
                    decks.RemoveRange(previous, decks.Count - previous);
                    Array.Clear(exits, 0, exits.Length);
                    return false;
                }
                foreach (var piece in pieces) AddRun(piece, height, height, false, landing);
                if (access is Box ramp) AddRun(ramp, Height(ramp.Start) + .12f, height, true, false);
                return true;
            }

            int LineShips => slots.Count(s => s.ship >= 2);

            int Fill(Box face, bool central, int most, int least, int limit, int onlySide = 0)
            {
                int added = 0;
                for (int ship = most; ship >= least; ship--)
                {
                    var size = Ships[ship];
                    if (ship >= 2 && LineShips >= LineShipTarget) continue;
                    float end = face.length - size.length / 2 - 2f;
                    for (float f = size.length / 2 + 5f; f <= end + .01f; f = MathF.Min(end, f + size.length / 4f))
                    {
                        for (int side = -1; side <= 1; side += 2)
                        {
                            if (onlySide != 0 && side != onlySide || ship >= 2 && LineShips >= LineShipTarget) continue;
                            Vector2 outboard = face.Side * side;
                            Vector2 at = face.Start + face.along * f + outboard * (face.width / 2 + size.beam / 2 + HullGap);
                            var hull = new Box(at, face.along * side, size.length, size.beam);
                            var rig = hull.Widen(size.yard);
                            if (!Water(hull, size.depth) || waters.Any(w => w.Hits(hull)) || decks.Any(d => d.Hits(hull)) ||
                                slots.Any(s => s.rig.Hits(rig, YardGap) || s.turning.Hits(hull) || s.sweep.Hits(hull))) continue;
                            if (Approach(hull, rig, outboard, ship, central) && ++added == limit) return added;
                        }
                        if (f >= end) break;
                    }
                }
                return added;
            }

            bool Approach(Box hull, Box rig, Vector2 outward, int ship, bool central)
            {
                var size = Ships[ship];
                float diameter = MathF.Sqrt(size.length * size.length + size.yard * size.yard) + 5f;
                foreach (float shift in new[] { 0f, 8f, 17f })
                {
                    var slide = new Box(hull.at + outward * shift / 2, hull.along, hull.length, hull.width + shift);
                    if (!Pass(slide)) continue;
                    foreach (int sign in new[] { 1, -1 })
                    {
                        Vector2 along = hull.along * sign, lane = hull.at + outward * shift;
                        for (float distance = MathF.Max(28f, size.length * .55f); distance <= 234f; distance += 10f)
                        {
                            Vector2 at = lane + along * distance;
                            var sweep = new Box(lane - along * hull.length / 2, at, hull.width);
                            if (!Pass(sweep)) break;
                            var turning = new Box(at, Vector2.UnitY, diameter, diameter);
                            if (!Pass(turning) || !Connected(ship, at)) continue;
                            slots.Add(new Slot { hull = hull, rig = rig, sweep = sweep, turning = turning, ship = ship, central = central });
                            Array.Clear(exits, 0, exits.Length);
                            if (OldSlotsConnected()) return true;
                            slots.RemoveAt(slots.Count - 1);
                            Array.Clear(exits, 0, exits.Length);
                        }
                    }
                }
                return false;

                bool Pass(Box box) => Water(box, size.depth) && !decks.Any(d => d.Hits(box)) && !slots.Any(s => s.hull.Hits(box));
            }

            bool OldSlotsConnected() => slots.All(s => Connected(s.ship, s.turning.at));

            static bool Obstructs(Box deck, Slot slot) => deck.Hits(slot.hull) || deck.Hits(slot.sweep) || deck.Hits(slot.turning);

            bool HasApproach(int ship)
            {
                var reach = ExitField(ship);
                for (int i = 0; i < reach.Length; i++)
                    if (basin[i] && reach[i]) return true;
                return false;
            }

            bool Connected(int ship, Vector2 at)
            {
                int i = Index(at);
                return i >= 0 && ExitField(ship)[i];
            }

            bool[] ExitField(int ship)
            {
                if (exits[ship] != null) return exits[ship];
                var blocked = new bool[floor.Length];
                for (int i = 0; i < blocked.Length; i++) blocked[i] = floor[i] > -Ships[ship].depth;
                foreach (var deck in decks) Paint(deck, blocked);
                foreach (var berth in slots) Paint(berth.hull, blocked);
                DistanceField.Compute(blocked, Cells, clearance, nearest);
                float margin = (Ships[ship].beam / 2 + Step) / Step;
                var found = exits[ship] = new bool[floor.Length];
                int head = 0, tail = 0;
                for (int x = 0; x < Cells; x++) Visit((Cells - 1) * Cells + x);
                for (int z = 88; z < Cells - 1; z++) { Visit(z * Cells); Visit(z * Cells + Cells - 1); }
                while (head < tail)
                {
                    int i = queue[head++], x = i % Cells, z = i / Cells;
                    if (x > 0) Visit(i - 1);
                    if (x + 1 < Cells) Visit(i + 1);
                    if (z > 0) Visit(i - Cells);
                    if (z + 1 < Cells) Visit(i + Cells);
                }
                return found;

                void Visit(int i)
                {
                    if (found[i] || clearance[i] < margin) return;
                    found[i] = true;
                    queue[tail++] = i;
                }
            }

            bool Shore(float x, out Vector2 point)
            {
                for (float z = -85f; z <= 131f; z += 4f)
                    if (Height(new Vector2(x, z)) >= 0f && Height(new Vector2(x, z + 4f)) < 0f)
                    {
                        point = new Vector2(x, z + 2f);
                        return true;
                    }
                point = default;
                return false;
            }

            bool Water(Box box, float depth)
            {
                int length = Math.Max(1, (int)MathF.Ceiling(box.length / 4f));
                int width = Math.Max(1, (int)MathF.Ceiling(box.width / 4f));
                for (int i = 0; i <= length; i++)
                    for (int j = 0; j <= width; j++)
                    {
                        Vector2 at = box.Start + box.along * (box.length * i / length) + box.Side * (box.width * (j / (float)width - .5f));
                        float h = Height(at);
                        if (h > -depth) return false;
                    }
                return true;
            }

            void Paint(Box box, bool[] onto)
            {
                float ex = box.Extent(Vector2.UnitX) + Step, ez = box.Extent(Vector2.UnitY) + Step;
                int x0 = Math.Max(0, (int)((box.at.X - ex - Left) / Step));
                int x1 = Math.Min(Cells - 1, (int)((box.at.X + ex - Left) / Step));
                int z0 = Math.Max(0, (int)((box.at.Y - ez - Back) / Step));
                int z1 = Math.Min(Cells - 1, (int)((box.at.Y + ez - Back) / Step));
                for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++)
                    {
                        int i = x + z * Cells;
                        if (box.Contains(Point(i), Step * .45f)) onto[i] = true;
                    }
            }

            void AddRun(Box box, float y0, float y1, bool walkway, bool landing)
            {
                var p = World(box.at);
                runs.Add(new HarborDistrict.TimberRun { x = p.X, z = p.Y, yaw = Yaw(box.along), width = box.width,
                    length = box.length, startHeight = y0, endHeight = y1, walkway = walkway, landing = landing });
            }

            Box At(HarborDistrict.Area area)
            {
                var p = area.Point(0f, 1f);
                return new Box(Local(area.x, area.z), Vector2.Normalize(Local(p.x, p.z) - Local(area.x, area.z)), area.length, area.width);
            }

            Vector2 Local(float x, float z)
            {
                Vector2 d = new Vector2(x, z) - origin;
                return new Vector2(Vector2.Dot(d, right), Vector2.Dot(d, sea));
            }
            Vector2 World(Vector2 p) => origin + p.X * right + p.Y * sea;
            float Height(Vector2 at) { var p = World(at); return surface(p.X, p.Y); }
            float Yaw(Vector2 direction) => MathF.Atan2((direction.X * right + direction.Y * sea).X, (direction.X * right + direction.Y * sea).Y) * 180f / MathF.PI;
            static Vector2 Point(int i) => new Vector2(Left + i % Cells * Step, Back + i / Cells * Step);
            static int Index(Vector2 p)
            {
                int x = (int)MathF.Round((p.X - Left) / Step), z = (int)MathF.Round((p.Y - Back) / Step);
                return x < 0 || z < 0 || x >= Cells || z >= Cells ? -1 : z * Cells + x;
            }
        }
    }
}
