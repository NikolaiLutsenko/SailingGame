using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GLTFast;
using SailingGame.MapGen;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SailingGame.World
{
    // The art sample is only loaded by the voyage screenshot command.
    static class HarborAssetPreview
    {
        const float Deck = 2.62f;
        const float BayLength = 2.9f;

        internal static async Task<Transform> Place(string folder, Transform quay, LandGround terrain, HarborDistrict district, Vector2 mapOrigin)
        {
            var dock = quay.parent.Find("Decorative landing 1");
            var shoreFrame = dock != null ? dock : quay;
            var sample = new GameObject("Harbor asset sample").transform;
            sample.SetParent(quay.parent, false);
            sample.rotation = shoreFrame.rotation;

            // Follow the waterline found under the boathouse. On a gentle beach the deck's height contour is much further inland.
            Vector3 shore = shoreFrame.position - (dock == null ? 32f * shoreFrame.right : Vector3.zero);
            float Coast(Vector3 line, float height)
            {
                float best = float.PositiveInfinity;
                float previous = terrain.At(line - 81f * sample.forward);
                for (float z = -80f; z <= 120f; z += 1f)
                {
                    float next = terrain.At(line + z * sample.forward);
                    if (previous >= height && next < height && Mathf.Abs(z) < Mathf.Abs(best))
                        best = z - (height - next) / (previous - next);
                    previous = next;
                }
                return float.IsPositiveInfinity(best) ? 0f : best;
            }
            const float deckHeight = .85f;
            Vector3 boatLine = shore + 3.65f * sample.right;
            float boatStart = Coast(boatLine, 0f);
            float deckStart = boatStart - 5f;
            sample.position = shore + deckStart * sample.forward + (deckHeight - Deck) * Vector3.up;

            var modules = await Load(folder, "modular_wooden_pier/modular_wooden_pier.gltf", sample);
            var boathouse = await Load(folder, "boathouse-shingles.glb", sample);
            var barrels = await Load(folder, "wooden_barrels_01/wooden_barrels_01.gltf", sample);
            var crates = await Load(folder, "wooden_crate_02/wooden_crate_02.gltf", sample);

            // Use one repeatable, braced deck bay from the source kit. The rest of the source scene is a parts display.
            var bay = Find(modules, "modular_wooden_pier_section_03");
            for (int i = 0; i < 6; i++)
            {
                float stretch = 1f + .22f * i;
                var section = PlacePart(bay, sample, new Vector3(1.12f, Deck * (1f - stretch), .32f + i * BayLength), 0);
                section.localScale = new Vector3(1f, stretch, 1f);
                if (i == 0)
                {
                    section.localRotation = Quaternion.Euler(-10f, 0f, 0f);
                    section.localPosition -= .43f * Vector3.up;
                }
            }

            // Land the stone end on the shore with the piled end facing the water.
            boathouse.localPosition = new Vector3(3.65f, Deck - deckHeight, boatStart - deckStart + 1.1f);
            boathouse.localRotation = Quaternion.Euler(0, 180, 0);
            PlacePart(Find(barrels, "wooden_barrels_01_barrel01"), sample, new Vector3(-.74f, Deck, 4.1f), 15);
            PlacePart(Find(barrels, "wooden_barrels_01_barrel02"), sample, new Vector3(-.79f, Deck, 4.95f), -22);
            PlacePart(Find(barrels, "wooden_barrels_01_barrel01"), sample, new Vector3(.75f, Deck, 8.5f), -51);
            Transform crate = Find(crates, "wooden_crate_02_crate");
            Transform lid = Find(crates, "wooden_crate_02_lid");
            foreach (var stack in new[] { new Vector3(-.76f, Deck, 6), new Vector3(-.77f, Deck + .446f, 6), new Vector3(.76f, Deck, 9.65f) })
            {
                var box = PlacePart(crate, sample, stack, 6);
                PlacePart(lid, box, lid.localPosition, 0);
            }
            RefitBoardwalk(quay.parent, bay, sample, terrain);
            RefitBoatLandings(quay.parent, dock, bay, terrain);
            if (district != null) await GrowPiers(folder, quay.parent, bay, terrain, district, mapOrigin);
            modules.gameObject.SetActive(false);
            barrels.gameObject.SetActive(false);
            crates.gameObject.SetActive(false);
            if (dock != null) dock.gameObject.SetActive(false);
            Debug.Log(FormattableString.Invariant($"[Harbor asset preview] Four source models loaded, ground at landing {terrain.At(sample.position):F2} m, boathouse ground {terrain.At(boathouse.position):F2} m"));
            return sample;
        }

        static async Task GrowPiers(string folder, Transform harbor, Transform source, LandGround terrain, HarborDistrict district, Vector2 mapOrigin)
        {
            var old = harbor.Cast<Transform>().Where(t => t.name.StartsWith("Timber pier ", StringComparison.Ordinal)).ToArray();
            var layout = HarborTimberLayout.Grow(old, district, mapOrigin, p => terrain.At(new Vector3(p.x, 0f, p.y)));
            var parts = await Load(folder, "pier-bay.glb", harbor);
            var bay = Find(parts, "modular_wooden_pier_section_03");
            bay.GetComponentInChildren<MeshRenderer>().sharedMaterials = source.GetComponentInChildren<MeshRenderer>().sharedMaterials;
            var group = new GameObject("Generated timber piers").transform;
            group.SetParent(harbor, false);
            for (int i = 0; i < old.Length; i++)
                if (layout.replaced[i]) old[i].gameObject.SetActive(false);
            foreach (var run in layout.decks)
            {
                var frame = new GameObject(run.landing ? "Small boat landing" : "Timber pier run").transform;
                frame.SetParent(group, false);
                var rotation = Quaternion.LookRotation(new Vector3(run.Along.x, 0f, run.Along.y));
                int count = Mathf.CeilToInt(run.Length / 4.3f);
                for (int i = 0; i < count; i++)
                {
                    Vector2 at = Vector2.Lerp(run.start, run.end, (i + .5f) / count);
                    DeckBay(bay, frame, new Vector3(at.x, 2.1f, at.y), rotation, run.width, run.Length / count + .14f, terrain);
                }
            }
            parts.gameObject.SetActive(false);
            Debug.Log($"[Harbor timber] {layout.replaced.Count(p => p)}/{old.Length} trunks replaced, {layout.wings} working wings, " +
                      $"{layout.landings} small landings, {layout.berths.Count} verified ship positions and turns, {layout.coastalBerths} for shallow-draft ships");
            foreach (var run in layout.decks)
                Debug.Log(FormattableString.Invariant($"[Harbor timber] run {run.start} → {run.end}, {run.Length:F1} × {run.width:F1} m"));
        }

        static void RefitBoatLandings(Transform harbor, Transform station, Transform bay, LandGround terrain)
        {
            Material timber = bay.GetComponentInChildren<MeshRenderer>().sharedMaterials[1];
            int decks = 0;
            foreach (Transform landing in harbor)
            {
                if (landing == station || !landing.name.StartsWith("Decorative landing ", StringComparison.Ordinal)) continue;
                foreach (var renderer in landing.GetComponentsInChildren<MeshRenderer>())
                {
                    var piece = renderer.transform;
                    if (piece.name.StartsWith("Dock_Platform_4m", StringComparison.Ordinal))
                    {
                        Vector3 top = piece.TransformPoint(.3f * Vector3.up);
                        DeckBay(bay, landing, top, piece.rotation, 4f * piece.lossyScale.x, 4f * piece.lossyScale.z, terrain);
                        piece.gameObject.SetActive(false);
                        decks++;
                    }
                    else if (piece.name.StartsWith("Dock_", StringComparison.Ordinal))
                    {
                        var materials = renderer.sharedMaterials;
                        Array.Fill(materials, timber);
                        renderer.sharedMaterials = materials;
                    }
                }
            }
            Debug.Log($"[Harbor asset preview] Refitted {decks} deck bays at decorative boat landings");
        }

        static void RefitBoardwalk(Transform harbor, Transform bay, Transform landing, LandGround terrain)
        {
            const float width = 3.2f;
            var boardwalks = harbor.Cast<Transform>().Where(t => t.name.StartsWith("Timber boardwalk ", StringComparison.Ordinal)).ToArray();
            float shortest = float.PositiveInfinity;
            Vector3 from = default, to = default;
            int replaced = 0;
            foreach (Transform boardwalk in boardwalks)
            {
                var spans = boardwalk.Cast<Transform>().Where(t => t.name.StartsWith("Dock_Platform_4m.025", StringComparison.Ordinal)).ToArray();
                foreach (var old in spans)
                {
                    float length = old.localScale.z * 4f;
                    Vector3 center = old.position + old.up * .3f;
                    DeckBay(bay, boardwalk, center, old.rotation, width, length, terrain);
                    old.gameObject.SetActive(false);
                    replaced++;

                    // Keep the original route, and join its closest usable edge to the side of the station landing.
                    for (float z = 10f; z <= 16.5f; z += .5f)
                    {
                        Vector3 start = landing.TransformPoint(new Vector3(-1.03f, Deck, z));
                        Vector3 delta = start - center;
                        float u = Mathf.Clamp(Vector3.Dot(delta, old.right), -width * .5f, width * .5f);
                        float v = Mathf.Clamp(Vector3.Dot(delta, old.forward), -length * .5f, length * .5f);
                        Vector3 end = center + old.right * u + old.forward * v;
                        float horizontal = new Vector2(end.x - start.x, end.z - start.z).magnitude;
                        float distance = Vector3.Distance(start, end);
                        if (distance >= shortest || horizontal < .5f || Mathf.Abs(end.y - start.y) > horizontal * .33f) continue;
                        if (terrain.At((start + end) * .5f) > (start.y + end.y) * .5f - .15f) continue;
                        shortest = distance;
                        from = start;
                        to = end;
                    }
                }
            }

            if (shortest <= 9f)
            {
                var rotation = Quaternion.LookRotation(to - from, Vector3.up);
                int count = Mathf.CeilToInt(shortest / BayLength);
                for (int i = 0; i < count; i++)
                    DeckBay(bay, landing, Vector3.Lerp(from, to, (i + .5f) / count), rotation, 2.15f, shortest / count + .25f, terrain);
            }
            else
            {
                Debug.LogWarning("[Harbor asset preview] No short link from the station to the boardwalk");
            }
            Debug.Log(FormattableString.Invariant($"[Harbor asset preview] Refitted {replaced} boardwalk bays, station link {shortest:F2} m"));
        }

        static void DeckBay(Transform bay, Transform parent, Vector3 top, Quaternion rotation, float width, float length, LandGround terrain)
        {
            const float bayWidth = 2.51f;
            float stretch = Mathf.Max(1f, (top.y - terrain.At(top) + .25f) / 1.85f);
            var scale = new Vector3(width / bayWidth, stretch, length / BayLength);
            var center = new Vector3(-.975f, Deck, 1.129f);
            var section = Object.Instantiate(bay, top - rotation * Vector3.Scale(center, scale), rotation, parent);
            section.localScale = scale;
        }

        static async Task<Transform> Load(string folder, string file, Transform parent)
        {
            string path = Path.GetFullPath(Path.Combine(folder, file));
            var root = new GameObject(Path.GetFileNameWithoutExtension(file)).transform;
            root.SetParent(parent, false);
            var gltf = new GltfImport();
            if (!await gltf.Load(new Uri(path)) || !await gltf.InstantiateMainSceneAsync(root))
                throw new InvalidOperationException($"Failed to load harbor preview asset {path}");
            return root;
        }

        static Transform Find(Transform root, string name) => root.GetComponentsInChildren<Transform>()
            .First(t => t.name == name);

        static Transform PlacePart(Transform source, Transform parent, Vector3 at, float yaw)
        {
            var model = Object.Instantiate(source, parent, false);
            model.SetLocalPositionAndRotation(at, Quaternion.Euler(0, yaw, 0));
            return model;
        }
    }
}
