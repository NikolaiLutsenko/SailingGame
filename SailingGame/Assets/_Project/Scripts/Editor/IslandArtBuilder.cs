using SailingGame.World;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// The islands' look for the scene builder (MECHANICS.md M19.6): imports the ComfyUI textures of
    /// Art/Islands/Textures (Tools/Textures/world_textures.json), makes the terrain layers and the URP Lit materials of
    /// the plants and rocks (instancing on, leaves alpha-tested and double-sided) and puts IslandFlora next to IslandMap.
    /// Missing textures are reported and that part falls back to plain colours.
    /// </summary>
    public static class IslandArtBuilder
    {
        const string Tex = "Assets/_Project/Art/Islands/Textures/";
        const string Out = "Assets/_Project/Art/Islands/Generated/";

        // name, tile size (m), smoothness, normal strength, brightness — order = IslandMap.layerAssets.
        // 2026-12-09 (the user: "the colours look like a negative" on a clear day): the land read darker than the sea
        // and blue under the haze. Normals 0.8–1.2 → 0.3–0.7 (the ground rippled in streaks like water), grass and
        // forest brighter (their textures average 49/83/14 and 23/55/24 — darker than real grass and canopy from the air)
        static readonly (string tex, float tile, float smooth, float normal, float bright)[] Layers =
        {
            ("Ground_Sand", 6f, 0.12f, 0.4f, 1f),
            // 2026-12-09 (later): grass 1.5 → 1, forest 1.45 → 1.1 — the boost made up for the terrain's broken
            // normals (IslandMap: drawInstanced); lit right, the grass read acid lime
            ("Ground_Grass", 7f, 0.06f, 0.35f, 1f),
            // 2026-12-09 (evening): the canopy-from-above texture (round crowns, 38 m a tile) gave way to a forest
            // floor — leaf litter, moss, ferns — 9 m a tile, leaves ≈ 20–30 cm
            ("Ground_Forest", 9f, 0.05f, 0.5f, 1.15f),
            ("Ground_Rock", 14f, 0.08f, 0.7f, 1f),
            ("Ground_Mud", 18f, 0.1f, 0.6f, 1f),       // 2026-12-09: seagrass / coral rubble patches on the sea floor (was mud, 10 m)
            ("Ground_Reef", 12f, 0.15f, 0.6f, 1f),
            ("Rock_Basalt", 12f, 0.1f, 0.7f, 1f),
            // 2026-12-09: lit right, the slopes read as desert; evening: its texture is Ground_Slope (TextureOf)
            ("Rock_Sandstone", 22f, 0.06f, 0.9f, 1f),
            ("Seabed_Pebbles", 5f, 0.15f, 0.8f, 1f),     // 2026-12-09: the shallows' pebbles and cobbles
            ("Seabed_Rock", 12f, 0.1f, 0.8f, 1f),        // 2026-12-09: rock under water, grown over with algae
        };

        /// <summary>The texture of a terrain layer. The sandstone slopes no longer take the rock texture: its straight
        /// parallel cracks repeated over whole hillsides (2026-12-09, the user: "mathematically straight lines");
        /// the rock meshes keep it — the user likes those brown rocks.</summary>
        static string TextureOf(string layer) => layer == "Rock_Sandstone" ? "Ground_Slope" : layer;

        /// <summary>
        /// Menu / batch: the islands' textures, layers and materials made again in the game scene, without rebuilding
        /// the whole scene (Unity.exe -batchmode -quit -executeMethod SailingGame.EditorTools.IslandArtBuilder.RefreshGameScene).
        /// </summary>
        [MenuItem("SailingGame/Refresh Island Art")]
        public static void RefreshGameScene()
        {
            var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(GraphicsTestSceneBuilder.GameScenePath);
            var map = Object.FindFirstObjectByType<IslandMap>();
            if (map == null) { Debug.LogError("[Islands] no IslandMap in " + GraphicsTestSceneBuilder.GameScenePath); return; }
            Setup(map.gameObject, map, map.terrainMaterial);
            EditorUtility.SetDirty(map);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
            Debug.Log($"[Islands] art refreshed: {map.layerAssets.Length} terrain layers");
        }

        public static void Setup(GameObject islands, IslandMap map, Material terrainMaterial)
        {
            if (!AssetDatabase.IsValidFolder("Assets/_Project/Art/Islands")) AssetDatabase.CreateFolder("Assets/_Project/Art", "Islands");
            if (!AssetDatabase.IsValidFolder(Out.TrimEnd('/'))) AssetDatabase.CreateFolder("Assets/_Project/Art/Islands", "Generated");

            // --- terrain layers ---
            var layers = new TerrainLayer[Layers.Length];
            bool all = true;
            for (int i = 0; i < Layers.Length; i++)
            {
                var (name, tile, smooth, normal, bright) = Layers[i];
                string tex = TextureOf(name);
                var baseColor = Colour(tex);
                if (baseColor == null) { all = false; continue; }
                string path = Out + name + ".terrainlayer";
                var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(path);
                if (layer == null) { layer = new TerrainLayer(); AssetDatabase.CreateAsset(layer, path); }
                layer.diffuseTexture = baseColor;
                layer.normalMapTexture = Normal(tex);
                layer.normalScale = normal;
                layer.tileSize = new Vector2(tile, tile);
                layer.smoothness = smooth;
                layer.diffuseRemapMin = Vector4.zero;
                layer.diffuseRemapMax = new Vector4(bright, bright, bright, 1f);   // the terrain shader multiplies the colour by it
                // The sand darker and warmer: its texture averages sRGB 205/191/162 (linear 0.61) — in the noon sun
                // brighter than white, and the tone mapper greyed it: the beach read as a grey haze (2026-12-09, the
                // user: "the sand is grey, not sandy"). × (0.75, 0.69, 0.6) → linear ≈ 0.45/0.36/0.22, a warm sand
                if (name == "Ground_Sand") layer.diffuseRemapMax = new Vector4(0.75f, 0.69f, 0.6f, 1f);
                // the slopes' gravel warmer and darker than the beach, or the hills read as white dunes (2026-12-09)
                if (name == "Rock_Sandstone") layer.diffuseRemapMax = new Vector4(0.82f, 0.66f, 0.52f, 1f);
                // Constant smoothness (our textures have no alpha; URP multiplies the alpha by it anyway)
                layer.smoothnessSource = TerrainLayerSmoothnessSource.Constant;
                layer.metallic = 0f;
                EditorUtility.SetDirty(layer);
                layers[i] = layer;
            }
            map.layerAssets = all ? layers : new TerrainLayer[0];
            if (!all) Debug.LogWarning("[Islands] some terrain textures are missing in " + Tex + " — run Tools/Textures/generate_comfy.py Tools/Textures/world_textures.json; plain colours meanwhile");
            if (terrainMaterial != null && all) terrainMaterial.EnableKeyword("_NORMALMAP");

            // --- plants and rocks ---
            var flora = islands.GetComponent<IslandFlora>();
            if (flora == null) flora = islands.AddComponent<IslandFlora>();   // (no ??: Unity's fake null)
            flora.barkPalm = Lit("Flora_BarkPalm", "Bark_Palm", false, 0.1f);
            // leaves smoothness 0.15–0.25 → 0 (2026-12-09, evening, the user: "the crowns still shine"): with the
            // reflections off URP still adds the sky colour × (smoothness + 0.04) at grazing angles — a blue sheen
            flora.leafPalm = Lit("Flora_LeafPalm", "Leaf_Palm", true, 0f, 0.85f);
            flora.barkTree = Lit("Flora_BarkTree", "Bark_Tree", false, 0.08f);
            flora.leafTree = Lit("Flora_LeafTree", "Leaf_Broadleaf", true, 0f, 0.75f);
            flora.leafBush = Lit("Flora_LeafBush", "Leaf_Bush", true, 0f, 0.8f);
            flora.rock = new[]
            {
                Lit("Rock_Limestone", "Ground_Rock", false, 0.1f, 0.7f),   // 2026-12-09: pale boulders stood out like eggs
                Lit("Rock_Basalt", "Rock_Basalt", false, 0.12f),
                Lit("Rock_Sandstone", "Rock_Sandstone", false, 0.08f, 0.8f),   // 2026-12-09: bright orange blots on the slopes
            };
            AssetDatabase.SaveAssets();
        }

        /// <summary>A URP Lit material for instanced drawing; leaves: alpha clip, both faces.</summary>
        static Material Lit(string name, string tex, bool leaves, float smoothness, float brightness = 1f)
        {
            var baseColor = leaves ? Leaf(tex) : Colour(tex);
            if (baseColor == null) Debug.LogWarning($"[Islands] texture {tex} missing: {name} is plain");
            string path = Out + name + ".mat";
            AssetDatabase.DeleteAsset(path);   // always fresh: picks up the shader's current defaults
            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name, enableInstancing = true };
            // leaves darker: from afar the light leaf cards read as pale dots over the dark canopy texture (2026-12-09)
            mat.SetColor("_BaseColor", new Color(brightness, brightness, brightness, 1f));
            if (baseColor != null) mat.SetTexture("_BaseMap", baseColor);
            var normal = Normal(tex);
            if (normal != null)
            {
                mat.SetTexture("_BumpMap", normal);
                mat.SetFloat("_BumpScale", leaves ? 0.6f : 1f);
                mat.EnableKeyword("_NORMALMAP");
            }
            mat.SetFloat("_Smoothness", smoothness);
            mat.SetFloat("_Metallic", 0f);
            if (leaves)
            {
                mat.SetFloat("_AlphaClip", 1f);
                mat.SetFloat("_Cutoff", 0.45f);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.SetOverrideTag("RenderType", "TransparentCutout");
                mat.renderQueue = (int)RenderQueue.AlphaTest;
                mat.SetFloat("_Cull", (float)CullMode.Off);
                mat.doubleSidedGI = true;
                // URP Lit does not turn the normal round on a card's back face: there N·V is 0, the Fresnel term is
                // full, and every back face mirrored the blue sky — the trees read pale mint, brighter than the land
                // (2026-12-09, the user: "the trees look overexposed"). Leaves are matte: no sky mirror, no sun glint
                mat.SetFloat("_EnvironmentReflections", 0f);
                mat.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
                mat.SetFloat("_SpecularHighlights", 0f);
                mat.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            }
            AssetDatabase.CreateAsset(mat, path);
            return mat;
        }

        static Texture2D Colour(string name) => Import(Tex + name + "_baseColor.png", false, false);
        static Texture2D Leaf(string name) => Import(Tex + name + "_baseColor.png", false, true);
        static Texture2D Normal(string name) => Import(Tex + name + "_normal.png", true, false);

        static Texture2D Import(string path, bool normal, bool cutout)
        {
            var imp = AssetImporter.GetAtPath(path) as TextureImporter;
            if (imp == null) return null;
            bool dirty = false;
            void Set<T>(T now, T want, System.Action<T> apply)
            {
                if (Equals(now, want)) return;
                apply(want);
                dirty = true;
            }
            Set(imp.textureType, normal ? TextureImporterType.NormalMap : TextureImporterType.Default, v => imp.textureType = v);
            Set(imp.mipmapEnabled, true, v => imp.mipmapEnabled = v);
            Set(imp.anisoLevel, 8, v => imp.anisoLevel = v);
            Set(imp.filterMode, FilterMode.Trilinear, v => imp.filterMode = v);
            Set(imp.maxTextureSize, 2048, v => imp.maxTextureSize = v);
            Set(imp.textureCompression, TextureImporterCompression.CompressedHQ, v => imp.textureCompression = v);
            Set(imp.wrapMode, cutout ? TextureWrapMode.Clamp : TextureWrapMode.Repeat, v => imp.wrapMode = v);
            if (!normal)
            {
                Set(imp.alphaSource, cutout ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None, v => imp.alphaSource = v);
                Set(imp.alphaIsTransparency, cutout, v => imp.alphaIsTransparency = v);
                // leaves keep their coverage in the small mips (else crowns thin out to nothing far away)
                Set(imp.mipMapsPreserveCoverage, cutout, v => imp.mipMapsPreserveCoverage = v);
                if (cutout) Set(imp.alphaTestReferenceValue, 0.45f, v => imp.alphaTestReferenceValue = v);
            }
            if (dirty) imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }
    }
}
