using System;
using System.Collections.Generic;
using System.Linq;
using SailingGame.MapGen;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailingGame.World
{
    static class HarborDecks
    {
        // Local bounds of the Poly Haven deck bay, relative to its mesh origin.
        const float BayWidth = 2.51f, BayLength = 2.9f, Deck = 2.62f;
        const float PileAboveDeck = .33f;
        static readonly Vector3 BayTop = new Vector3(-.975f, Deck, 1.129f);
        static readonly Dictionary<(Mesh source, int stretch), Mesh> shortPileBays = new();

        internal static void PlaceQuay(IslandMap island, LandGround ground, Transform frame, float frontage)
        {
            var source = island.harborTimberBay.GetComponentInChildren<MeshFilter>();
            // Use the same bank footprint and deck elevation as the quay sections it can replace.
            var center = frame.TransformPoint(new Vector3(0f, 2.8f, -5f));
            Vector3 half = frame.right * (frontage * .5f);
            Lay(source, frame, ground, center - half, center + half, 11f);
        }

        internal static Transform Place(IslandMap island, LandGround ground, HarborDistrict.TimberLayout layout, Transform parent,
                                        float mx, float mz, GameObject rowboat)
        {
            var source = island.harborTimberBay.GetComponentInChildren<MeshFilter>();
            Transform first = null;
            foreach (var run in layout.runs)
            {
                string name = run.walkway ? "Shore boardwalk" : run.landing ? "Small boat landing" : "Timber pier";
                var frame = new GameObject(name).transform;
                frame.SetParent(parent, false);
                var rotation = Quaternion.Euler(0, run.yaw, 0);
                Vector3 center = new Vector3(run.x - mx, 0f, run.z - mz);
                frame.SetPositionAndRotation(center, rotation);
                if (first == null && !run.walkway) first = frame;
                var from = center - rotation * Vector3.forward * (run.length / 2) + Vector3.up * run.startHeight;
                var to = center + rotation * Vector3.forward * (run.length / 2) + Vector3.up * run.endHeight;
                Lay(source, frame, ground, from, to, run.width);
            }

            // Put a few existing rowboats in the small slots. The stored moorings themselves have no gameplay ships.
            if (rowboat != null)
                foreach (var berth in layout.moorings.Where(m => m.shipClass == 0).Take(6))
                    Object.Instantiate(rowboat, new Vector3(berth.x - mx, 0f, berth.z - mz), Quaternion.Euler(0, berth.yaw + 90f, 0), parent);
            PlaceStation(island, ground, parent, layout.runs, mx, mz);
            return first;
        }

        static void Lay(MeshFilter source, Transform frame, LandGround ground, Vector3 from, Vector3 to, float width)
        {
            float length = Vector3.Distance(from, to);
            var turn = Quaternion.LookRotation(to - from, Vector3.up);
            int count = Mathf.Max(1, Mathf.CeilToInt(length / 4.1f));
            float span = length / count;
            for (int i = 0; i < count; i++)
            {
                Vector3 top = Vector3.Lerp(from, to, (i + .5f) / count);
                float stretch = Mathf.Max(1f, (top.y - ground.At(top) + .25f) / 1.85f);
                var scale = new Vector3(width / BayWidth, stretch, (span + .15f) / BayLength);
                var bay = Object.Instantiate(source, top - turn * Vector3.Scale(BayTop, scale), turn, frame);
                bay.transform.localScale = scale;
                bay.sharedMesh = ShortPileBay(source.sharedMesh, stretch);
            }
        }

        static Mesh ShortPileBay(Mesh source, float stretch)
        {
            // Bays stretch to reach the bottom. Cache a conservative trim for each whole-number stretch.
            int stretchLimit = Mathf.CeilToInt(stretch);
            var key = (source, stretchLimit);
            if (shortPileBays.TryGetValue(key, out var mesh)) return mesh;

            mesh = Object.Instantiate(source);
            var vertices = mesh.vertices;
            float proportion = Mathf.Min(1f, PileAboveDeck / (stretchLimit * (source.bounds.max.y - Deck)));
            // The second submesh in PolyHavenTimberBay is the piles. Keep the planks and the submerged piles intact.
            foreach (int index in mesh.GetIndices(1).Distinct())
                if (vertices[index].y > Deck)
                    vertices[index].y = Deck + (vertices[index].y - Deck) * proportion;
            mesh.vertices = vertices;
            mesh.RecalculateBounds();
            shortPileBays.Add(key, mesh);
            return mesh;
        }

        static void PlaceStation(IslandMap island, LandGround ground, Transform parent, HarborDistrict.TimberRun[] runs, float mx, float mz)
        {
            if (island.harborBoathouse == null) return;
            foreach (var bridge in runs.Where(r => r.walkway))
            {
                var facing = Quaternion.Euler(0f, bridge.yaw, 0f);
                var along = facing * Vector3.forward;
                var side = facing * Vector3.right;
                var start = new Vector3(bridge.x - mx, 0f, bridge.z - mz) - along * (bridge.length * .5f);
                for (float offset = 6f; offset <= bridge.length - 6f; offset += 4f)
                    foreach (float sign in new[] { -1f, 1f })
                    {
                        Vector3 at = start + along * offset + side * (sign * 6.3f);
                        float front = ground.At(at + sign * side * 3.5f);
                        float back = ground.At(at - sign * side * 3f);
                        if (front > -.35f || front < -2.5f || back < -.2f || back > 1.6f) continue;
                        if (runs.Any(r => !ReferenceEquals(r, bridge) && Within(r, at, mx, mz))) continue;
                        Object.Instantiate(island.harborBoathouse, at, Quaternion.LookRotation(-sign * side), parent);
                        float height = Mathf.Lerp(bridge.startHeight, bridge.endHeight, offset / bridge.length);
                        PlaceCargo(island, parent, start + along * offset - side * (sign * 1.03f) + height * Vector3.up, along);
                        return;
                    }
            }
        }

        static bool Within(HarborDistrict.TimberRun r, Vector3 p, float mx, float mz)
        {
            var pose = Quaternion.Euler(0f, r.yaw, 0f);
            var d = Quaternion.Inverse(pose) * (p - new Vector3(r.x - mx, 0f, r.z - mz));
            return Mathf.Abs(d.x) < r.width / 2 + 5f && Mathf.Abs(d.z) < r.length / 2 + 5f;
        }

        static void PlaceCargo(IslandMap island, Transform parent, Vector3 at, Vector3 along)
        {
            var turn = Quaternion.LookRotation(along);
            var prefab = island.harborBarrels;
            if (prefab != null)
            {
                var barrels = prefab.GetComponentsInChildren<Transform>(true).Where(t => t.name.StartsWith("wooden_barrels_01_barrel", StringComparison.Ordinal)).Take(2);
                int i = 0;
                foreach (var barrel in barrels) Object.Instantiate(barrel.gameObject, at + along * (.94f * i++), turn, parent);
            }
            if (island.harborCrate != null) Object.Instantiate(island.harborCrate, at + along * 2.3f, turn, parent);
        }
    }
}
