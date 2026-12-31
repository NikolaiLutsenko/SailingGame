using System.IO;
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
            // 2026-12-09 (night): kinds of beach (PLAN_TerrainAAA.md 6). Shingle and beachrock are no longer laid on the
            // beaches (CLAUDE.md: no stone textures in the sand; MECHANICS.md M19.11): the slots stay, unweighted
            ("Sand_Black", 7f, 0.15f, 0.7f, 1f),          // basalt islands (v11: tile 6 → 7, normal 0.4 → 0.7 — the pebbles)
            ("Sand_Golden", 6f, 0.12f, 0.4f, 1f),         // sandstone islands
            ("Beach_Shingle", 5f, 0.2f, 0.8f, 1f),        // exposed headlands
            ("Sand_Wet", 7f, 0.35f, 0.3f, 1f),            // the band at the waterline
            ("Beachrock", 10f, 0.15f, 0.7f, 1f),          // slabs at the waterline
            // 2026-12-09 (v11, the user: "more kinds of grass — the dark undergrowth everywhere is too dark"): a light
            // forest floor (grass, small plants, dry leaves) in patches inside the forest and the grass — IslandMap.GroundPatches
            ("Ground_Litter", 8f, 0.06f, 0.45f, 1f),
        };

        /// <summary>The texture of a terrain layer. The sandstone slopes no longer take the rock texture: its straight
        /// parallel cracks repeated over whole hillsides (2026-12-09, the user: "mathematically straight lines");
        /// the rock meshes keep it — the user likes those brown rocks.</summary>
        static string TextureOf(string layer) => layer == "Rock_Sandstone" ? "Ground_Slope" : layer;

        /// <summary>The arrays: the 16 layers; the grass's other textures (IslandMap.LayerAlts) in the slices of the layers laid nowhere.</summary>
        static int SliceCount => Layers.Length;
        static string SliceTexture(int s)
        {
            int i = System.Array.IndexOf(IslandMap.AltSlices, s);
            return i >= 0 && i < IslandMap.LayerAlts.Length ? IslandMap.LayerAlts[i].tex : TextureOf(Layers[s].tex);
        }

        /// <summary>
        /// Menu / batch: the islands' textures, layers and materials made again in the game scene, without rebuilding
        /// the whole scene (Unity.exe -batchmode -quit -executeMethod SailingGame.EditorTools.IslandArtBuilder.RefreshGameScene).
        /// </summary>
        [MenuItem("SailingGame/Refresh Island Art")]
        public static void RefreshGameScene()
        {
            GraphicsTestSceneBuilder.EnsureWorldScene(force: true);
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
                if (name == "Ground_Sand") layer.diffuseRemapMax = new Vector4(0.87f, 0.95f, 1.2f, 1f);   // 2026-12-09 (late night): the new even sand texture averages 192/165/117 — × this keeps the beach the colour it was
                // the slopes' gravel warmer and darker than the beach, or the hills read as white dunes (2026-12-09)
                if (name == "Rock_Sandstone") layer.diffuseRemapMax = new Vector4(0.82f, 0.66f, 0.52f, 1f);
                // the beaches (2026-12-09, night), measured against the white sand's linear ≈ 0.42/0.29/0.13:
                // golden a little warmer, the wet band darker, black sand (texture linear 0.015) up to ≈ 0.045 —
                // real black sand is dark grey, not a hole
                if (name == "Sand_Golden") layer.diffuseRemapMax = new Vector4(0.75f, 0.68f, 0.55f, 1f);
                if (name == "Sand_Wet") layer.diffuseRemapMax = new Vector4(0.5f, 0.48f, 0.45f, 1f);
                // v11 (the user: the black beach read as one flat dark band): the new texture with pebbles averages
                // sRGB 54/61/68 (was 30/31/35, ×3) — × (1.5, 1.4, 1.28): dark grey, a touch warm, ≈ linear 0.07
                if (name == "Sand_Black") layer.diffuseRemapMax = new Vector4(1.5f, 1.4f, 1.28f, 1f);
                // the light forest floor is lime like the grass texture (63/88/20): the same kind of correction, a little lighter
                if (name == "Ground_Litter") layer.diffuseRemapMax = new Vector4(1.15f, 0.95f, 2f, 1f);
                // the grass texture is lime (sRGB 48/82/13, hue 89°, saturation 0.83); real grass is a duller
                // yellow-green (references ≈ 71/94/55, saturation ≈ 0.5): more red and blue → ≈ 58/76/31 (2026-12-09, §8)
                if (name == "Ground_Grass") layer.diffuseRemapMax = new Vector4(1.2f, 0.93f, 2.4f, 1f);
                // Constant smoothness (our textures have no alpha; URP multiplies the alpha by it anyway)
                layer.smoothnessSource = TerrainLayerSmoothnessSource.Constant;
                layer.metallic = 0f;
                EditorUtility.SetDirty(layer);
                layers[i] = layer;
            }
            map.layerAssets = all ? layers : new TerrainLayer[0];
            if (!all) Debug.LogWarning("[Islands] some terrain textures are missing in " + Tex + " — run Tools/Textures/generate_comfy.py Tools/Textures/world_textures.json; plain colours meanwhile");
            if (terrainMaterial != null && all) terrainMaterial.EnableKeyword("_NORMALMAP");
            // our own one-pass terrain shader (PLAN_TerrainAAA.md step 1): its texture arrays and material
            map.customTerrainMaterial = all ? EnsureTerrainArrays(false) : null;
            map.heightBlendDepth = 0.3f;                  // MECHANICS.md M19.6 "Own terrain shader"
            map.borderWarp = new Vector2(16f, 5f);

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
            // #355: all their plants wear the scanned trees' pictures (IslandFlora.ScannedTrees): only the settings are
            // taken from these three, a picture left in would be loaded into the video memory for nothing
            foreach (var m in new[] { flora.barkTree, flora.leafTree, flora.leafBush })
            {
                m.SetTexture("_BaseMap", null);
                m.SetTexture("_BumpMap", null);
                EditorUtility.SetDirty(m);
            }
            flora.rock = new[]
            {
                Lit("Rock_Limestone", "Ground_Rock", false, 0.1f, 0.8f),   // 2026-12-09: 0.7 → 0.8, the cliff masses cover the walls and must match the terrain beside them
                Lit("Rock_Basalt", "Rock_Basalt", false, 0.12f),
                Lit("Rock_Sandstone", "Rock_Sandstone", false, 0.08f, 0.8f),   // 2026-12-09: bright orange blots on the slopes
            };
            // M19.21 (2026-12-10, the user: "the rocks should not all be the same"): every other rock shape takes the
            // rock's second texture; brightness close to the first
            flora.rockAlt = new[]
            {
                Lit("Rock_Limestone2", "Rock_Limestone2", false, 0.1f, 1f),
                Lit("Rock_Basalt2", "Rock_Basalt2", false, 0.12f, 0.92f),
                Lit("Rock_Sandstone2", "Ground_Slope2", false, 0.08f, 0.76f),
            };
            // M19.23: a third look (no third sandstone: its tries came out as cobbled walls)
            flora.rockAlt2 = new[]
            {
                Lit("Rock_Limestone3", "Rock_Limestone3", false, 0.1f, 0.7f),
                Lit("Rock_Basalt3", "Rock_Basalt3", false, 0.12f, 1f),
                null,
            };
            AssetDatabase.SaveAssets();
        }

        // ------------------------------------------------------------------ own terrain shader (PLAN_TerrainAAA.md step 1)

        const string ArraysDir = Out + "TerrainArrays/";   // gitignored: made from the PNGs (~110 MB)
        const string AlbedoArrayPath = ArraysDir + "TerrainAlbedo.asset";
        const string NormalArrayPath = ArraysDir + "TerrainNormal.asset";
        public const string CustomTerrainMaterialPath = "Assets/_Project/Materials/IslandTerrainCustom.mat";
        const int ArraySize = 2048;

        /// <summary>
        /// The texture arrays of the one-pass terrain shader (SailingGame/IslandTerrain) and its material. Albedo: BC7,
        /// sRGB, the layer's height in A (from the albedo's brightness — light stones stand out, dark gaps sink; our
        /// textures have no height map yet); normal: BC5, XY. Slices in IslandMap.layerAssets order. Made again only if
        /// missing or older than a source PNG, unless <paramref name="force"/>. Returns the material (null if failed).
        /// Also called before every build (PerfBuild), since the arrays are not in git.
        /// </summary>
        const string SliceMeansPath = "Assets/_Project/Shaders/Resources/IslandSliceMeans.txt";

        /// <summary>2026-12-10 (PLAN_Perf, M19.24): the mean colour (linear) of each of the 16 layers' textures, for the
        /// beds of another rock: their tint was worked out per pixel from two reads of the arrays' last mip; now the
        /// game reads these numbers once (IslandMap.ForeignTints). Remade when a texture is newer than the file.</summary>
        public static void EnsureSliceMeans()
        {
            string full = Path.GetFullPath(SliceMeansPath);
            var stamp = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : System.DateTime.MinValue;
            bool stale = !File.Exists(full);
            for (int s = 0; s < Layers.Length && !stale; s++)
            {
                string png = Path.GetFullPath(Tex + SliceTexture(s) + "_baseColor.png");
                if (File.Exists(png) && File.GetLastWriteTimeUtc(png) > stamp) stale = true;
            }
            if (!stale) return;
            var sb = new System.Text.StringBuilder("# mean linear colour of each terrain layer's texture (IslandArtBuilder.EnsureSliceMeans)\n");
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            for (int s = 0; s < Layers.Length; s++)
            {
                string png = Path.GetFullPath(Tex + SliceTexture(s) + "_baseColor.png");
                Vector3 mean = new Vector3(0.3f, 0.3f, 0.3f);
                if (File.Exists(png))
                {
                    var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, false);
                    t.LoadImage(File.ReadAllBytes(png));
                    var px = t.GetPixels32();
                    double r = 0, g = 0, bl = 0;
                    for (int i = 0; i < px.Length; i += 7)   // every 7th pixel: plenty for a mean
                    {
                        r += Mathf.GammaToLinearSpace(px[i].r / 255f);
                        g += Mathf.GammaToLinearSpace(px[i].g / 255f);
                        bl += Mathf.GammaToLinearSpace(px[i].b / 255f);
                    }
                    int n = (px.Length + 6) / 7;
                    mean = new Vector3((float)(r / n), (float)(g / n), (float)(bl / n));
                    Object.DestroyImmediate(t);
                }
                sb.AppendLine(string.Format(ci, "{0:F4} {1:F4} {2:F4}", mean.x, mean.y, mean.z));
            }
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, sb.ToString());
            AssetDatabase.ImportAsset(SliceMeansPath);
            Debug.Log("[Islands] layer mean colours written: " + SliceMeansPath);
        }

        public static Material EnsureTerrainArrays(bool force)
        {
            var shader = Shader.Find("SailingGame/IslandTerrain");
            if (shader == null) { Debug.LogError("[Islands] shader SailingGame/IslandTerrain not found"); return null; }
            var albedo = AssetDatabase.LoadAssetAtPath<Texture2DArray>(AlbedoArrayPath);
            var normal = AssetDatabase.LoadAssetAtPath<Texture2DArray>(NormalArrayPath);
            bool stale = force || albedo == null || normal == null || albedo.depth != SliceCount || normal.depth != SliceCount;
            // #29: arrays made before their ids were fixed (CreateAsset gave each machine its own GUID, so the committed
            // material changed on every machine's build): made once again with the id from the path
            if (!stale && (AssetDatabase.AssetPathToGUID(AlbedoArrayPath) != GeneratedAssets.GuidFor(AlbedoArrayPath) ||
                           AssetDatabase.AssetPathToGUID(NormalArrayPath) != GeneratedAssets.GuidFor(NormalArrayPath)))
            {
                Debug.Log("[Islands] terrain texture arrays have a machine's own GUID: made again with the shared one");
                stale = true;
            }
            if (!stale)
            {
                var made = System.IO.File.GetLastWriteTimeUtc(AlbedoArrayPath);
                for (int s = 0; s < SliceCount; s++)
                {
                    string t = SliceTexture(s);
                    if (System.IO.File.GetLastWriteTimeUtc(Tex + t + "_baseColor.png") > made ||
                        System.IO.File.GetLastWriteTimeUtc(Tex + t + "_normal.png") > made ||
                        (System.IO.File.Exists(Tex + t + "_height.png") && System.IO.File.GetLastWriteTimeUtc(Tex + t + "_height.png") > made)) { stale = true; break; }
                }
            }
            if (stale)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                if (!AssetDatabase.IsValidFolder(ArraysDir.TrimEnd('/'))) AssetDatabase.CreateFolder(Out.TrimEnd('/'), "TerrainArrays");
                albedo = BuildArray(false);
                normal = BuildArray(true);
                if (albedo == null || normal == null) return null;
                AssetDatabase.DeleteAsset(AlbedoArrayPath);
                AssetDatabase.DeleteAsset(NormalArrayPath);
                // the same GUID on every machine (from the path): IslandTerrainCustom.mat, in git, points at them (#29)
                var saved = GeneratedAssets.SaveEach(new[] { albedo, normal }, new[] { AlbedoArrayPath, NormalArrayPath });
                albedo = saved[0];
                normal = saved[1];
                Debug.Log($"[Islands] terrain texture arrays made: {Layers.Length} layers + {IslandMap.LayerAlts.Length} rock variants in {sw.Elapsed.TotalSeconds:F1} s");
            }
            var mat = AssetDatabase.LoadAssetAtPath<Material>(CustomTerrainMaterialPath);
            if (mat == null)
            {
                mat = new Material(shader) { name = "IslandTerrainCustom" };
                AssetDatabase.CreateAsset(mat, CustomTerrainMaterialPath);
            }
            if (mat.shader != shader) mat.shader = shader;
            // M19.19: the terrain is drawn instanced; without this the build strips the shader's instancing variants
            // and the land is not drawn at all
            if (!mat.enableInstancing) { mat.enableInstancing = true; EditorUtility.SetDirty(mat); }
            if (mat.GetTexture("_AlbedoArr") != albedo || mat.GetTexture("_NormalArr") != normal)
            {
                mat.SetTexture("_AlbedoArr", albedo);
                mat.SetTexture("_NormalArr", normal);
                EditorUtility.SetDirty(mat);
            }
            AssetDatabase.SaveAssets();
            return mat;
        }

        static Texture2DArray BuildArray(bool normals)
        {
            var fmt = normals ? TextureFormat.BC5 : TextureFormat.BC7;
            var arr = new Texture2DArray(ArraySize, ArraySize, SliceCount, fmt, true, normals)
            {
                name = normals ? "TerrainNormal" : "TerrainAlbedo",
                wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8,
            };
            for (int s = 0; s < SliceCount; s++)
            {
                string path = Tex + SliceTexture(s) + (normals ? "_normal.png" : "_baseColor.png");
                if (!System.IO.File.Exists(path)) { Debug.LogError("[Islands] missing " + path); return null; }
                var src = new Texture2D(2, 2, TextureFormat.RGBA32, false, normals);
                src.LoadImage(System.IO.File.ReadAllBytes(path));
                var px = Resized(src, ArraySize, normals);
                Object.DestroyImmediate(src);
                if (normals) for (int k = 0; k < px.Length; k++) { px[k].b = 0; px[k].a = 255; }   // BC5 keeps R, G
                else if (!LoadHeight(Tex + SliceTexture(s) + "_height.png", px, ArraySize)) AddHeight(px, ArraySize);
                var tex = new Texture2D(ArraySize, ArraySize, TextureFormat.RGBA32, true, normals);
                tex.SetPixels32(px);
                tex.Apply(true, false);
                EditorUtility.CompressTexture(tex, fmt, TextureCompressionQuality.Normal);
                for (int m = 0; m < tex.mipmapCount; m++) arr.SetPixelData(tex.GetPixelData<byte>(m), m, s);
                Object.DestroyImmediate(tex);
            }
            arr.Apply(false, true);
            return arr;
        }

        /// <summary>The PNG's pixels at size × size (our PNGs are 2048² already; others are scaled on the GPU).</summary>
        static Color32[] Resized(Texture2D src, int size, bool linear)
        {
            if (src.width == size && src.height == size) return src.GetPixels32();
            var rt = RenderTexture.GetTemporary(size, size, 0, RenderTextureFormat.ARGB32,
                                                linear ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.sRGB);
            Graphics.Blit(src, rt);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false, linear);
            t.ReadPixels(new Rect(0, 0, size, size), 0, 0);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            var px = t.GetPixels32();
            Object.DestroyImmediate(t);
            return px;
        }

        /// <summary>
        /// A height for the height blend in A: the brightness minus its blur over ~40 px (≈ 12 cm on a 6 m tile — the
        /// size of a stone or a clump), so only the small relief counts, not light and dark patches; spread to 0…1 at
        /// ±2.5 standard deviations. Tileable: the blur wraps round.
        /// </summary>
        static void AddHeight(Color32[] px, int n)
        {
            var lum = new float[n * n];
            for (int k = 0; k < lum.Length; k++) lum[k] = 0.3f * px[k].r + 0.59f * px[k].g + 0.11f * px[k].b;
            var blur = (float[])lum.Clone();
            var tmp = new float[lum.Length];
            for (int pass = 0; pass < 3; pass++) { WrapBlur(blur, tmp, n, 20, true); WrapBlur(tmp, blur, n, 20, false); }
            double s2 = 0;
            for (int k = 0; k < lum.Length; k++) { lum[k] -= blur[k]; s2 += lum[k] * lum[k]; }
            float sd = Mathf.Max(1f, (float)System.Math.Sqrt(s2 / lum.Length));
            for (int k = 0; k < lum.Length; k++)
                px[k].a = (byte)Mathf.Clamp(Mathf.RoundToInt(127.5f + lum[k] / (2.5f * sd) * 127.5f), 0, 255);
        }

        /// <summary>
        /// M19.24 (PLAN_TerrainAAA 9.1): the layer's real height (Tools/Textures/height_comfy.py: Depth Anything V2 on
        /// the texture, high-passed, tileable) into A, if the PNG is there. False: none — the brightness is used.
        /// </summary>
        static bool LoadHeight(string path, Color32[] px, int n)
        {
            if (!System.IO.File.Exists(path)) return false;
            var src = new Texture2D(2, 2, TextureFormat.R16, false, true);
            if (!src.LoadImage(System.IO.File.ReadAllBytes(path))) { Object.DestroyImmediate(src); return false; }
            var h = Resized(src, n, true);
            Object.DestroyImmediate(src);
            for (int k = 0; k < px.Length; k++) px[k].a = h[k].r;
            return true;
        }

        /// <summary>
        /// M19.24 (PLAN_TerrainAAA 10.2, 9.5): leaf materials of the new trees and the grass tufts, as material assets
        /// in Shaders/Resources (IslandFlora loads them by name; a Resources asset keeps its instanced variants in the
        /// build). Made again if missing or older than the texture. Called before every build (PerfBuild).
        /// </summary>
        public static void EnsureFloraExtras()
        {
            const string dir = "Assets/_Project/Shaders/Resources/";
            (string mat, string tex, float bright)[] list =
            {
                ("FloraLeafFan", "Leaf_FanPalm", 0.85f), ("FloraLeafPandanus", "Leaf_Pandanus", 0.85f),
                ("FloraGrassTuft", "Leaf_GrassTuft", 0.8f),
            };
            foreach (var (name, tex, bright) in list)
            {
                string png = Tex + tex + "_baseColor.png", path = dir + name + ".mat";
                if (!System.IO.File.Exists(png)) { Debug.LogWarning("[Islands] missing " + png); continue; }
                if (System.IO.File.Exists(path) && System.IO.File.GetLastWriteTimeUtc(path) > System.IO.File.GetLastWriteTimeUtc(png)) continue;
                // #29: the material in git is set again in place, never deleted and made anew (a new GUID in its .meta
                // and a changed file on every machine: after a clone the files' dates can't tell which is newer, so
                // this runs then whether the texture changed or not). Same settings — the same file, nothing in git
                // Only what SetupLit sets is set: the rest (what the editor's URP inspector added — _MainTex, _Color,
                // _AlphaToMask, the motion-vector pass) stays as saved
                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null) { AssetDatabase.CreateAsset(NewLit(name, tex, true, 0f, bright), path); continue; }
                var lit = Shader.Find("Universal Render Pipeline/Lit");
                if (mat.shader != lit) mat.shader = lit;
                if (!mat.enableInstancing) mat.enableInstancing = true;
                SetupLit(mat, name, tex, true, 0f, bright);
                EditorUtility.SetDirty(mat);
            }
            AssetDatabase.SaveAssets();
        }

        /// <summary>The far islands' woods (World/FarWoods): the photographs kept as PNGs packed into three arrays in Resources —
        /// colour × cover, shape (normal x, z, height, shade) and the plants' places in the queue. Made again if missing or older than a PNG. Called before every build.</summary>
        public static void EnsureFarWoods()
        {
            const int size = FarWoods.Size;
            foreach (string what in new[] { "Color", "Shape", "Queue" })
            {
                bool shape = what != "Color";   // numbers, not a colour
                var format = what == "Queue" ? TextureFormat.BC4 : TextureFormat.BC7;
                string path = "Assets/_Project/Shaders/Resources/FarWoods" + what + ".asset";
                var png = System.Array.ConvertAll(FarWoods.Names, s => Tex + "FarWoods_" + s + (what == "Color" ? "_baseColor.png" : what == "Shape" ? "_shape.png" : "_queue.png"));
                if (System.Array.Exists(png, f => !System.IO.File.Exists(f))) { Debug.LogWarning("[Islands] no FarWoods PNGs: run the game with -bakeFarWoods"); return; }
                if (System.IO.File.Exists(path) && System.Array.TrueForAll(png, f => System.IO.File.GetLastWriteTimeUtc(f) < System.IO.File.GetLastWriteTimeUtc(path))) continue;
                var arr = new Texture2DArray(size, size, png.Length, format, true, shape) { name = "FarWoods" + what, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
                for (int s = 0; s < png.Length; s++)
                {
                    var tex = new Texture2D(size, size, TextureFormat.RGBA32, true, shape);
                    var src = new Texture2D(2, 2, TextureFormat.RGBA32, false, shape);
                    src.LoadImage(System.IO.File.ReadAllBytes(png[s]));
                    tex.SetPixels32(src.GetPixels32());
                    tex.Apply(true, false);
                    EditorUtility.CompressTexture(tex, format, TextureCompressionQuality.Normal);
                    for (int m = 0; m < tex.mipmapCount; m++) arr.SetPixelData(tex.GetPixelData<byte>(m), m, s);
                    Object.DestroyImmediate(tex);
                    Object.DestroyImmediate(src);
                }
                arr.Apply(false, true);
                AssetDatabase.DeleteAsset(path);
                GeneratedAssets.Save(arr, path);
                Debug.Log("[Islands] made " + path);
            }
        }

        static void WrapBlur(float[] src, float[] dst, int n, int r, bool alongX)
        {
            float inv = 1f / (2 * r + 1);
            for (int line = 0; line < n; line++)
            {
                float acc = 0f;
                for (int k = -r; k <= r; k++) acc += src[Idx(line, (k + n) % n)];
                for (int p = 0; p < n; p++)
                {
                    dst[Idx(line, p)] = acc * inv;
                    acc += src[Idx(line, (p + r + 1) % n)] - src[Idx(line, (p - r + n) % n)];
                }
            }
            int Idx(int line, int p) => alongX ? line * n + p : p * n + line;
        }

        /// <summary>A URP Lit material for instanced drawing; leaves: alpha clip, both faces.</summary>
        static Material Lit(string name, string tex, bool leaves, float smoothness, float brightness = 1f)
        {
            var mat = NewLit(name, tex, leaves, smoothness, brightness);
            string path = Out + name + ".mat";
            var existing = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(mat, path);
                return mat;
            }
            EditorUtility.CopySerialized(mat, existing);
            EditorUtility.SetDirty(existing);
            Object.DestroyImmediate(mat);
            return existing;
        }

        /// <summary>The same material, in memory only (not saved).</summary>
        static Material NewLit(string name, string tex, bool leaves, float smoothness, float brightness = 1f)
        {
            var mat = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = name, enableInstancing = true };
            SetupLit(mat, name, tex, leaves, smoothness, brightness);
            return mat;
        }

        /// <summary>The settings of a URP Lit material made by NewLit, set on a material (the same values: no change).</summary>
        static void SetupLit(Material mat, string name, string tex, bool leaves, float smoothness, float brightness)
        {
            var baseColor = leaves ? Leaf(tex) : Colour(tex);
            if (baseColor == null) Debug.LogWarning($"[Islands] texture {tex} missing: {name} is plain");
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
