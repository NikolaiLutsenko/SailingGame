using System;
using System.Collections.Generic;
using SailingGame.MapGen;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>Connects the pier roots over the finished shoreline, outside the working berths.</summary>
    static class HarborBoardwalk
    {
        const float Step = 4f, Width = 3.2f;

        internal static void Place(Transform parent, Terrain terrain, HarborDistrict plan, float mx, float mz,
                                   GameObject platform, GameObject pile)
        {
            var piers = plan.piers;
            var shores = new List<Vector3>[piers.Length];
            var connected = new List<int>();
            var waiting = new List<int>();
            var water = new List<HarborDistrict.Area>(plan.navigation);
            water.AddRange(plan.Berths());
            float Ground(Vector3 p) => terrain.SampleHeight(p) + terrain.transform.position.y;
            for (int i = 0; i < piers.Length; i++)
            {
                var pier = piers[i];
                if (pier.decorative && pier.landing == 3) continue;
                var ends = shores[i] = new List<Vector3>();
                if (pier.timber)
                {
                    float y = pier.decorative ? 1.58f : 2.1f;
                    foreach (float f in new[] { 3f, 11f, 19f })
                    {
                        ends.Add(Point(pier, pier.decorative ? -1.6f : -2.7f, f, y));
                        ends.Add(Point(pier, pier.decorative ? 1.6f : 2.7f, f, y));
                    }
                    waiting.Add(i);
                }
                else
                {
                    float edge = pier.smallStone ? 32f : 49f;
                    ends.Add(Point(pier, -edge, -4f, 2.8f));
                    ends.Add(Point(pier, edge, -4f, 2.8f));
                    connected.Add(i);
                }
            }

            if (connected.Count == 0 && waiting.Count > 0)
            {
                Vector3 center = Vector3.zero;
                foreach (int i in waiting) center += shores[i][0];
                center /= waiting.Count;
                int hub = waiting.FindIndex(i => !piers[i].decorative);
                for (int k = hub + 1; k < waiting.Count; k++)
                    if (!piers[waiting[k]].decorative &&
                        (hub < 0 || (shores[waiting[k]][0] - center).sqrMagnitude < (shores[waiting[hub]][0] - center).sqrMagnitude)) hub = k;
                if (hub < 0) return;
                connected.Add(waiting[hub]);
                waiting.RemoveAt(hub);
            }

            var obstacles = new List<(Vector2 center, Vector2 right, Vector2 forward, float width, float length)>();
            foreach (var area in water)
            {
                var q = Quaternion.Euler(0f, area.yaw, 0f);
                Vector3 right = q * Vector3.right, forward = q * Vector3.forward;
                obstacles.Add((new Vector2(area.x - mx, area.z - mz), new Vector2(right.x, right.z), new Vector2(forward.x, forward.z),
                               area.width * .5f + Width * .5f, area.length * .5f + Width * .5f));
            }
            bool Reserved(Vector3 point)
            {
                var p = new Vector2(point.x, point.z);
                foreach (var area in obstacles)
                {
                    var d = p - area.center;
                    if (Mathf.Abs(Vector2.Dot(d, area.right)) < area.width &&
                        Mathf.Abs(Vector2.Dot(d, area.forward)) < area.length) return true;
                }
                return false;
            }

            int links = 0;
            while (waiting.Count > 0)
            {
                var pairs = new List<(float distance, int pier, Vector3 from, Vector3 to)>();
                foreach (int i in waiting)
                    foreach (int j in connected)
                        foreach (var from in shores[j])
                            foreach (var to in shores[i])
                                pairs.Add(((to - from).sqrMagnitude, i, from, to));
                pairs.Sort((a, b) => a.distance.CompareTo(b.distance));
                int target = -1;
                foreach (var pair in pairs)
                {
                    var path = FindPath(pair.from, pair.to, Ground, Reserved);
                    if (path == null) continue;
                    var frame = new GameObject($"Timber boardwalk {++links}").transform;
                    frame.SetParent(parent, false);
                    for (int i = 1; i < path.Count; i++) PlaceSpan(frame, path[i - 1], path[i], Ground, platform, pile);
                    target = pair.pier;
                    break;
                }
                if (target < 0) break;
                connected.Add(target);
                waiting.Remove(target);
            }
            if (links > 0 || waiting.Count > 0)
                Debug.Log($"[Harbor] boardwalk: {links} linked, {waiting.Count} without a shoreline route");
            return;

            Vector3 Point(HarborDistrict.Area area, float u, float v, float y)
            {
                var (x, z) = area.Point(u, v);
                return new Vector3(x - mx, y, z - mz);
            }
        }

        static List<Vector3> FindPath(Vector3 from, Vector3 to, Func<Vector3, float> ground, Func<Vector3, bool> reserved)
        {
            bool Clear(Vector3 a, Vector3 b)
            {
                var side = Vector3.Cross(Vector3.up, b - a).normalized * (Width * .5f);
                float horizontal = new Vector2(b.x - a.x, b.z - a.z).magnitude;
                if (Mathf.Abs(a.y - b.y) > .25f * horizontal + .05f) return false;
                int steps = Mathf.Max(2, Mathf.CeilToInt(horizontal / 2f));
                for (int i = 0; i <= steps; i++)
                {
                    var p = Vector3.Lerp(a, b, i / (float)steps);
                    if (reserved(p) || Mathf.Max(ground(p), ground(p + side), ground(p - side)) > p.y - .08f) return false;
                }
                return true;
            }

            float x0 = Mathf.Min(from.x, to.x) - 48f, z0 = Mathf.Min(from.z, to.z) - 48f;
            int width = Mathf.CeilToInt((Mathf.Abs(to.x - from.x) + 96f) / Step) + 1;
            int height = Mathf.CeilToInt((Mathf.Abs(to.z - from.z) + 96f) / Step) + 1;
            int size = width * height;
            var cost = new float[size];
            var previous = new int[size];
            var points = new Vector3[size];
            var valid = new bool[size];
            var closed = new bool[size];
            var open = new SortedSet<(float estimate, int cell)>();
            Array.Fill(cost, float.PositiveInfinity);
            float low = Mathf.Min(from.y, to.y), high = Mathf.Max(from.y, to.y);
            for (int k = 0; k < size; k++)
            {
                var p = new Vector3(x0 + k % width * Step, low, z0 + k / width * Step);
                float h = ground(p);
                p.y = Mathf.Max(low, h + .35f);
                points[k] = p;
                valid[k] = p.y <= high + .7f && !reserved(p);
                if (!valid[k] || (p - from).sqrMagnitude > 64f || !Clear(from, p)) continue;
                cost[k] = Vector3.Distance(from, p);
                previous[k] = -1;
                open.Add((cost[k] + Vector3.Distance(p, to), k));
            }

            while (open.Count > 0)
            {
                var item = open.Min;
                open.Remove(item);
                int k = item.cell;
                if (closed[k]) continue;
                closed[k] = true;
                var p = points[k];
                if ((p - to).sqrMagnitude < 64f && Clear(p, to))
                {
                    var path = new List<Vector3> { to };
                    for (int at = k; at >= 0; at = previous[at]) path.Add(points[at]);
                    path.Add(from);
                    path.Reverse();
                    // Remove only straight, validated spans. Keep bends where they skirt rocks or berths.
                    for (int i = 1; i < path.Count - 1;)
                    {
                        var a = path[i] - path[i - 1];
                        var b = path[i + 1] - path[i];
                        if (Vector3.Angle(a, b) < 8f && Clear(path[i - 1], path[i + 1])) path.RemoveAt(i);
                        else i++;
                    }
                    return path;
                }
                for (int z = -1; z <= 1; z++)
                    for (int x = -1; x <= 1; x++)
                    {
                        int i = k % width + x, j = k / width + z;
                        if (i < 0 || i >= width || j < 0 || j >= height) continue;
                        int next = j * width + i;
                        if (closed[next] || !valid[next]) continue;
                        var q = points[next];
                        float water = Mathf.Max(0f, -ground(q) - 1.5f);
                        float d = cost[k] + Vector3.Distance(p, q) * (1f + .09f * water);
                        if (d >= cost[next] || !Clear(p, q)) continue;
                        cost[next] = d;
                        previous[next] = k;
                        open.Add((d + Vector3.Distance(q, to), next));
                    }
            }
            return null;
        }

        static void PlaceSpan(Transform parent, Vector3 from, Vector3 to, Func<Vector3, float> ground, GameObject platform, GameObject pile)
        {
            Vector3 direction = to - from;
            float length = direction.magnitude;
            if (length < .05f) return;
            var rotation = Quaternion.LookRotation(direction) * Quaternion.Euler(0f, 180f, 0f);
            int count = Mathf.CeilToInt(length / 4f);
            float span = length / count;
            for (int i = 0; i < count; i++)
            {
                var top = Vector3.Lerp(from, to, (i + .5f) / count);
                var deck = UnityEngine.Object.Instantiate(platform, top - rotation * Vector3.up * .3f, rotation, parent).transform;
                deck.localScale = new Vector3(Width / 4f, 1f, (span + .12f) / 4f);
                Vector3 side = rotation * Vector3.right * (Width * .35f);
                Pile(top + side);
                Pile(top - side);
            }

            void Pile(Vector3 top)
            {
                float floor = ground(top) - .2f, upper = top.y - .4f;
                if (upper - floor < 1.6f) return;
                var post = UnityEngine.Object.Instantiate(pile, new Vector3(top.x, (floor + upper) * .5f, top.z), Quaternion.identity, parent).transform;
                post.localScale = new Vector3(.38f, upper - floor, .38f);
            }
        }
    }
}
