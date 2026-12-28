using System;
using System.Collections.Generic;

namespace SailingGame.MapGen
{
    /// <summary>Fits a port to the terrain near its chart position. Shallow water may be dredged; headlands stay dry.</summary>
    public static class HarborPlanner
    {
        const int Cell = 24, Radius = 80, Side = Radius * 2 + 1;
        const float RouteWidth = 108f;

        /// <summary>How deep the ports of the career's world dig, m, by their role 1…3 (the user: only some have the greatest depth):
        /// small craft, ships of the middle class, every ship. The way out by water a little shallower makes the harbour as shallow, down to the second.</summary>
        static readonly (float most, float least)[] Digs = { (5f, 4.2f), (7.4f, 6.2f), (HarborDistrict.DigDepth, 9.4f) };

        public static bool WantsLarge(WorldData world, Port port) => port.role > 0 ? port.role == 3 : world.islands[port.island].radius >= 6000f;

        public static HarborDistrict Fit(MapData map, float mx, float mz, Port port, bool large,
                                         Func<float, float, float> ground = null,
                                         Func<HarborDistrict, bool> accept = null, bool landingOnly = false)
        {
            ground ??= map.Sample;
            float ox = port.site.x - mx - Radius * Cell, oz = port.site.z - mz - Radius * Cell;
            float min = map.origin + 180f, max = map.origin + map.size - 180f;
            float Height(float x, float z) => x < min || x > max || z < min || z > max ? float.PositiveInfinity : ground(x, z);
            var land = new bool[Side * Side];
            var depth = new float[land.Length];
            var distance = new float[land.Length];
            for (int i = 0; i < land.Length; i++)
            {
                depth[i] = -Height(X(i), Z(i));
                land[i] = depth[i] <= 0f;
            }
            DistanceField.Compute(land, Side, distance, new int[land.Length]);
            var deep = new bool[land.Length];
            var exits = new Queue<int>();
            // among the career's shoals (M22.16) the way out may be shallower than the harbour digs: the deepest there is
            var (most, least) = port.role > 0 ? Digs[Math.Min(port.role, 3) - 1] : (HarborDistrict.DigDepth, HarborDistrict.DigDepth);
            float natural = most;
            while (true)
            {
                for (int i = 0; i < land.Length; i++)
                    if (Border(i) && Natural(i)) { exits.Enqueue(i); deep[i] = true; }
                if (exits.Count > 0 || natural < 2f) break;
                natural *= 0.88f;
            }
            float dug = Math.Max(least, natural);
            while (exits.Count > 0)
                foreach (int j in Neighbors(exits.Dequeue()))
                    if (!deep[j] && Natural(j)) { deep[j] = true; exits.Enqueue(j); }

            // Start at the outer edge of naturally deep, connected water and work back into shoals.
            var next = new int[land.Length];
            Array.Fill(next, -1);
            for (int i = 0; i < land.Length; i++)
                if (deep[i]) { next[i] = i; exits.Enqueue(i); }
            while (exits.Count > 0)
            {
                int i = exits.Dequeue();
                foreach (int j in Neighbors(i))
                    if (next[j] < 0 && Room(j)) { next[j] = i; exits.Enqueue(j); }
            }

            var candidates = new List<(float score, HarborDistrict.Area shore, HarborDistrict.Area turn, HarborDistrict.Area town, float height)>();
            float turnWidth = large ? 282f : landingOnly ? 124f : 156f;
            float turnLength = large ? 230f : landingOnly ? 112f : 140f;
            float turnAhead = large ? 243f : landingOnly ? 154f : 173f;
            int search = landingOnly ? 68 : 52, angles = landingOnly ? 60 : 20;
            for (int j = Radius - search; j <= Radius + search; j++)
                for (int i = Radius - search; i <= Radius + search; i++)
                {
                    int k = j * Side + i;
                    if (land[k] || distance[k] > 2.1f) continue;
                    float x = X(k), z = Z(k);
                    float dx = Height(x - 48f, z) - Height(x + 48f, z);
                    float dz = Height(x, z - 48f) - Height(x, z + 48f);
                    float yaw = MathF.Atan2(dx, dz) * (180f / MathF.PI);
                    for (int offset = -angles; offset <= angles; offset += 20)
                    {
                        var shore = new HarborDistrict.Area { x = x, z = z, yaw = yaw + offset };
                        // Position the quay just offshore, even when the terrain's coast differs from the outline.
                        if (HeightAt(shore, 0, landingOnly ? -24f : -42f) < .25f || HeightAt(shore, 0, 6f) >= 0f) continue;
                        var turn = HarborDistrict.At(shore, 0, turnAhead, turnWidth, turnLength);
                        int at = Index(turn.x, turn.z);
                        if (at < 0 || next[at] < 0 || !Wet(turn, 12f)) continue;
                        var town = HarborDistrict.At(shore, 0, large ? -100 : landingOnly ? -44 : -67,
                                                       large ? 176 : landingOnly ? 42 : 64, large ? 104 : landingOnly ? 36 : 48);
                        if (!Plot(town, out float height, out float relief)) continue;
                        float shelter = Enclosure(at);
                        float distanceToPort = MathF.Sqrt((i - Radius) * (i - Radius) + (j - Radius) * (j - Radius)) * Cell;
                        if (distanceToPort > search * Cell + 2f) continue;
                        float score = 6f * shelter - relief / 44f - distanceToPort / 1300f;
                        candidates.Add((score, shore, turn, town, height));
                    }
                }

            candidates.Sort((a, b) => b.score.CompareTo(a.score));
            foreach (var c in candidates)
            {
                var district = Layout(c.shore, c.turn, c.town, c.height);
                if (district != null && (accept == null || accept(district))) return district;
            }
            return null;

            float X(int i) => ox + i % Side * Cell;
            float Z(int i) => oz + i / Side * Cell;
            bool Room(int i) => !land[i] && distance[i] * Cell >= RouteWidth * .5f + Cell * (landingOnly ? .5f : 1f);
            bool Natural(int i)
            {
                if (!Room(i) || depth[i] < natural) return false;
                for (int j = -3; j <= 3; j++)
                    for (int k = -3; k <= 3; k++)
                    {
                        if ((j * j + k * k) * Cell * Cell > 78f * 78f) continue;
                        int r = i / Side + j, c = i % Side + k;
                        if (r >= 0 && r < Side && c >= 0 && c < Side && depth[r * Side + c] < natural) return false;
                    }
                return true;
            }

            int Index(float x, float z)
            {
                int i = (int)MathF.Round((x - ox) / Cell), j = (int)MathF.Round((z - oz) / Cell);
                return i < 0 || i >= Side || j < 0 || j >= Side ? -1 : j * Side + i;
            }

            float HeightAt(HarborDistrict.Area a, float u, float v)
            {
                var p = a.Point(u, v);
                return Height(p.x, p.z);
            }

            bool Wet(HarborDistrict.Area a, float margin = 5f)
            {
                int across = Math.Max(1, (int)MathF.Ceiling((a.width + 2 * margin) / 16f));
                int along = Math.Max(1, (int)MathF.Ceiling((a.length + 2 * margin) / 16f));
                for (int j = 0; j <= along; j++)
                    for (int i = 0; i <= across; i++)
                        if (HeightAt(a, (i / (float)across - .5f) * (a.width + 2 * margin),
                                        (j / (float)along - .5f) * (a.length + 2 * margin)) >= -.05f) return false;
                return true;
            }

            bool Plot(HarborDistrict.Area a, out float height, out float relief)
            {
                float low = float.PositiveInfinity, high = 0f, total = 0f;
                for (int j = -2; j <= 2; j++)
                    for (int i = -2; i <= 2; i++)
                    {
                        float h = HeightAt(a, i * a.width / 4f, j * a.length / 4f);
                        low = Math.Min(low, h); high = Math.Max(high, h); total += h;
                    }
                height = total / 25f;
                relief = high - low;
                return low >= .4f && high <= (large ? 44f : landingOnly ? 55f : 36f)
                                  && relief <= (large ? 24f : landingOnly ? 29f : 23f);
            }

            float Enclosure(int at)
            {
                int hit = 0;
                for (int a = 0; a < 16; a++)
                {
                    float angle = a * (2f * MathF.PI / 16f), dx = MathF.Cos(angle), dz = MathF.Sin(angle);
                    for (int r = 4; r <= 47; r += 2)
                    {
                        int k = Index(X(at) + r * Cell * dx, Z(at) + r * Cell * dz);
                        if (k < 0 || float.IsNegativeInfinity(depth[k])) break;
                        if (land[k]) { hit++; break; }
                    }
                }
                return hit / 16f;
            }

            HarborDistrict Layout(HarborDistrict.Area shore, HarborDistrict.Area turn, HarborDistrict.Area town, float townHeight)
            {
                var piers = new List<HarborDistrict.Pier>();
                var joins = new List<HarborDistrict.Area>();
                var routes = new List<HarborDistrict.Area> { turn };
                int count = large ? 3 : 1;
                for (int k = 0; !landingOnly && k < count; k++)
                {
                    float u = large ? (k - 1) * 113f : 0f;
                    // The quay joints fill the gaps between sections on the same shoreline frontage.
                    var s = HarborDistrict.At(shore, u, 0, 0, 0);
                    float half = large ? 50f : 33f;
                    float fill = 15f;
                    for (float v = -half + 3f; v <= half; v += 12f)
                    {
                        if (HeightAt(s, v, 4f) >= 0f) return null;
                        float f = 11f;
                        while (f < 83f && HeightAt(s, v, -f) < 1.2f) f += 6f;
                        if (f >= 83f) return null;
                        fill = Math.Max(fill, f + 8f);
                    }
                    piers.Add(Pier(s, timber: false, fill: fill, smallStone: !large, stores: k == 0 ? 2 : 1));
                    if (k > 0) joins.Add(HarborDistrict.At(shore, u - 56.5f, 0, 13f, fill));
                    float berthEnd = large ? 24f : 12f;
                    var apron = HarborDistrict.At(s, 0, (turnAhead + berthEnd) * .5f, large ? 92f : 60f, turnAhead - berthEnd);
                    if (!Wet(apron, 2f)) return null;
                    routes.Add(apron);
                }

                int working = 0;
                foreach (int side in new[] { -1, 1 })
                    foreach (float d in landingOnly ? new[] { 0f } : large ? new[] { 188f, 242f } : new[] { 69f, 115f })
                    {
                        if (working >= count) break;
                        var s = HarborDistrict.At(shore, side * d, 0, 0, 0);
                        float v = 24f;
                        while (v >= -48f && HeightAt(s, 0, v) < 0f) v -= 4f;
                        if (v < -48f || v >= 24f) continue;
                        s = HarborDistrict.At(s, 0, v - 4f, 0, 0);
                        if (!Wet(HarborDistrict.At(s, 0, 73, 41, 103))) continue;
                        var end = s.Point(0, 131f);
                        var turnEdge = shore.Point(side * Math.Min(d, turn.width * .38f), turnAhead);
                        var link = Corridor(end, turnEdge, 34f, 8f);
                        if (!Wet(link)) continue;
                        routes.Add(link);
                        routes.Add(HarborDistrict.At(s, -12f, 109f, 14f, 56f));
                        routes.Add(HarborDistrict.At(s, 12f, 109f, 14f, 56f));
                        piers.Add(Pier(s, timber: true, wing: side));
                        working++;
                    }
                if (working != count) return null;

                var position = (turn.x, turn.z);
                int at = Index(position.x, position.z);
                var way = new List<int> { at };
                while (next[at] != at) { at = next[at]; way.Add(at); }
                // Extend into the natural basin so the dredged route meets it at full width.
                if (way.Count > 1)
                {
                    int k = 1;
                    while (k < way.Count)
                    {
                        int far = Math.Min(way.Count - 1, k + 12);
                        HarborDistrict.Area reach;
                        do { reach = Corridor(position, (X(way[far]), Z(way[far])), RouteWidth, 13f); }
                        while (!Wet(reach) && --far >= k);
                        if (far < k) return null;
                        routes.Add(reach);
                        position = (X(way[far]), Z(way[far]));
                        if (far < way.Count - 1)
                        {
                            var bend = new HarborDistrict.Area { x = position.Item1, z = position.Item2, width = RouteWidth, length = RouteWidth };
                            if (!Wet(bend)) return null;
                            routes.Add(bend);
                        }
                        k = far + 1;
                    }
                }

                var plan = new HarborDistrict { portId = port.id, piers = piers.ToArray(), joins = joins.ToArray(), navigation = routes.ToArray(), town = town, townHeight = townHeight,
                                                depth = dug, shoals = port.role > 0 };
                foreach (var berth in plan.Berths()) if (!Wet(berth, 3f)) return null;
                for (int side = -1; side <= 1; side += 2)
                {
                    if (side > 0 && !large) break;
                    var d = HarborDistrict.At(shore, side * (large ? 300f : landingOnly ? 44f : 138f), 0, 0, 0);
                    for (int v = 24; v >= -48; v -= 4)
                        if (HeightAt(d, 0, v) >= 0f)
                        {
                            d = HarborDistrict.At(d, 0, v - 2f, 0, 0);
                            if (Wet(HarborDistrict.At(d, 0, 23f, 18f, 18f))) piers.Add(Pier(d, true, landing: side < 0 ? 1 : 2));
                            break;
                        }
                }
                plan.piers = piers.ToArray();
                foreach (var a in plan.navigation) { a.x += mx; a.z += mz; }
                foreach (var a in plan.piers) { a.x += mx; a.z += mz; }
                foreach (var a in plan.joins) { a.x += mx; a.z += mz; }
                plan.town = new HarborDistrict.Area { x = town.x + mx, z = town.z + mz, yaw = town.yaw, width = town.width, length = town.length };
                return plan;
            }
        }

        static HarborDistrict.Pier Pier(HarborDistrict.Area a, bool timber, float fill = 0, bool smallStone = false, int stores = 0, int wing = 0, int landing = 0) =>
            new HarborDistrict.Pier { x = a.x, z = a.z, yaw = a.yaw, timber = timber, fill = fill, smallStone = smallStone, stores = stores,
                                      wing = wing, decorative = landing != 0, landing = landing };

        static HarborDistrict.Area Corridor((float x, float z) a, (float x, float z) b, float width, float overlap)
        {
            float dx = b.x - a.x, dz = b.z - a.z;
            return new HarborDistrict.Area { x = (a.x + b.x) * .5f, z = (a.z + b.z) * .5f, yaw = MathF.Atan2(dx, dz) * (180f / MathF.PI),
                                             width = width, length = MathF.Sqrt(dx * dx + dz * dz) + overlap * 2f };
        }

        static bool Border(int i) => i < Side || i >= Side * (Side - 1) || i % Side == 0 || i % Side == Side - 1;

        static IEnumerable<int> Neighbors(int i)
        {
            if (i % Side > 0) yield return i - 1;
            if (i % Side < Side - 1) yield return i + 1;
            if (i >= Side) yield return i - Side;
            if (i < Side * (Side - 1)) yield return i + Side;
        }
    }
}
