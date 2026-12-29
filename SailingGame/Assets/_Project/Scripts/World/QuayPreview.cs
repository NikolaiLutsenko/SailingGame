using System;
using System.Collections.Generic;
using SailingGame.MapGen;
using UnityEngine;

namespace SailingGame.World
{
    /// <summary>A single opt-in quay on a career coast, checked against the heightmap used in the game.</summary>
    static class QuayPreview
    {
        const float Deck = 2.8f;
        const float HalfQuay = 152f;

        [Serializable]
        internal sealed class Site
        {
            public int seed, island = -1;
            public float x, z, yaw;
            public bool dredge;
            public float plotAcross, plotAlong, exitOffset;
            public float townAcross, townAlong;
            public HarborDistrict district;
            public float viewAcross, viewForward, viewHeight;
            public float shipForward;
            public string shipClass;
        }

        internal static Transform PlaceDistrict(IslandMap island, LandGround terrain, HarborDistrict plan, float mx, float mz,
                                                bool legacyBoardwalk = false)
        {
            if (terrain == null || island.stoneQuaySegment == null || island.timberPierSegment == null || island.harborFittings == null)
            {
                Debug.LogError("[Harbor] terrain or pier models missing");
                return null;
            }
            float Depth(HarborDistrict.Area a)
            {
                var rotation = Quaternion.Euler(0, a.yaw, 0);
                return MinimumDepth(terrain, new Vector3(a.x - mx, 0f, a.z - mz), rotation * Vector3.right, rotation * Vector3.forward,
                    -a.width * .5f, a.width * .5f, -a.length * .5f, a.length * .5f);
            }

            bool generated = plan.timberLayout != null && island.harborTimberBay != null;
            bool timberQuay = plan.depth > 0f && plan.depth < 6.2f && island.harborTimberBay != null;
            if (!generated)
            {
                float minimum = float.PositiveInfinity;
                foreach (var area in plan.navigation) minimum = Mathf.Min(minimum, Depth(area));
                foreach (var berth in plan.Berths()) minimum = Mathf.Min(minimum, Depth(berth));
                if (minimum < plan.RequiredDepth)
                {
                    Debug.LogWarning(FormattableString.Invariant($"[Harbor] design depth failed on the final heightmap: {minimum:F2} m"));
                    return null;
                }
            }
            var group = new GameObject("Harbor district");
            var fittings = new Dictionary<string, GameObject>();
            foreach (var part in island.harborFittings.GetComponentsInChildren<Transform>(true))
                fittings[part.name] = part.gameObject;
            void Fit(string name, Transform parent, Vector3 at, Vector3 scale)
            {
                var fitting = UnityEngine.Object.Instantiate(fittings[name], parent, false).transform;
                fitting.localPosition = at;
                fitting.localRotation = Quaternion.Euler(0, 180, 0);
                fitting.localScale = scale;
            }
            Transform main = null, firstTimber = null;
            float bank = float.PositiveInfinity;
            int stone = 0, timber = 0, decorative = 0, links = 0, wings = 0;
            foreach (var pier in plan.piers)
            {
                if (generated && pier.timber) continue;
                string name = pier.decorative ? $"Decorative landing {++decorative}" :
                              pier.timber ? $"Timber pier {++timber}" : timberQuay ? "Timber quay" : $"Stone quay {++stone}";
                var frame = new GameObject(name).transform;
                frame.SetParent(group.transform, false);
                frame.SetPositionAndRotation(new Vector3(pier.x - mx, 0f, pier.z - mz), Quaternion.Euler(0, pier.yaw, 0));
                if (pier.decorative)
                {
                    string landing = pier.landing == 3 ? "RuinedLanding" : pier.landing == 2 ? "LandingF" : "LandingT";
                    Fit(landing, frame, Vector3.zero, Vector3.one);
                    continue;
                }
                if (!pier.timber && timberQuay)
                {
                    HarborDecks.PlaceQuay(island, terrain, frame, pier.smallStone ? 66f : 101f);
                    main ??= frame;
                    continue;
                }
                var model = UnityEngine.Object.Instantiate(pier.timber ? island.timberPierSegment : island.stoneQuaySegment, frame, false);
                model.transform.localRotation = Quaternion.Euler(0, 180, 0);
                if (pier.timber)
                {
                    firstTimber ??= frame;
                    Fit("TimberService", frame, Vector3.zero, Vector3.one);
                    if (pier.wing != 0)
                    {
                        Fit("TimberWing", frame, Vector3.zero, new Vector3(Mathf.Sign(pier.wing), 1, 1));
                        wings++;
                    }
                    continue;
                }
                if (pier.smallStone) model.transform.localScale = new Vector3(.66f, 1, 1);
                if (pier.stores > 0)
                    Fit(pier.stores == 2 ? "StoneService" : "StoneStores", frame, Vector3.zero, Vector3.one);
                int span = pier.smallStone ? 28 : 44;
                for (int x = -span; x <= span; x += 8)
                    bank = Mathf.Min(bank, Ground(terrain, frame.TransformPoint(new Vector3(x, 0, -9f))));
                if (main == null) main = frame;
            }
            if (plan.joins != null)
                foreach (var join in plan.joins)
                {
                    var frame = new GameObject($"Quay link {++links}").transform;
                    frame.SetParent(group.transform, false);
                    frame.SetPositionAndRotation(new Vector3(join.x - mx, 0f, join.z - mz), Quaternion.Euler(0, join.yaw, 0));
                    int count = Mathf.CeilToInt(join.width / 4f);
                    float span = join.width / count;
                    for (int i = 0; i < count; i++)
                        Fit("QuayJoin", frame, new Vector3((i + .5f) * span - join.width * .5f, 0f, 0f), new Vector3(span / 4f, 1, 1));
                }
            if (generated)
            {
                fittings.TryGetValue("Boat_Rowboat.002", out var rowboat);
                firstTimber = HarborDecks.Place(island, terrain, plan.timberLayout, group.transform, mx, mz, rowboat);
                int large = 0, medium = 0, small = 0, central = 0;
                foreach (var berth in plan.timberLayout.moorings)
                {
                    if (berth.shipClass >= 2) { large++; if (berth.central) central++; }
                    else if (berth.shipClass == 1) medium++;
                    else small++;
                }
                Debug.Log($"[Harbor] port {plan.portId}: {plan.timberLayout.runs.Length} generated deck runs, " +
                          $"{large} ships of the line ({central} central), {medium} frigates, {small} small craft");
            }
            else if (legacyBoardwalk && fittings.TryGetValue("Dock_Platform_4m.025", out var platform) &&
                fittings.TryGetValue("Timber pile extension", out var pile))
                HarborBoardwalk.Place(group.transform, terrain, plan, mx, mz, platform, pile);
            string ground = stone > 0 ? FormattableString.Invariant($", lowest ground behind stone quays {bank:F2} m") : "";
            if (!generated) Debug.Log($"[Harbor] {stone} stone quays, {links} links, {timber} timber piers, {wings} wings, {decorative} decorative landings{ground}");
            if (plan.town != null && plan.town.width > 0 && plan.town.length > 0)
            {
                var town = plan.town;
                var rotation = Quaternion.Euler(0, town.yaw, 0);
                Vector3 sea = rotation * Vector3.forward;
                Vector3 front = new Vector3(town.x - mx, 0f, town.z - mz) + sea * (town.length * .5f);
                var plot = MeasurePlot(terrain, front, rotation * Vector3.right, sea, Mathf.RoundToInt(town.width), Mathf.RoundToInt(town.length));
                Debug.Log("[Harbor] town ground " + plot.Description);
            }
            group.transform.SetParent(island.transform, true);
            return main != null ? main : firstTimber;
        }

        internal static Transform Place(GameObject model, LandGround terrain, Vector3 center, Site site)
        {
            if (model == null || terrain == null)
            {
                Debug.LogError("[Quay] model or terrain missing");
                return null;
            }
            var rotation = Quaternion.Euler(0, site.yaw, 0);
            var right = rotation * Vector3.right;
            var sea = rotation * Vector3.forward;

            // The complete navigable strip overlaps all three large berths and extends into the open sea.
            float approach = MinimumDepth(terrain, center, right, sea, -HarborChannel.HalfWidth, HarborChannel.HalfWidth,
                HarborChannel.Near, HarborChannel.ApproachLength, site.exitOffset);
            float left = MinimumDepth(terrain, center, right, sea, -142f, -50f, 3f, 27f);
            float middle = MinimumDepth(terrain, center, right, sea, -46f, 46f, 3f, 27f);
            float rightBerth = MinimumDepth(terrain, center, right, sea, 50f, 142f, 3f, 27f);
            Debug.Log(FormattableString.Invariant(
                $"[Quay] {HarborChannel.ApproachLength:F0} x 284 m approach: {approach:F2} m; large berths: {left:F2}, {middle:F2}, {rightBerth:F2} m"));
            if (approach < HarborChannel.RequiredDepth || Mathf.Min(left, middle, rightBerth) < HarborChannel.RequiredDepth)
            {
                Debug.LogError("[Quay] design depth failed on the final heightmap");
                return null;
            }
            if (site.dredge)
            {
                var yard = MeasurePlot(terrain, center + site.plotAcross * right + site.plotAlong * sea, right, sea, 144, 72);
                Debug.Log("[Quay] quayside ground " + yard.Description);
                if (!yard.Suitable)
                {
                    Debug.LogError("[Quay] the selected ground behind the quay fails the flatness check");
                    return null;
                }
                FindTownPlot(terrain, center, right, sea, site);
            }

            var shore = new Vector3[77];
            float longest = 0;
            for (int i = 0; i < shore.Length; i++)
            {
                float x = -HalfQuay + 4f * i;
                Vector3 edge = center + x * right;
                float back = 8f;
                while (back <= 680f && Ground(terrain, edge - back * sea) < Deck) back += 4f;
                if (back > 680f)
                {
                    Debug.LogError("[Quay] apron does not reach dry ground along the entire back edge");
                    return null;
                }
                shore[i] = new Vector3(x, Deck, -back);
                longest = Mathf.Max(longest, back);
            }

            var root = new GameObject("Quay coast trial").transform;
            root.SetPositionAndRotation(center, rotation);
            var quay = UnityEngine.Object.Instantiate(model, root, false);
            quay.transform.localRotation = Quaternion.Euler(0, 180, 0); // In the imported model the water is on -Z.
            var materials = quay.GetComponentInChildren<MeshRenderer>().sharedMaterials;
            var stone = Array.Find(materials, m => m != null && m.name.StartsWith("Quay stone fill", StringComparison.Ordinal));
            BuildApron(root, shore, stone != null ? stone : materials[0]);
            Debug.Log(FormattableString.Invariant($"[Quay] local center {center.x:F2}, {center.z:F2}; yaw {site.yaw:F2}; stone apron ties into dry ground over at most {longest:F0} m"));
            return root;
        }

        static float Ground(LandGround terrain, Vector3 at) => terrain.At(at);

        readonly struct Plot
        {
            readonly int width, depth;
            readonly float low, high, grade;

            internal Plot(int width, int depth, float low, float high, float grade)
            {
                this.width = width;
                this.depth = depth;
                this.low = low;
                this.high = high;
                this.grade = grade;
            }

            internal bool Suitable => low >= 2f && high - low <= 8f && grade <= .19f;
            internal string Description => FormattableString.Invariant(
                $"{width} x {depth} m: {low:F1}–{high:F1} m above the sea, max sampled grade {grade:P1}");
        }

        static Plot MeasurePlot(LandGround terrain, Vector3 front, Vector3 right, Vector3 sea, int width, int depth)
        {
            const int step = 12;
            int halfWidth = width / 2;
            float low = float.PositiveInfinity, high = float.NegativeInfinity, grade = 0;
            for (int z = 0; z <= depth; z += step)
                for (int x = -halfWidth; x <= halfWidth; x += step)
                {
                    Vector3 at = front + x * right - z * sea;
                    float h = Ground(terrain, at);
                    low = Mathf.Min(low, h);
                    high = Mathf.Max(high, h);
                    if (z > 0) grade = Mathf.Max(grade, Mathf.Abs(h - Ground(terrain, at + step * sea)) / step);
                    if (x > -halfWidth) grade = Mathf.Max(grade, Mathf.Abs(h - Ground(terrain, at - step * right)) / step);
                }
            return new Plot(width, depth, low, high, grade);
        }

        static void FindTownPlot(LandGround terrain, Vector3 center, Vector3 right, Vector3 sea, Site site)
        {
            // Try the larger footprints first and keep the nearest suitable plot within each footprint.
            foreach (var size in new[] { new Vector2Int(288, 132), new Vector2Int(300, 120), new Vector2Int(240, 120) })
            {
                Plot best = default;
                float across = 0, along = 0, nearest = float.PositiveInfinity;
                for (int z = -60; z <= 36; z += 12)
                    for (int x = -84; x <= 84; x += 12)
                    {
                        int distance = x * x + z * z;
                        if (distance >= nearest) continue;
                        float u = site.townAcross + x, v = site.townAlong + z;
                        var plot = MeasurePlot(terrain, center + u * right + v * sea, right, sea, size.x, size.y);
                        if (!plot.Suitable) continue;
                        nearest = distance;
                        best = plot;
                        across = u;
                        along = v;
                    }
                if (float.IsPositiveInfinity(nearest)) continue;
                Debug.Log(FormattableString.Invariant($"[Quay] town plot {best.Description}, center across {across:F0} m, front {along:F0} m from the quay"));
                return;
            }
            Debug.LogWarning("[Quay] no suitable large town plot near the quay");
        }

        // A cell that touches the rotated rectangle has all its corners within this expanded rectangle.
        // Bounding those samples also bounds every interpolated point on the actual terrain triangles.
        static float MinimumDepth(LandGround terrain, Vector3 center, Vector3 right, Vector3 sea,
            float left, float rightEdge, float near, float far, float exitOffset = 0f)
        {
            var origin = terrain.Place;
            var step = new Vector3(terrain.Step, 0f, terrain.Step);
            float boundLeft = left + Mathf.Min(0f, exitOffset), boundRight = rightEdge + Mathf.Max(0f, exitOffset);
            var corners = new[]
            {
                center + right * boundLeft + sea * near, center + right * boundLeft + sea * far,
                center + right * boundRight + sea * near, center + right * boundRight + sea * far
            };
            float xMin = float.PositiveInfinity, zMin = float.PositiveInfinity;
            float xMax = float.NegativeInfinity, zMax = float.NegativeInfinity;
            foreach (var point in corners)
            {
                xMin = Mathf.Min(xMin, point.x); xMax = Mathf.Max(xMax, point.x);
                zMin = Mathf.Min(zMin, point.z); zMax = Mathf.Max(zMax, point.z);
            }
            int lowX = Mathf.FloorToInt((xMin - origin.x) / step.x);
            int lowZ = Mathf.FloorToInt((zMin - origin.z) / step.z);
            int highX = Mathf.CeilToInt((xMax - origin.x) / step.x);
            int highZ = Mathf.CeilToInt((zMax - origin.z) / step.z);
            if (lowX < 0 || lowZ < 0 || highX >= terrain.Samples || highZ >= terrain.Samples)
                return float.NegativeInfinity;

            float marginX = Mathf.Abs(right.x) * step.x + Mathf.Abs(right.z) * step.z;
            float marginZ = Mathf.Abs(sea.x) * step.x + Mathf.Abs(sea.z) * step.z;
            marginX += marginZ * HarborChannel.MaxCenterSlope(exitOffset);
            float highest = float.NegativeInfinity;
            for (int z = 0; z <= highZ - lowZ; z++)
                for (int x = 0; x <= highX - lowX; x++)
                {
                    var delta = origin + new Vector3((lowX + x) * step.x, 0, (lowZ + z) * step.z) - center;
                    float along = Vector3.Dot(delta, sea);
                    float across = Vector3.Dot(delta, right) - HarborChannel.CenterOffset(along, exitOffset);
                    if (across >= left - marginX && across <= rightEdge + marginX && along >= near - marginZ && along <= far + marginZ)
                        highest = Mathf.Max(highest, terrain.Sample(lowX + x, lowZ + z));
                }
            return float.IsNegativeInfinity(highest) ? float.NegativeInfinity : -(highest + origin.y);
        }

        static void BuildApron(Transform root, Vector3[] shore, Material stone)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            void Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                int k = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
                triangles.Add(k); triangles.Add(k + 1); triangles.Add(k + 2);
                triangles.Add(k); triangles.Add(k + 2); triangles.Add(k + 3);
            }
            Vector3 Front(Vector3 v) => new Vector3(v.x, Deck, -8.29f);
            Vector3 Bottom(Vector3 v) => new Vector3(v.x, -13f, v.z);
            for (int i = 1; i < shore.Length; i++)
                Face(Front(shore[i - 1]), Front(shore[i]), shore[i], shore[i - 1]);
            var a = shore[0];
            var b = shore[shore.Length - 1];
            Face(Front(a), a, Bottom(a), Bottom(Front(a)));
            Face(b, Front(b), Bottom(Front(b)), Bottom(b));
            var mesh = new Mesh { name = "Quay stone apron" };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            var apron = new GameObject("Stone apron to the coast");
            apron.transform.SetParent(root, false);
            apron.AddComponent<MeshFilter>().sharedMesh = mesh;
            apron.AddComponent<MeshRenderer>().sharedMaterial = stone;
        }
    }
}
