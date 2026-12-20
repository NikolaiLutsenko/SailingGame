using System.Collections.Generic;
using System.IO;
using SailingGame.Ship;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Makes a ship's wood look like used wood instead of plastic (editor, at scene build time, any ship):
    /// 1. Bakes ambient occlusion into a 3D texture around the hull: for every cell near the geometry, rays in all
    ///    directions measure how enclosed it is (under the bulwarks, between the guns, in the gun ports, where the deck
    ///    meets the sides). The model's planking is low-poly, so per-vertex AO would not show any of that.
    /// 2. Writes each vertex's ship-space position (pushed a little off the surface) into TEXCOORD2: the shader samples
    ///    the AO there and uses it for per-plank variation and the waterline. Moving parts keep their baked values.
    /// 3. Swaps the imported glTF materials for SailingGame/ShipSurface ones (same colour / normal maps), with a
    ///    roughness set per kind of material (wood, iron, rope, glass…) instead of the model's single value.
    /// Run after the rig builder (it cuts the model into the objects that the game moves).
    /// </summary>
    public static class ShipSurfaceBuilder
    {
        const float Voxel = 0.25f;            // AO cell size, m
        const float RayLength = 3f;           // occluders further away than this do not darken
        const int RayCount = 64;
        // Samples are taken this far off the surface: more than a cell, so the trilinear lookup never reaches cells
        // inside the wood
        const float SampleOffset = Voxel * 1.2f;
        const float AboveDeck = 5f;           // the box reaches this high above the deck (rigging above: no AO)
        const int BakeLayer = 31;
        static readonly Vector3 BakeOffset = new Vector3(0f, -10000f, 0f);

        class MatSpec
        {
            public string[] names;
            public float smoothness = 0.12f, metallic, smoothVar = 0.06f, colorVar = 0.08f, grain = 0.12f, dirt = 0.35f;
            public float saturation = 1f, brightness = 1f;   // weathered paint
            public float aoStrength = 1f;                    // the baked AO's share
            public bool hull;
            // Detail material (DetailSlices): slice, metres per tile, strengths
            public int detail = -1;
            public float detailScale = 2f, detailAlbedo = 0.6f, detailRough = 0.5f, detailAO = 0.6f, detailBump = 1f;
            // Planking and everyday wear (MECHANICS.md -> M14): hue per plank, chipped paint and grime, puddles on decks,
            // slime and weed at the waterline. seams: the shader's own plank seams, only for a texture without plank gaps
            // (every planked texture of ours has its gaps painted in: two sets of seams would show)
            public float seams, plankWidth = 0.24f, plankLength = 6f, hue = 0.03f, wear = 0.25f, puddles, algae;
            // Only for this ship (its GameObject / ShipProfile name); null: any ship. Each ship's paint is its own
            // (.claude/rules/ships.md, "no reuse"): a ship whose paint differs gets its own entries ahead of the shared ones
            public string ship;
            // The texture is the paint: the model's colour factor (the generator's shared tints, e.g. HullOchre's
            // yellowing 1/0.95/0.85 from the old ochre chequer) is dropped
            public bool ownColour;
        }

        // Slices of Art/Textures/Detail/DetailPack.png (Tools/Textures/build_detail_textures.py, CC0 from Poly Haven):
        // keep in step with SETS there
        internal const int PaintedPlanks = 0, DeckPlanks = 1, SparWood = 2, Iron = 3, CopperPlate = 4, Canvas = 5, Hessian = 6;
        const int DetailSlices = 7;
        const string DetailPackPath = "Assets/_Project/Art/Textures/Detail/DetailPack.png";

        // First match wins (material names contain these)
        static readonly MatSpec[] Specs =
        {
            // A finished figurehead, painted and gilt in its own textures (#111, Victory's cherubs): metal and gloss from its
            // mask (× these), no wood over the faces, no chipped paint. Half the mask's metal: a full one mirrors the dark sea
            // in the shade, and the gilding and the arms went black (2026-12-15); the AO cells (0.25 m) are coarse for it too
            new MatSpec { names = new[] { "FigureHeadPainted" }, smoothness = 1f, metallic = 0.45f, smoothVar = 0f, colorVar = 0f, hue = 0f, grain = 0f, dirt = 0.1f, wear = 0f, brightness = 1.5f, aoStrength = 0.5f },
            // HMS Victory V2 (#268): her pictures carry the paint themselves; V2_Side is the bottom and the sides (Side2-4). T2_: Santisima Trinidad 2 (#270), IM_: HMS Implacable (#273), AG_: HMS Agamemnon (#276), RU_: Admiraal de Ruyter (#277), BU_: Bucentaure (#278), PN_: the Dutch pinnace (#287), DU_: the Dutch ship (#286), IN_: Ingermanland (#285), UC_: USS Constitution (#284), LE_: HMS Leopard (#283), PA_: HMS Pandora (#282), the same
            new MatSpec { names = new[] { "V2_FigureHead", "V2_Carving", "T2_FigureHead", "T2_Carving", "IM_FigureHead", "IM_Carving", "AG_FigureHead", "AG_Carving", "RU_FigureHead", "RU_Carving", "BU_FigureHead", "PN_FigureHead", "DU_FigureHead", "IN_FigureHead", "UC_FigureHead", "LE_FigureHead", "PA_FigureHead", "BU_Carving", "PN_Carving", "DU_Carving", "IN_Carving", "UC_Carving", "LE_Carving", "PA_Carving" }, smoothness = 0.3f, smoothVar = 0.05f, colorVar = 0f, hue = 0f, grain = 0f, dirt = 0.35f, wear = 0f, aoStrength = 0.7f },
            new MatSpec { names = new[] { "V2_Side", "V2_Board", "T2_Side", "T2_Board", "IM_Side", "AG_Side", "RU_Side", "BU_Side", "PN_Side", "DU_Side", "IN_Side", "UC_Side", "LE_Side", "PA_Side" }, smoothness = 0.17f, smoothVar = 0.07f, colorVar = 0.06f, grain = 0.1f, hull = true, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.55f, detailRough = 0.5f, detailBump = 1.2f, plankWidth = 0.3f, plankLength = 8f, wear = 0.3f, algae = 0.8f },
            new MatSpec { names = new[] { "V2_Rail", "V2_Painted", "T2_Rail", "T2_Painted", "T2_Inside", "IM_Rail", "IM_Inside", "AG_Rail", "AG_Inside", "RU_Rail", "RU_Inside", "BU_Rail", "PN_Rail", "DU_Rail", "IN_Rail", "UC_Rail", "LE_Rail", "PA_Rail", "BU_Inside", "PN_Inside", "DU_Inside", "IN_Inside", "UC_Inside", "LE_Inside", "PA_Inside" }, smoothness = 0.16f, smoothVar = 0.07f, colorVar = 0.05f, grain = 0.1f, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.55f, detailRough = 0.5f, detailBump = 1.2f, wear = 0.25f },
            new MatSpec { names = new[] { "V2_Spar", "V2_Fittings", "T2_Spar", "T2_Fittings", "IM_Spar", "IM_Fittings", "AG_Spar", "AG_Fittings", "RU_Spar", "RU_Fittings", "BU_Spar", "PN_Spar", "DU_Spar", "IN_Spar", "UC_Spar", "LE_Spar", "PA_Spar", "BU_Fittings", "PN_Fittings", "DU_Fittings", "IN_Fittings", "UC_Fittings", "LE_Fittings", "PA_Fittings" }, smoothness = 0.13f, smoothVar = 0.05f, colorVar = 0.07f, grain = 0.1f, dirt = 0.4f, detail = SparWood, detailScale = 0.8f, detailAlbedo = 0.5f, detailRough = 0.5f, detailBump = 1f, hue = 0.02f, wear = 0.25f },
            new MatSpec { names = new[] { "Glass" }, smoothness = 0.9f, smoothVar = 0f, colorVar = 0f, grain = 0f, dirt = 0f, wear = 0f },
            new MatSpec { names = new[] { "GunBore" }, smoothness = 0.05f, smoothVar = 0f, colorVar = 0f, grain = 0f, dirt = 0f, wear = 0f, hue = 0f },   // the dark inside of a barrel
            new MatSpec { names = new[] { "PropWater" }, smoothness = 0.95f, smoothVar = 0f, colorVar = 0f, grain = 0f, dirt = 0f, wear = 0f },
            new MatSpec { names = new[] { "Lantern", "Spyglass" }, smoothness = 0.4f, metallic = 0.6f, smoothVar = 0.05f, colorVar = 0.03f, grain = 0f, detail = Iron, detailScale = 0.6f, detailAlbedo = 0.4f, detailBump = 0.4f, wear = 0.1f },
            new MatSpec { names = new[] { "CannonMetal", "BarrelMetal", "CaskHoop" }, smoothness = 0.32f, metallic = 0.35f, smoothVar = 0.05f, colorVar = 0.03f, grain = 0f, detail = Iron, detailScale = 1.2f, detailAlbedo = 0.5f, detailRough = 0.6f, detailBump = 0.6f, wear = 0.15f },
            new MatSpec { names = new[] { "MetalRusty" }, smoothness = 0.18f, metallic = 0.15f, smoothVar = 0.05f, colorVar = 0.05f, grain = 0f, hull = true, detail = Iron, detailScale = 1.5f, detailAlbedo = 0.6f, detailRough = 0.6f },
            // Gold leaf: a metal, glossy, with darker tarnish in the crevices (dirt) - not yellow paint. Its variation is in
            // its own texture (Shared/Gilt_GoldLeaf): no per-plank tones (they striped the round carvings like wood)
            new MatSpec { names = new[] { "Gilt" }, smoothness = 0.66f, metallic = 1f, smoothVar = 0.03f, colorVar = 0f, hue = 0f, grain = 0f, dirt = 0.55f, detail = Iron, detailScale = 0.6f, detailAlbedo = 0.08f, detailRough = 0.25f, detailBump = 0.25f, wear = 0.06f },
            // Bronze (Bon Homme Richard's figurehead): a darker, duller metal than gold leaf, patina in the crevices
            new MatSpec { names = new[] { "Bronze" }, smoothness = 0.5f, metallic = 1f, smoothVar = 0.05f, colorVar = 0f, hue = 0f, grain = 0f, dirt = 0.6f, detail = Iron, detailScale = 0.6f, detailAlbedo = 0.15f, detailRough = 0.35f, detailBump = 0.3f, wear = 0.08f },
            new MatSpec { names = new[] { "Iron" }, smoothness = 0.3f, metallic = 0.35f, smoothVar = 0.06f, colorVar = 0.04f, grain = 0f, dirt = 0.3f, detail = Iron, detailScale = 1.2f, detailAlbedo = 0.5f, detailRough = 0.6f, detailBump = 0.6f, wear = 0.15f },
            new MatSpec { names = new[] { "Copper" }, smoothness = 0.3f, metallic = 0.45f, smoothVar = 0.12f, colorVar = 0.12f, grain = 0f, hull = true, detail = CopperPlate, detailScale = 1.6f, detailAlbedo = 0.7f, detailRough = 0.6f, detailBump = 1.2f, wear = 0f, algae = 0.9f },
            // HMS Victory 1805 (scheme C, MECHANICS.md -> M14.11): textures painted at the scheme's colours (graphite #3B3F47,
            // salmon #DCB690) are 2-4x lighter than the other ships' paint: under the noon sun the salmon burnt to near
            // white in the tone mapping, and the graphite in the shade took the blue sky light as navy. Brought to the
            // other ships' range (salmon lum ~0.30 as Ajax's bright sides, graphite ~0.03 just above their blacks)
            new MatSpec { ship = "HMSVictory", ownColour = true, names = new[] { "HullOchre" }, smoothness = 0.16f, smoothVar = 0.07f, colorVar = 0.09f, grain = 0.1f, hull = true, saturation = 1f, brightness = 0.6f, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.55f, detailRough = 0.5f, detailBump = 1.2f, plankWidth = 0.28f, plankLength = 8f, wear = 0.35f, algae = 0.8f },
            new MatSpec { ship = "HMSVictory", names = new[] { "HullBlack" }, smoothness = 0.18f, smoothVar = 0.08f, colorVar = 0.06f, grain = 0.1f, hull = true, saturation = 0.7f, brightness = 0.56f, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.7f, detailRough = 0.5f, detailBump = 1.2f, plankWidth = 0.3f, plankLength = 8f, wear = 0.4f, algae = 0.8f },
            new MatSpec { names = new[] { "PortLidRed", "RoyalRed" }, smoothness = 0.16f, smoothVar = 0.07f, colorVar = 0.08f, grain = 0.1f, hull = true, saturation = 0.75f, brightness = 0.75f, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.55f, detailRough = 0.5f, detailBump = 1.2f, wear = 0.35f },
            // Bon Homme Richard (2026-12-12, reference painting): the white strake along the 12-pdr ports - BHR_Cream is the
            // paint (linear luminance 0.34), the generator's yellow HullOchre factor dropped, so it reads lead white, not ochre
            new MatSpec { ship = "BonHommeRichard", ownColour = true, names = new[] { "HullOchre" }, smoothness = 0.16f, smoothVar = 0.07f, colorVar = 0.09f, grain = 0.1f, hull = true, saturation = 0.85f, brightness = 0.9f, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.55f, detailRough = 0.5f, detailBump = 1.2f, plankWidth = 0.28f, plankLength = 8f, wear = 0.35f, algae = 0.8f },
            new MatSpec { names = new[] { "HullOchre" }, smoothness = 0.16f, smoothVar = 0.07f, colorVar = 0.09f, grain = 0.1f, hull = true, saturation = 0.85f, brightness = 0.9f, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.55f, detailRough = 0.5f, detailBump = 1.2f, plankWidth = 0.28f, plankLength = 8f, wear = 0.35f, algae = 0.8f },
            // boats: painted planks of their sides (clinker-narrow), not the deck's
            new MatSpec { names = new[] { "BoatWhite", "BoatRed" }, smoothness = 0.18f, smoothVar = 0.07f, colorVar = 0.09f, grain = 0.1f, saturation = 0.85f, brightness = 0.9f, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.55f, detailRough = 0.5f, detailBump = 1.2f, plankWidth = 0.14f, plankLength = 5f, wear = 0.5f },
            // Santisima Trinidad: red sides, thin white lines, unpainted bottom
            new MatSpec { names = new[] { "HullRed" }, smoothness = 0.16f, smoothVar = 0.07f, colorVar = 0.1f, grain = 0.1f, hull = true, saturation = 0.85f, brightness = 0.85f, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.55f, detailRough = 0.5f, detailBump = 1.2f, plankWidth = 0.3f, plankLength = 8f, hue = 0.04f, wear = 0.45f, algae = 0.8f },
            new MatSpec { names = new[] { "HullWhite" }, smoothness = 0.18f, smoothVar = 0.06f, colorVar = 0.06f, grain = 0.08f, hull = true, saturation = 0.8f, brightness = 0.82f, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.5f, detailRough = 0.5f, detailBump = 1f, wear = 0.4f, algae = 0.8f },
            new MatSpec { names = new[] { "BottomWood" }, smoothness = 0.12f, smoothVar = 0.06f, colorVar = 0.12f, grain = 0.14f, hull = true, dirt = 0.45f, detail = DeckPlanks, detailScale = 3f, detailAlbedo = 0.6f, detailRough = 0.6f, detailBump = 1.2f, plankWidth = 0.3f, plankLength = 8f, hue = 0.05f, wear = 0.3f, algae = 1f },
            new MatSpec { names = new[] { "HullBlack", "PortBlack", "RoyalBlue" }, smoothness = 0.18f, smoothVar = 0.08f, colorVar = 0.06f, grain = 0.1f, hull = true, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.7f, detailRough = 0.5f, detailBump = 1.2f, plankWidth = 0.3f, plankLength = 8f, wear = 0.4f, algae = 0.8f },
            // Decks: every plank its own shade, caulked seams, worn paths, a few puddles
            new MatSpec { names = new[] { "Deck" }, smoothness = 0.1f, smoothVar = 0.08f, colorVar = 0.14f, grain = 0.14f, dirt = 0.45f, detail = DeckPlanks, detailScale = 3f, detailAlbedo = 0.6f, detailRough = 0.6f, detailBump = 1.2f, plankWidth = 0.25f, plankLength = 7f, hue = 0.05f, wear = 0.5f, puddles = 0.35f },
            new MatSpec { names = new[] { "MastOchre", "TrimOchre", "TrimIvory", "MastWood", "YardWood", "SpritYard", "DarkWood", "Carriage", "PropWood", "PropDarkWood", "CaskWood" }, smoothness = 0.12f, smoothVar = 0.05f, colorVar = 0.1f, grain = 0.12f, dirt = 0.4f, detail = SparWood, detailScale = 0.8f, detailAlbedo = 0.6f, detailRough = 0.5f, detailBump = 1f, hue = 0.04f, wear = 0.35f },
            new MatSpec { names = new[] { "Gasket", "Hammocks", "PropSack" }, smoothness = 0.04f, smoothVar = 0.02f, colorVar = 0.08f, grain = 0f, dirt = 0.3f, detail = Hessian, detailScale = 0.5f, detailAlbedo = 0.5f, detailRough = 0.4f, detailBump = 0.8f, hue = 0.04f, wear = 0f },
            new MatSpec { names = new[] { "Rope" }, smoothness = 0.04f, smoothVar = 0.02f, colorVar = 0.05f, grain = 0f, dirt = 0.25f, detail = Hessian, detailScale = 0.25f, detailAlbedo = 0.5f, detailRough = 0.4f, detailBump = 0.5f, wear = 0f },
            new MatSpec { names = new[] { "Sail", "Flag", "PropCanvas" }, smoothness = 0.05f, smoothVar = 0.01f, colorVar = 0.02f, grain = 0f, dirt = 0.2f, detail = Canvas, detailScale = 0.6f, detailAlbedo = 0.4f, detailRough = 0.3f, detailBump = 0.5f, wear = 0f },
            // Red paint band: the texture's red is almost pure (178, 53, 32) and glows like neon in the light
            new MatSpec { names = new[] { "Plank_03" }, smoothness = 0.16f, smoothVar = 0.07f, colorVar = 0.08f, grain = 0.1f, hull = true, saturation = 0.7f, brightness = 0.72f, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.35f, detailRough = 0.5f, detailBump = 0.8f, wear = 0.35f },
            // Ochre band
            new MatSpec { names = new[] { "Plank_04" }, smoothness = 0.16f, smoothVar = 0.07f, colorVar = 0.08f, grain = 0.1f, hull = true, saturation = 0.85f, brightness = 0.9f, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.35f, detailRough = 0.5f, detailBump = 0.8f, wear = 0.35f },
            new MatSpec { names = new[] { "Plank" }, smoothness = 0.14f, smoothVar = 0.07f, colorVar = 0.08f, grain = 0.12f, hull = true, detail = PaintedPlanks, detailScale = 2.4f, detailAlbedo = 0.35f, detailRough = 0.5f, detailBump = 0.8f, wear = 0.35f },
            new MatSpec { names = new[] { "WoodPlain" }, smoothness = 0.1f, smoothVar = 0.06f, colorVar = 0.1f, grain = 0.14f, dirt = 0.4f, detail = DeckPlanks, detailScale = 3f, detailAlbedo = 0.4f, detailRough = 0.6f, detailBump = 1f, hue = 0.04f, wear = 0.4f, puddles = 0.25f },
            new MatSpec { names = new[] { "WoodBrown", "WoodDark" }, smoothness = 0.12f, smoothVar = 0.05f, colorVar = 0.07f, grain = 0.12f, hull = true, detail = SparWood, detailScale = 0.8f, detailAlbedo = 0.4f, detailRough = 0.5f, detailBump = 0.8f },
            new MatSpec { names = new[] { "" }, smoothness = 0.12f, detail = SparWood, detailScale = 0.8f, detailAlbedo = 0.4f, detailRough = 0.4f, detailBump = 0.8f },   // other wood (carriages, barrels, figurehead)
        };

        /// <summary>
        /// glTF normal maps come in as plain sRGB textures: mark them as normal maps (linear), before the model is loaded.
        /// </summary>
        public static void PrepareTextures(string modelPath)
        {
            // The model's own folder and the textures every ship shares (gold leaf)
            string dir = Path.GetDirectoryName(modelPath).Replace('\\', '/');
            var dirs = new List<string> { dir };
            if (AssetDatabase.IsValidFolder(SharedTexDir)) dirs.Add(SharedTexDir);
            foreach (var guid in AssetDatabase.FindAssets("t:Texture2D", dirs.ToArray()))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!(AssetImporter.GetAtPath(path) is TextureImporter imp)) continue;
                bool normal = Path.GetFileNameWithoutExtension(path).ToLowerInvariant().EndsWith("_normal");
                // Sharp up close and at a slant (MECHANICS.md -> M14.5): the full 4096 px the generator makes,
                // BC7 instead of BC1 (no blocky smear on the plank grain), trilinear + 8x anisotropic, Kaiser mips
                // (a box filter blurs every mip a little more)
                bool changed = false;
                if (Path.GetFileNameWithoutExtension(path).EndsWith(MaskSuffix) && imp.sRGBTexture) { imp.sRGBTexture = false; changed = true; }
                if (normal && imp.textureType != TextureImporterType.NormalMap) { imp.textureType = TextureImporterType.NormalMap; changed = true; }
                if (imp.maxTextureSize != 4096) { imp.maxTextureSize = 4096; changed = true; }
                if (imp.textureCompression != TextureImporterCompression.CompressedHQ) { imp.textureCompression = TextureImporterCompression.CompressedHQ; changed = true; }
                if (imp.filterMode != FilterMode.Trilinear) { imp.filterMode = FilterMode.Trilinear; changed = true; }
                if (imp.anisoLevel != 8) { imp.anisoLevel = 8; changed = true; }
                if (imp.mipmapFilter != TextureImporterMipFilter.KaiserFilter) { imp.mipmapFilter = TextureImporterMipFilter.KaiserFilter; changed = true; }
                if (changed) imp.SaveAndReimport();
            }
        }

        /// <summary>"<stem>_mask" beside a material's "<stem>_baseColor": R metallic, G smoothness (the shader's _MaskMap).</summary>
        const string MaskSuffix = "_mask";

        static Texture2D MaskOf(Texture baseMap)
        {
            string p = baseMap != null ? AssetDatabase.GetAssetPath(baseMap) : null;
            return string.IsNullOrEmpty(p) || !p.Contains("_baseColor.") ? null
                : AssetDatabase.LoadAssetAtPath<Texture2D>(p.Replace("_baseColor.", MaskSuffix + "."));
        }

        const string SharedTexDir = "Assets/_Project/Art/Ships/Shared";

        struct Part
        {
            public MeshFilter filter;
            public MeshRenderer renderer;
            public Matrix4x4 toShip;
        }

        /// <summary>Off: the ship keeps its imported materials (before / after captures).</summary>
        public static bool Enabled = true;

        public static void Build(GameObject ship, ShipHull hull, string generatedFolder, string materialFolder)
        {
            if (!Enabled) return;
            var t0 = System.Diagnostics.Stopwatch.StartNew();
            var root = ship.transform;
            var parts = new List<Part>();
            foreach (var mr in ship.GetComponentsInChildren<MeshRenderer>(true))
            {
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null || !HasModelMaterial(mr)) continue;
                parts.Add(new Part { filter = mf, renderer = mr, toShip = root.worldToLocalMatrix * mf.transform.localToWorldMatrix });
            }
            if (parts.Count == 0) { Debug.LogWarning("[ShipSurface] no model renderers found"); return; }

            // ---------- the box around the hull, ship space
            var box = new Bounds();
            bool first = true;
            foreach (var p in parts)
            {
                var b = p.filter.sharedMesh.bounds;
                for (int c = 0; c < 8; c++)
                {
                    var corner = p.toShip.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents,
                        new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1)));
                    if (first) { box = new Bounds(corner, Vector3.zero); first = false; }
                    else box.Encapsulate(corner);
                }
            }
            Vector3 min = box.min - Vector3.one * 0.6f;
            Vector3 max = box.max + Vector3.one * 0.6f;
            min.y = Mathf.Max(min.y, hull.keelY - 0.6f);
            max.y = Mathf.Min(max.y, hull.deckY + AboveDeck);
            var dims = new Vector3Int(Mathf.CeilToInt((max.x - min.x) / Voxel), Mathf.CeilToInt((max.y - min.y) / Voxel),
                                      Mathf.CeilToInt((max.z - min.z) / Voxel));
            Vector3 size = (Vector3)dims * Voxel;

            // ---------- occluders: the whole model as one collider, far below the scene on its own layer
            var occluder = BuildOccluderMesh(parts);
            var bakeGo = new GameObject("~AOBake") { hideFlags = HideFlags.DontSave, layer = BakeLayer };
            bakeGo.transform.position = BakeOffset;
            var col = bakeGo.AddComponent<MeshCollider>();
            col.sharedMesh = occluder;
            Physics.SyncTransforms();
            byte[] ao;
            try { ao = BakeVolume(min + BakeOffset, dims); }
            finally
            {
                Object.DestroyImmediate(bakeGo);
                Object.DestroyImmediate(occluder);
            }

            var tex = new Texture3D(dims.x, dims.y, dims.z, TextureFormat.R8, false)
            {
                name = ship.name + "_AO",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            tex.SetPixelData(ao, 0);
            tex.Apply(false, false);
            EnsureFolder(generatedFolder);
            string aoPath = generatedFolder + "/SurfaceAO.asset";
            tex = GeneratedAssets.Save(tex, aoPath);   // GUID from the path: the materials' reference is the same everywhere

            // ---------- ship-space sample positions into TEXCOORD2 (meshes from the model are copied; generated ones changed)
            var done = new Dictionary<Mesh, Matrix4x4>();
            var copies = new List<Mesh>();
            var instancedGuns = InstancedGunRenderers(ship);
            foreach (var p in parts)
            {
                // Guns drawn instanced keep the model's one shared mesh: a copy per gun with its own TEXCOORD2 made each gun a
                // batch of its own (596 draws on a first rate, 2026-12-08). The shader takes their ship space from world space
                if (instancedGuns.Contains(p.renderer)) continue;
                var mesh = p.filter.sharedMesh;
                string assetPath = AssetDatabase.GetAssetPath(mesh);
                bool own = !string.IsNullOrEmpty(assetPath) && assetPath.EndsWith(".asset") && !done.ContainsKey(mesh);
                if (!own)
                {
                    if (done.TryGetValue(mesh, out var m) && m == p.toShip) continue;   // same mesh, same place: already done
                    mesh = Object.Instantiate(mesh);
                    mesh.name = p.filter.sharedMesh.name + "_Surface";
                    copies.Add(mesh);
                    p.filter.sharedMesh = mesh;
                }
                done[mesh] = p.toShip;
                WriteShipPositions(mesh, p.toShip);
                if (own) EditorUtility.SetDirty(mesh);
            }
            // one file per mesh, GUIDs from the path (GeneratedAssets): the scene's references are the same on every machine
            GeneratedAssets.SaveMeshes(copies, generatedFolder + "/Surface", generatedFolder + "/SurfaceMeshes.asset");

            // ---------- materials
            EnsureFolder(materialFolder);
            var shader = Shader.Find("SailingGame/ShipSurface");
            float offsetFrac = SampleOffset / RayLength;
            // What the bake gives just off an open flat surface: half the rays hit it, at offset / cos(angle)
            float flat = 1f - 0.5f * (1f - offsetFrac * (1f + Mathf.Log(1f / offsetFrac)));
            var made = new Dictionary<Material, Material>();
            int converted = 0;
            foreach (var p in parts)
            {
                var mats = p.renderer.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (mats[i] == null || !IsModelMaterial(mats[i])) continue;
                    if (!made.TryGetValue(mats[i], out var mat))
                    {
                        mat = MakeMaterial(mats[i], ship.name, shader, tex, min, size, flat, hull.waterlineY);
                        string path = $"{materialFolder}/{Sanitize(mats[i].name)}.mat";
                        AssetDatabase.DeleteAsset(path);
                        AssetDatabase.CreateAsset(mat, path);
                        made[mats[i]] = mat;
                    }
                    mats[i] = mat;
                    converted++;
                }
                p.renderer.sharedMaterials = mats;
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[ShipSurface] {ship.name}: AO {dims.x}x{dims.y}x{dims.z} cells of {Voxel} m, {parts.Count} parts, " +
                      $"{made.Count} materials ({converted} slots), {copies.Count} meshes copied, {t0.ElapsedMilliseconds / 1000f:0.0} s");
        }

        static bool IsModelMaterial(Material m) => m != null && m.shader != null &&
            (m.shader.name.Contains("glTF") || m.shader.name == "SailingGame/ShipSurface");

        static bool HasModelMaterial(MeshRenderer r)
        {
            foreach (var m in r.sharedMaterials) if (IsModelMaterial(m)) return true;
            return false;
        }

        static Mesh BuildOccluderMesh(List<Part> parts)
        {
            var combine = new List<CombineInstance>();
            foreach (var p in parts)
            {
                var mesh = p.filter.sharedMesh;
                for (int s = 0; s < mesh.subMeshCount; s++)
                    combine.Add(new CombineInstance { mesh = mesh, subMeshIndex = s, transform = p.toShip });
            }
            var all = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32, name = "AOOccluder" };
            all.CombineMeshes(combine.ToArray(), true, true, false);
            return all;
        }

        /// <summary>Openness of every cell (0 = enclosed, 255 = nothing within reach), x fastest, then y, then z.</summary>
        static byte[] BakeVolume(Vector3 worldMin, Vector3Int dims)
        {
            int cells = dims.x * dims.y * dims.z;
            var ao = new byte[cells];
            var dirs = new Vector3[RayCount];
            float golden = Mathf.PI * (3f - Mathf.Sqrt(5f));
            for (int i = 0; i < RayCount; i++)
            {
                float y = 1f - (i + 0.5f) * 2f / RayCount;
                float r = Mathf.Sqrt(1f - y * y);
                dirs[i] = new Vector3(Mathf.Cos(golden * i) * r, y, Mathf.Sin(golden * i) * r);
            }
            // A second set, turned, for every other cell (less banding)
            var turn = Quaternion.Euler(37f, 61f, 13f);
            var dirs2 = new Vector3[RayCount];
            for (int i = 0; i < RayCount; i++) dirs2[i] = turn * dirs[i];

            // Cells with nothing within reach are fully open: only the rest is ray traced
            var near = new List<int>(cells / 3);
            int mask = 1 << BakeLayer;
            for (int i = 0; i < cells; i++)
            {
                if (Physics.CheckSphere(CellCenter(worldMin, dims, i), RayLength, mask, QueryTriggerInteraction.Ignore)) near.Add(i);
                else ao[i] = 255;
            }

            var query = new QueryParameters(mask, false, QueryTriggerInteraction.Ignore, true);
            const int CellsPerBatch = 16384;
            var commands = new NativeArray<RaycastCommand>(CellsPerBatch * RayCount, Allocator.TempJob);
            var hits = new NativeArray<RaycastHit>(CellsPerBatch * RayCount, Allocator.TempJob);
            try
            {
                for (int start = 0; start < near.Count; start += CellsPerBatch)
                {
                    if (EditorUtility.DisplayCancelableProgressBar("Ship surface", "Baking ambient occlusion",
                            (float)start / near.Count))
                        break;
                    int n = Mathf.Min(CellsPerBatch, near.Count - start);
                    for (int c = 0; c < n; c++)
                    {
                        int cell = near[start + c];
                        Vector3 from = CellCenter(worldMin, dims, cell);
                        var set = (cell & 1) == 0 ? dirs : dirs2;
                        for (int k = 0; k < RayCount; k++)
                            commands[c * RayCount + k] = new RaycastCommand(from, set[k], query, RayLength);
                    }
                    var cmdSlice = commands.GetSubArray(0, n * RayCount);
                    var hitSlice = hits.GetSubArray(0, n * RayCount);
                    RaycastCommand.ScheduleBatch(cmdSlice, hitSlice, 256, 1).Complete();
                    for (int c = 0; c < n; c++)
                    {
                        float occl = 0f;
                        for (int k = 0; k < RayCount; k++)
                        {
                            var h = hitSlice[c * RayCount + k];
                            if (h.normal.sqrMagnitude > 0f) occl += 1f - h.distance / RayLength;
                        }
                        float vis = 1f - occl / RayCount;
                        ao[near[start + c]] = (byte)Mathf.Clamp(Mathf.RoundToInt(vis * 255f), 0, 255);
                    }
                }
            }
            finally
            {
                commands.Dispose();
                hits.Dispose();
                EditorUtility.ClearProgressBar();
            }
            return ao;
        }

        static Vector3 CellCenter(Vector3 min, Vector3Int dims, int i)
        {
            int x = i % dims.x, y = (i / dims.x) % dims.y, z = i / (dims.x * dims.y);
            return min + new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * Voxel;
        }

        /// <summary>The gun renderers CannonInstancer will draw (not their own lower LODs, which the LOD group draws).</summary>
        static HashSet<MeshRenderer> InstancedGunRenderers(GameObject ship)
        {
            var set = new HashSet<MeshRenderer>();
            var cannons = ship.GetComponent<SailingGame.Combat.ShipCannons>();
            if (cannons == null || !cannons.instancedGuns || cannons.cannons == null) return set;
            foreach (var c in cannons.cannons)
                if (c.gun != null)
                    foreach (var r in c.gun.GetComponentsInChildren<MeshRenderer>(true))
                        if (!r.name.Contains("_LOD")) set.Add(r);
            return set;
        }

        static void WriteShipPositions(Mesh mesh, Matrix4x4 toShip)
        {
            var v = mesh.vertices;
            var n = mesh.normals;
            var uv2 = new Vector3[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                Vector3 normal = i < n.Length ? toShip.MultiplyVector(n[i]).normalized : Vector3.zero;
                uv2[i] = toShip.MultiplyPoint3x4(v[i]) + normal * SampleOffset;
            }
            mesh.SetUVs(2, uv2);
            // Ship-space normals for the detail material's projection (TEXCOORD3)
            var nShip = new Vector3[v.Length];
            for (int i = 0; i < v.Length; i++) nShip[i] = i < n.Length ? toShip.MultiplyVector(n[i]).normalized : Vector3.up;
            mesh.SetUVs(3, nShip);
        }

        static Material MakeMaterial(Material src, string shipName, Shader shader, Texture3D ao, Vector3 min, Vector3 size, float flat, float waterlineY)
        {
            var spec = Specs[Specs.Length - 1];
            foreach (var s in Specs)
            {
                if (s.ship != null && s.ship != shipName) continue;
                bool hit = false;
                foreach (var name in s.names) hit |= src.name.Contains(name);
                if (hit) { spec = s; break; }
            }
            var m = new Material(shader) { name = src.name, enableInstancing = true };
            if (src.HasProperty("baseColorTexture"))
            {
                m.SetTexture("_BaseMap", src.GetTexture("baseColorTexture"));
                m.SetTextureScale("_BaseMap", src.GetTextureScale("baseColorTexture"));
                m.SetTextureOffset("_BaseMap", src.GetTextureOffset("baseColorTexture"));
            }
            if (src.HasProperty("baseColorFactor") && !(spec.ownColour && m.GetTexture("_BaseMap") != null))
                m.SetColor("_BaseColor", src.GetColor("baseColorFactor"));
            var normal = src.HasProperty("normalTexture") ? src.GetTexture("normalTexture") : null;
            if (normal != null)
            {
                m.SetTexture("_BumpMap", normal);
                m.SetFloat("_BumpScale", src.HasProperty("normalTexture_scale") ? src.GetFloat("normalTexture_scale") : 1f);
                m.SetFloat("_UseNormalMap", 1f);
                m.EnableKeyword("_NORMALMAP");
            }
            m.SetFloat("_Smoothness", spec.smoothness);
            m.SetFloat("_Metallic", spec.metallic);
            var mask = MaskOf(m.GetTexture("_BaseMap"));
            if (mask != null) { m.SetTexture("_MaskMap", mask); m.EnableKeyword("_SHIP_MASKMAP"); }
            m.SetFloat("_SmoothnessVariation", spec.smoothVar);
            m.SetFloat("_ColorVariation", spec.colorVar);
            m.SetFloat("_GrainStrength", spec.grain);
            m.SetFloat("_AODirt", spec.dirt);
            m.SetFloat("_Saturation", spec.saturation);
            m.SetFloat("_Brightness", spec.brightness);
            m.SetTexture("_AOVolume", ao);
            m.SetVector("_AOVolumeMin", min);
            m.SetVector("_AOVolumeInvSize", new Vector3(1f / size.x, 1f / size.y, 1f / size.z));
            m.SetFloat("_AOFlat", flat);
            m.SetFloat("_AOStrength", spec.aoStrength);
            m.SetFloat("_HullWet", spec.hull ? 1f : 0f);
            m.SetFloat("_WaterlineY", waterlineY);
            var detailArray = spec.detail >= 0 ? DetailArray() : null;
            m.SetTexture("_DetailArray", detailArray);
            m.SetFloat("_DetailSlice", detailArray != null ? spec.detail : -1f);
            m.SetFloat("_DetailScale", spec.detailScale);
            m.SetFloat("_DetailAlbedo", spec.detailAlbedo);
            m.SetFloat("_DetailRough", spec.detailRough);
            m.SetFloat("_DetailAO", spec.detailAO);
            m.SetFloat("_DetailBump", spec.detailBump);
            m.SetFloat("_SeamStrength", spec.seams);
            m.SetFloat("_PlankWidth", spec.plankWidth);
            m.SetFloat("_PlankLength", spec.plankLength);
            m.SetFloat("_HueVariation", spec.hue);
            m.SetFloat("_Wear", spec.wear);
            m.SetFloat("_Puddles", spec.puddles);
            m.SetFloat("_Algae", spec.algae);
            if (src.HasProperty("_Cull")) m.SetFloat("_Cull", src.GetFloat("_Cull"));
            return m;
        }

        /// <summary>The detail pack strip, imported as a Texture2DArray (one slice per material set), linear, tiling.</summary>
        internal static Texture2DArray DetailArray()
        {
            if (AssetImporter.GetAtPath(DetailPackPath) is TextureImporter imp)
            {
                var ts = new TextureImporterSettings();
                imp.ReadTextureSettings(ts);
                if (ts.textureShape != TextureImporterShape.Texture2DArray || ts.flipbookColumns != DetailSlices || ts.sRGBTexture)
                {
                    ts.textureType = TextureImporterType.Default;
                    ts.textureShape = TextureImporterShape.Texture2DArray;
                    ts.flipbookColumns = DetailSlices;
                    ts.flipbookRows = 1;
                    ts.sRGBTexture = false;
                    ts.alphaSource = TextureImporterAlphaSource.FromInput;
                    ts.mipmapEnabled = true;
                    ts.wrapMode = TextureWrapMode.Repeat;
                    ts.aniso = 8;
                    imp.SetTextureSettings(ts);
                    imp.maxTextureSize = 8192;
                    imp.textureCompression = TextureImporterCompression.CompressedHQ;
                    imp.SaveAndReimport();
                }
            }
            var array = AssetDatabase.LoadAssetAtPath<Texture2DArray>(DetailPackPath);
            if (array == null) Debug.LogWarning($"[ShipSurface] detail pack not found at {DetailPackPath}: no detail material");
            return array;
        }

        static string Sanitize(string s)
        {
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            return s;
        }

        static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            string parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
