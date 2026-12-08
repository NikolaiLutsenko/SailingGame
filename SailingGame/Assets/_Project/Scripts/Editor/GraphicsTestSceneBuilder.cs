using System.IO;
using SailingGame.CameraControl;
using SailingGame.Combat;
using System.Collections.Generic;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.Wind;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Menu: SailingGame → Create Graphics Test Scene.
    /// Builds the Stage 0 test scene from scratch: HDRI sky, sun matched to the HDRI, fog,
    /// post-processing, ocean, ship, camera. Also tunes the active URP asset (shadows, HDR).
    /// </summary>
    public static class GraphicsTestSceneBuilder
    {
        /// <summary>Which ship the test scene is built around (model, draft, how its rig is made).</summary>
        public class ShipProfile
        {
            public string name, modelPath, generatedFolder, materialFolder, texturesModelPath;
            /// <summary>For the ship choice window (Battle scene).</summary>
            public string title, note;
            public float draft, freeboardToDeck;
            public float centerOfMassBelowWaterline = 1.8f;
            public bool buoyancyFollowsHeel;
            public int crewMax = 200;
            public float hullToughness = 1f, rigToughness = 1f;
            public float hullHP = 1000f;
            public System.Action<GameObject, ShipHull> buildRig;
            public ShipHitZonesBuilder.HullSpec hitZones;
        }

        static readonly ShipProfile Frigate = new ShipProfile
        {
            name = "AleksandrFrigate",
            title = "Фрегат «Олександр» (1790)",
            note = "Гребний фрегат: невеликий і верткий, одна батарея, 250 людей.",
            modelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",
            generatedFolder = "Assets/_Project/Art/Ships/AleksandrFrigate/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/AleksandrFrigate",
            // Measured from the frigate mesh: main deck ~4.4 m above the keel; real draft ~3.1 m
            draft = 3.1f, freeboardToDeck = 1.3f,
            // Rowing (archipelago) frigate "Aleksandr", 1790: 250 men (ru.wikipedia: list of Russian rowing frigates)
            crewMax = 250,
            buildRig = BuildFrigateRig,
        };

        static void BuildFrigateRig(GameObject ship, ShipHull hull)
        {
            SailRigBuilder.Build(ship, hull, FrigateRudder);
            // The model's two capstans have no bars: add them (drumheads measured from the model, mesh space)
            var model = ship.transform.Find("Model");
            var modelFilter = model != null ? model.GetComponentInChildren<MeshFilter>() : null;
            if (modelFilter != null)
                CapstanBarsBuilder.Build(ship, ship.transform.worldToLocalMatrix * modelFilter.transform.localToWorldMatrix,
                    Vector3.forward, FrigateCapstans, "WoodBrown", "Rope_02",
                    "Assets/_Project/Art/Ships/AleksandrFrigate/Generated/CapstanBars.asset");
        }

        // HMS Victory (Tools/Blender/ShipBuilder): origin at the waterline, keel 6.6 m below it, upper deck ~7.4 m above
        const string VictoryFolder = "Assets/_Project/Art/Ships/HMSVictory";
        static readonly ShipProfile Victory = new ShipProfile
        {
            name = "HMSVictory",
            title = "HMS Victory (1765)",
            note = "Британський лінійний корабель 1-го рангу: три гарматні палуби.",
            modelPath = VictoryFolder + "/HMSVictory.gltf",
            generatedFolder = VictoryFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/HMSVictory",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",   // shared textures
            draft = 6.6f, freeboardToDeck = 7.4f,
            // ballast and the lower-deck 32-pounders: low in a deep hull (the frigate's 1.8 m scaled by the draft)
            centerOfMassBelowWaterline = 3.6f,
            // deep hull: the keel is 3 m below the centre of mass, the push must follow the heel or she lies down in a turn
            buoyancyFollowsHeel = true,
            // Complement of a first-rate 100-gun ship: ~850 (821 aboard at Trafalgar, 1805)
            crewMax = 850,
            // Sides ~60 cm of oak at the lower gun deck, masts ~1 m thick at the deck: far tougher than a frigate
            hullToughness = 1.6f, rigToughness = 1.5f,
            // A first-rate: three gun decks of heavy frames, ~3x a frigate
            hullHP = 3000f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, VictoryFolder + "/HMSVictory.rig.json",
                                                               VictoryFolder + "/HMSVictory_LOD.gltf", VictoryFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "HullBlack", "HullOchre", "Copper" }, maxAboveDeck = 3f },
        };

        // Santisima Trinidad (Tools/Blender/ShipBuilder, ShipProjects/Santisima_Trinidad): four gun decks; origin at the
        // waterline, keel 7.8 m below it (calado medio 28'6" Burgos), the top (4th) deck 14.0 m above the keel
        const string TrinidadFolder = "Assets/_Project/Art/Ships/SantisimaTrinidad";
        static readonly ShipProfile Trinidad = new ShipProfile
        {
            name = "SantisimaTrinidad",
            title = "Santísima Trinidad (1769)",
            note = "Іспанський велетень: чотири гарматні палуби, найбільший корабель свого часу.",
            modelPath = TrinidadFolder + "/SantisimaTrinidad.gltf",
            generatedFolder = TrinidadFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/SantisimaTrinidad",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",   // shared textures
            draft = 7.8f, freeboardToDeck = 6.2f,
            // four batteries of heavy guns and the ballast of a deeper, wider hull than Victory's
            centerOfMassBelowWaterline = 4.2f,
            buoyancyFollowsHeel = true,
            // Complement at Trafalgar (1805): ~1050 (1048 on the muster)
            crewMax = 1050,
            // the same oak and spars as a first-rate, one battery more: a little tougher than Victory
            hullToughness = 1.7f, rigToughness = 1.5f,
            hullHP = 3600f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, TrinidadFolder + "/SantisimaTrinidad.rig.json",
                                                               TrinidadFolder + "/SantisimaTrinidad_LOD.gltf", TrinidadFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "HullBlack", "HullRed", "HullWhite", "BottomWood" }, maxAboveDeck = 3f },
        };

        static ShipProfile Profile = Frigate;
        /// <summary>Every ship of the game, in the order of the choice window; the first one is the default.</summary>
        static ShipProfile[] AllShips => new[] { Frigate, Victory, Trinidad };
        public const string GameScenePath = "Assets/_Project/Scenes/Game.unity";
        /// <summary>Aim overlay and spray materials: made once per scene build (every ship refers to the same ones).</summary>
        static bool sharedMaterialsMade;
        public static string ScenePath => GameScenePath;
        static string ShipPath => Profile.modelPath;
        static float ShipDraft => Profile.draft;
        static float ShipFreeboardToDeck => Profile.freeboardToDeck;
        const string OceanMaterialPath = "Assets/_Project/Materials/Ocean.mat";
        const string SkyMaterialPath = "Assets/_Project/Materials/Sky.mat";
        const string SkyTexturePath = "Assets/_Project/Art/Sky/Kloofendal48d_PartlyCloudy_PureSky_4k.hdr";
        // The same sky with the sun's disc clipped (Tools/Blender/clip_sky_sun.py): skybox and ambient light. The disc
        // holds 2.5x the light of the whole sky; in the ambient it became a second, soft sun lighting everything from
        // all sides (flat sails and hull). The Sun light is the sun; the original HDRI only tells where it is.
        const string SkyNoSunTexturePath = "Assets/_Project/Art/Sky/Kloofendal48d_PartlyCloudy_PureSky_4k_NoSun.hdr";
        const string PostProfilePath = "Assets/_Project/Settings/GraphicsTestPost.asset";
        const string OceanComputePath = "Assets/_Project/Shaders/OceanFFT.compute";
        const string WakeComputePath = "Assets/_Project/Shaders/ShipWake.compute";
        const string TrailComputePath = "Assets/_Project/Shaders/ShipTrail.compute";
        const string DropletMaterialPath = "Assets/_Project/Materials/SprayDroplets.mat";
        const string MistMaterialPath = "Assets/_Project/Materials/SprayMist.mat";
        const string SailPolarPath = "Assets/_Project/Data/SailPolar_Frigate.asset";
        const string WindStreaksMaterialPath = "Assets/_Project/Materials/WindStreaks.mat";
        const string CannonballMaterialPath = "Assets/_Project/Materials/Cannonball.mat";
        const string BallTrailMaterialPath = "Assets/_Project/Materials/CannonballTrail.mat";
        const string GunSmokeMaterialPath = "Assets/_Project/Materials/GunSmoke.mat";
        const string MuzzleFlashMaterialPath = "Assets/_Project/Materials/MuzzleFlash.mat";
        const string AimOverlayMaterialPath = "Assets/_Project/Materials/AimOverlay.mat";
        const string SplinterMaterialPath = "Assets/_Project/Materials/Splinters.mat";
        const string ShotHoleMaterialPath = "Assets/_Project/Materials/ShotHole.mat";
        // Target dummy: the same frigate at anchor, this far off the player's starboard side, broadside on
        const float DummyDistance = 150f;
        // Baked by Tools/Blender/bake_gun_smoke.py
        const string GunSmokeMapAPath = "Assets/_Project/Art/VFX/GunSmoke_6way_A.png";
        const string GunSmokeMapBPath = "Assets/_Project/Art/VFX/GunSmoke_6way_B.png";
        const int GunSmokeGrid = 8;
        const string FireFlipbookPath = "Assets/_Project/Art/VFX/Fire_Flipbook.png";
        const string FireMaterialPath = "Assets/_Project/Materials/ShipFire.mat";
        const string FireSmokeMaterialPath = "Assets/_Project/Materials/FireSmoke.mat";
        // Baked by Tools/Blender/bake_fire_smoke.py: a thick, slowly rolling billow (same 6-way layout as the gun smoke)
        const string FireSmokeMapAPath = "Assets/_Project/Art/VFX/FireSmoke_6way_A.png";
        const string FireSmokeMapBPath = "Assets/_Project/Art/VFX/FireSmoke_6way_B.png";
        const int FireGrid = 8;

        const float WindSpeed = 7f;

        // Aleksandr frigate: rudder hinge measured from a side view of the stern (mesh space: Y along the ship, Z up)
        // Aleksandr frigate: drumheads of its two capstans (mesh space: X across, Y along the ship, Z up), measured from
        // the model's iron rings (the top drumhead of each; the bow is toward -Y)
        static readonly CapstanBarsBuilder.Spec[] FrigateCapstans =
        {
            new CapstanBarsBuilder.Spec { drumhead = new Vector3(0.13f, 9.75f, 3.55f) },
            new CapstanBarsBuilder.Spec { drumhead = new Vector3(0.13f, -3.18f, 1.34f) },
        };

        static readonly SailRigBuilder.RudderSpec FrigateRudder = new SailRigBuilder.RudderSpec
        {
            hingeBottom = new Vector2(21.375f, -4.08f),
            hingeTop = new Vector2(22.08f, 1.67f),
            headTop = 2.30f,
        };
        // Waves come from this many degrees off the bow
        const float WaveAngleFromBow = 60f;

        /// <summary>A 6-way smoke atlas: colour data with straight alpha, mipmaps, no wrapping between frames.</summary>
        static Texture2D LoadSmokeMap(string path)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
            {
                Debug.LogWarning($"Smoke flipbook not found at {path} — run Tools/Blender/bake_gun_smoke.py");
                return null;
            }
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = true;
            importer.alphaSource = TextureImporterAlphaSource.FromInput;
            importer.alphaIsTransparency = true;
            importer.mipmapEnabled = true;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Trilinear;
            importer.maxTextureSize = 2048;
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        /// <summary>The fire flipbook holds data (R heat, G smoke opacity), not colour: linear, no alpha.</summary>
        static Texture2D LoadFireFlipbook(string path)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
            {
                Debug.LogWarning($"Fire flipbook not found at {path} — run Tools/Blender/bake_fire.py");
                return null;
            }
            importer.textureType = TextureImporterType.Default;
            importer.sRGBTexture = false;
            importer.alphaSource = TextureImporterAlphaSource.None;
            importer.mipmapEnabled = true;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.filterMode = FilterMode.Trilinear;
            importer.maxTextureSize = 2048;
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        /// <summary>The game's only scene (Assets/_Project/Scenes/Game.unity): every ship of the game built in, the
        /// player picks his ship and the enemy's at the start (UI/ShipSelectWindow, MECHANICS.md → M11.3).</summary>
        [MenuItem("SailingGame/Create Game Scene")]
        public static void Create() => Create(true);

        /// <param name="ask">false: no dialogs (automated runs: ShipViewCapture)</param>
        public static void Create(bool ask)
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogWarning("Stop Play mode first, then create the scene.");
                return;
            }
            Profile = AllShips[0];               // the scene is built around the first ship; the others join it
            BotKnowledgeBuilder.Rebuild(true);   // the AI starts from everyone's battles
            sharedMaterialsMade = false;
            if (ask && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            if (ask && File.Exists(ScenePath) &&
                !EditorUtility.DisplayDialog("Game Scene",
                    "Scene already exists. Recreate it from scratch?", "Recreate", "Cancel"))
                return;

            var oceanShader = Shader.Find("SailingGame/Ocean");
            if (oceanShader == null)
            {
                EditorUtility.DisplayDialog("Graphics Test Scene", "Shader 'SailingGame/Ocean' not found.", "OK");
                return;
            }

            ConfigureRenderPipeline();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // --- Sky (HDRI) ---
            var skyTex = PrepareSkyTexture(SkyTexturePath);
            var sky = AnalyzeSky(skyTex);
            var skyNoSun = AssetImporter.GetAtPath(SkyNoSunTexturePath) != null ? PrepareSkyTexture(SkyNoSunTexturePath) : null;
            var skyMat = CreateSkyMaterial(skyNoSun != null ? skyNoSun : skyTex);

            // --- Sun, matched to the HDRI ---
            var sunGo = new GameObject("Sun");
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 2.6f;   // the sky's ambient no longer carries the sun (was 2.2 with it)
            sun.color = sky.sunColor;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.9f;
            sunGo.transform.rotation = Quaternion.LookRotation(-sky.sunDirection);

            RenderSettings.sun = sun;
            RenderSettings.skybox = skyMat;
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.defaultReflectionResolution = 512;
            RenderSettings.reflectionIntensity = 1f;

            // Haze: fog takes the colour of the sky just above the horizon
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Exponential;
            RenderSettings.fogDensity = 0.00045f;
            RenderSettings.fogColor = sky.horizonColor;

            // --- Post-processing ---
            var volumeGo = new GameObject("Global Volume");
            var volume = volumeGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 1f;
            volume.sharedProfile = CreatePostProfile();

            // --- Ocean ---
            // Always recreate the material so it picks up the shader's current defaults
            AssetDatabase.DeleteAsset(OceanMaterialPath);
            var oceanMat = new Material(oceanShader);
            AssetDatabase.CreateAsset(oceanMat, OceanMaterialPath);

            var ocean = new GameObject("Ocean");
            var fft = ocean.AddComponent<OceanFFT>();
            fft.compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(OceanComputePath);
            if (fft.compute == null) Debug.LogError($"Ocean compute shader not found at {OceanComputePath}");
            // Waves travel roughly away from the sun -> camera sees their backlit faces
            Vector3 sunFlat = new Vector3(sky.sunDirection.x, 0f, sky.sunDirection.z).normalized;
            fft.heightScale = 0.85f;   // 2026-12-07: waves 15% lower
            fft.windSpeed = WindSpeed; // fresh breeze: ~1 m waves, right for a low-freeboard rowing frigate
            ocean.AddComponent<OceanSurface>();
            var oceanRenderer = ocean.GetComponent<MeshRenderer>();
            oceanRenderer.sharedMaterial = oceanMat;
            oceanRenderer.shadowCastingMode = ShadowCastingMode.Off;

            // --- Ship ---
            Vector3 bowDir = Vector3.forward;
            SailPolar propulsionPolar = null;
            var ship = BuildShip(fft, ref bowDir, ref propulsionPolar);
            SailingGame.AI.BattleManager battle = null;
            if (ship != null)
            {
                CreateTargetDummy(ship, bowDir);
                battle = CreateBattle(ship, bowDir);
            }

            // --- Wind: the single source of wind; it drives the ocean spectrum from now on.
            // Created inactive so its fields are set before OnEnable pushes them to the ocean.
            var windGo = new GameObject("Wind");
            windGo.SetActive(false);
            var wind = windGo.AddComponent<WindSystem>();
            wind.baseDirection = fft.windDirection;
            wind.baseSpeed = WindSpeed;
            windGo.SetActive(true);
            // Visible wind: streaks flying over the water
            AssetDatabase.DeleteAsset(WindStreaksMaterialPath);
            var streaksMat = new Material(Shader.Find("SailingGame/WindStreaks"));
            AssetDatabase.CreateAsset(streaksMat, WindStreaksMaterialPath);
            var streaks = windGo.AddComponent<WindStreaks>();
            streaks.material = streaksMat;
            streaks.focus = GameObject.Find(Profile.name)?.transform;
            if (propulsionPolar != null) streaks.speedScale = propulsionPolar.gameSpeedMultiplier;

            // --- Gunnery effects (one system for all ships): cannonballs in flight, muzzle flash and powder smoke
            AssetDatabase.DeleteAsset(CannonballMaterialPath);
            var ballMat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            ballMat.SetColor("_BaseColor", new Color(0.07f, 0.065f, 0.06f));
            ballMat.SetFloat("_Metallic", 0.6f);
            ballMat.SetFloat("_Smoothness", 0.35f);
            ballMat.enableInstancing = true;
            AssetDatabase.CreateAsset(ballMat, CannonballMaterialPath);
            AssetDatabase.DeleteAsset(BallTrailMaterialPath);
            var ballTrailMat = new Material(Shader.Find("SailingGame/Spray"));
            ballTrailMat.SetColor("_Color", new Color(0.78f, 0.78f, 0.78f, 1f));
            ballTrailMat.SetFloat("_EdgeSharpness", 0f);
            ballTrailMat.SetFloat("_Breakup", 0.7f);
            ballTrailMat.SetFloat("_Softness", 1f);
            ballTrailMat.SetFloat("_ForwardScatter", 1f);
            AssetDatabase.CreateAsset(ballTrailMat, BallTrailMaterialPath);
            AssetDatabase.DeleteAsset(GunSmokeMaterialPath);
            var smokeMat = new Material(Shader.Find("SailingGame/GunSmoke"));
            smokeMat.SetTexture("_MapA", LoadSmokeMap(GunSmokeMapAPath));
            smokeMat.SetTexture("_MapB", LoadSmokeMap(GunSmokeMapBPath));
            smokeMat.SetFloat("_Grid", GunSmokeGrid);
            AssetDatabase.CreateAsset(smokeMat, GunSmokeMaterialPath);
            AssetDatabase.DeleteAsset(MuzzleFlashMaterialPath);
            var flashMat = new Material(Shader.Find("SailingGame/MuzzleFlash"));
            AssetDatabase.CreateAsset(flashMat, MuzzleFlashMaterialPath);
            var combatGo = new GameObject("Gunnery FX");
            combatGo.SetActive(false);
            var balls = combatGo.AddComponent<CannonballSystem>();
            balls.ballMaterial = ballMat;
            balls.trailMaterial = ballTrailMat;
            balls.splashDropletMaterial = AssetDatabase.LoadAssetAtPath<Material>(DropletMaterialPath);
            balls.splashMistMaterial = AssetDatabase.LoadAssetAtPath<Material>(MistMaterialPath);
            var gunSmoke = combatGo.AddComponent<GunSmoke>();
            gunSmoke.smokeMaterial = smokeMat;
            gunSmoke.flashMaterial = flashMat;
            // Hits on ships: splinters, dust, shot holes
            AssetDatabase.DeleteAsset(SplinterMaterialPath);
            var splinterMat = new Material(Shader.Find("Universal Render Pipeline/Particles/Lit"));
            splinterMat.SetColor("_BaseColor", Color.white);   // each splinter brings its own wood colour
            splinterMat.SetFloat("_Smoothness", 0.15f);
            splinterMat.enableInstancing = true;
            AssetDatabase.CreateAsset(splinterMat, SplinterMaterialPath);
            AssetDatabase.DeleteAsset(ShotHoleMaterialPath);
            var holeMat = new Material(Shader.Find("SailingGame/ShotHole")) { enableInstancing = true };
            AssetDatabase.CreateAsset(holeMat, ShotHoleMaterialPath);
            // Ship fires: flame flipbook, a dark smoke column (the gun smoke maps, tinted), embers
            AssetDatabase.DeleteAsset(FireMaterialPath);
            var fireMat = new Material(Shader.Find("SailingGame/ShipFire"));
            fireMat.SetTexture("_MainTex", LoadFireFlipbook(FireFlipbookPath));
            AssetDatabase.CreateAsset(fireMat, FireMaterialPath);
            AssetDatabase.DeleteAsset(FireSmokeMaterialPath);
            var fireSmokeMat = new Material(smokeMat);
            // Its own baked billow when there is one (else the gun smoke maps)
            var fireSmokeA = AssetImporter.GetAtPath(FireSmokeMapAPath) != null ? LoadSmokeMap(FireSmokeMapAPath) : null;
            var fireSmokeB = fireSmokeA != null ? LoadSmokeMap(FireSmokeMapBPath) : null;
            bool ownFireSmoke = fireSmokeA != null && fireSmokeB != null;
            if (ownFireSmoke)
            {
                fireSmokeMat.SetTexture("_MapA", fireSmokeA);
                fireSmokeMat.SetTexture("_MapB", fireSmokeB);
            }
            // Dark brown over the fire (vertex G = 0), grey-brown higher up (G = 1): light enough for the 6-way lighting
            // to give it a sunlit top and a shaded side
            fireSmokeMat.SetColor("_DustTint", new Color(0.24f, 0.2f, 0.17f));
            fireSmokeMat.SetColor("_Tint", new Color(0.46f, 0.43f, 0.4f));
            fireSmokeMat.SetFloat("_GlowTime", 0.06f);
            fireSmokeMat.SetFloat("_GlowStrength", 4f);
            fireSmokeMat.SetFloat("_Opacity", 1.0f);
            // Lit orange from below by the fire while it is low over the flames
            fireSmokeMat.SetFloat("_UnderGlow", 2.5f);
            fireSmokeMat.SetFloat("_UnderGlowTime", 0.12f);
            AssetDatabase.CreateAsset(fireSmokeMat, FireSmokeMaterialPath);
            var fireFx = combatGo.AddComponent<FireFx>();
            fireFx.flameMaterial = fireMat;
            fireFx.smokeMaterial = fireSmokeMat;
            fireFx.emberMaterial = flashMat;
            // Burn marks where fires burned (decal; every mark shaped differently by the shader)
            const string ScorchMaterialPath = "Assets/_Project/Materials/ScorchMark.mat";
            AssetDatabase.DeleteAsset(ScorchMaterialPath);
            var scorchShader = Shader.Find("SailingGame/ScorchMark");
            if (scorchShader != null)
            {
                var scorchMat = new Material(scorchShader) { enableInstancing = true };
                AssetDatabase.CreateAsset(scorchMat, ScorchMaterialPath);
                fireFx.scorchMaterial = scorchMat;
            }
            else Debug.LogWarning("Shader SailingGame/ScorchMark not found: no burn marks");
            fireFx.flameGrid = FireGrid;
            fireFx.smokeGrid = GunSmokeGrid;
            fireFx.ownSmokeFlipbook = ownFireSmoke;
            var hitFx = combatGo.AddComponent<HitEffects>();
            hitFx.splinterMaterial = splinterMat;
            hitFx.holeMaterial = holeMat;
            combatGo.SetActive(true);

            // --- TEMPORARY landmark buoys, to see that the ship moves
            var buoysGo = new GameObject("TestBuoys");
            buoysGo.AddComponent<TestBuoys>().target = GameObject.Find(Profile.name)?.transform;

            // --- Camera: low cinematic angle (horizon visible), facing roughly toward the sun, orbitable in Play ---
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.nearClipPlane = 0.3f;
            cam.farClipPlane = 8000f;
            cam.fieldOfView = 40f;
            cam.allowHDR = true;
            camGo.AddComponent<AudioListener>();
            var camData = camGo.AddComponent<UniversalAdditionalCameraData>();
            camData.renderPostProcessing = true;
            camData.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            camData.antialiasingQuality = AntialiasingQuality.High;

            camGo.AddComponent<SailingGame.Core.PerfMonitor>();
            // GPU / CPU frame timings for the performance monitor
            PlayerSettings.enableFrameTimingStats = true;
            var shipCamera = camGo.AddComponent<ShipCamera>();
            shipCamera.target = GameObject.Find(Profile.name)?.transform;
            shipCamera.SnapToConfigured();
            if (ship != null && battle != null)
                BuildShipChoice(ship, battle, bowDir, shipCamera, streaks, buoysGo.GetComponent<TestBuoys>());

            DynamicGI.UpdateEnvironment();
            EditorSceneManager.SaveScene(scene, ScenePath);
            // the only scene of the game: File → Build uses it too
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            Selection.activeGameObject = ocean;
            Debug.Log($"Game scene created: {ScenePath}. Sun elevation {sky.sunElevation:F1}°, " +
                      $"sun color {sky.sunColor}, horizon {sky.horizonColor}");
        }

        /// <summary>One ship of <see cref="Profile"/>, finished for the player (physics, rig, guns, damage, HUD): the
        /// test scene's ship, and in the Battle scene every ship one can choose. fft: the ocean whose waves are turned
        /// to come from ~60° off this ship's bow (null: leave them).</summary>
        static GameObject BuildShip(OceanFFT fft, ref Vector3 bowDir, ref SailPolar propulsionPolar)
        {
            ShipSurfaceBuilder.PrepareTextures(ShipPath);   // before loading: may reimport the model
            if (Profile.texturesModelPath != null) ShipSurfaceBuilder.PrepareTextures(Profile.texturesModelPath);
            var shipAsset = AssetDatabase.LoadAssetAtPath<GameObject>(ShipPath);
            if (shipAsset == null)
            {
            Debug.LogWarning($"Ship model not found at {ShipPath}");
            return null;
            }
            // Physics root with a clean orientation; the imported model (which carries its own
            // Z-up -> Y-up rotation) is a child, so it can be swapped later without touching physics.
            var ship = new GameObject(Profile.name);
            var model = (GameObject)PrefabUtility.InstantiatePrefab(shipAsset);
            model.name = "Model";
            model.transform.SetParent(ship.transform, false);
            var hull = ship.AddComponent<ShipHull>();
            MeasureHull(ship, hull);
            bowDir = FindBowDirection(ship, hull);
            hull.bowSign = ship.transform.InverseTransformDirection(bowDir).z >= 0f ? 1f : -1f;
            // Waves come from ~60 degrees off the bow and hit the hull side at an angle
            Vector3 waveTravel = -(Quaternion.Euler(0f, WaveAngleFromBow, 0f) * bowDir);
            if (fft != null) fft.windDirection = Mathf.Repeat(Mathf.Atan2(waveTravel.x, waveTravel.z) * Mathf.Rad2Deg, 360f);
            // Start exactly at the design waterline; buoyancy takes over in Play
            ship.transform.position = new Vector3(0f, -hull.waterlineY, 0f);
            ship.AddComponent<Rigidbody>();
            var buoyancy = ship.AddComponent<ShipBuoyancy>();
            buoyancy.centerOfMassBelowWaterline = Profile.centerOfMassBelowWaterline;
            buoyancy.buoyancyFollowsHeel = Profile.buoyancyFollowsHeel;
            var wake = ship.AddComponent<ShipWake>();
            wake.compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(WakeComputePath);
            ship.AddComponent<ShipTrail>().compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(TrailComputePath);
            var propulsion = ship.AddComponent<ShipHelmControl>();
            ship.AddComponent<PlayerShipInput>();
            propulsion.polar = propulsionPolar = LoadOrCreateSailPolar();
            propulsion.minSteerSpeed = 3f; // stopped head to wind the ship still turns, slowly (~3°/s)
            wake.gravityScale = propulsionPolar.gameSpeedMultiplier * propulsionPolar.gameSpeedMultiplier;
            ShipHitZonesBuilder.Build(ship, hull, Profile.hitZones);   // before the rig is cut out of the model
            var dmg = ship.AddComponent<ShipDamage>();
            dmg.crewMax = Profile.crewMax;
            dmg.hullToughness = Profile.hullToughness;
            dmg.rigToughness = Profile.rigToughness;
            dmg.hullHPMax = Profile.hullHP;
            ship.AddComponent<ShipCrewOrders>();
            ship.AddComponent<ShipPumpWater>();
            ship.AddComponent<ShipFire>();
            Profile.buildRig(ship, hull);
            // Wood that looks used: baked AO, per-plank variation, wet waterline (after the rig has cut the model up)
            ShipSurfaceBuilder.Build(ship, hull, Profile.generatedFolder, Profile.materialFolder);
            var shipCannons = ship.GetComponent<ShipCannons>();
            if (shipCannons != null)
            {
                shipCannons.ammoTypes = LoadOrCreateAmmo();
                ship.AddComponent<SailingGame.UI.AmmoHud>();
            }
            // Player aiming (mouse on the water); the rig builder has added the guns
            var aimMat = sharedMaterialsMade ? AssetDatabase.LoadAssetAtPath<Material>(AimOverlayMaterialPath) : null;
            if (aimMat == null)
            {
                AssetDatabase.DeleteAsset(AimOverlayMaterialPath);
                aimMat = new Material(Shader.Find("SailingGame/AimOverlay"));
                AssetDatabase.CreateAsset(aimMat, AimOverlayMaterialPath);
            }
            ship.AddComponent<ShipAiming>().overlayMaterial = aimMat;
            // The enemy picked by holding the right button (camera focus, range fans) and what the pick shows
            ship.AddComponent<TargetSelector>();
            ship.AddComponent<SailingGame.UI.TargetingHud>();
            var splashes = ship.AddComponent<ShipSplashes>();
            Material dropletMat = null, mistMat = null;
            if (sharedMaterialsMade)
            {
                dropletMat = AssetDatabase.LoadAssetAtPath<Material>(DropletMaterialPath);
                mistMat = AssetDatabase.LoadAssetAtPath<Material>(MistMaterialPath);
            }
            if (dropletMat == null || mistMat == null)
            {
                var sprayShader = Shader.Find("SailingGame/Spray");
                AssetDatabase.DeleteAsset("Assets/_Project/Materials/Spray.mat"); // old single material
                AssetDatabase.DeleteAsset(DropletMaterialPath);
                AssetDatabase.DeleteAsset(MistMaterialPath);
                dropletMat = new Material(sprayShader);
                dropletMat.SetFloat("_EdgeSharpness", 1f);
                dropletMat.SetFloat("_Breakup", 0f);
                dropletMat.SetFloat("_Softness", 0.15f);
                dropletMat.SetFloat("_ForwardScatter", 2f);
                AssetDatabase.CreateAsset(dropletMat, DropletMaterialPath);
                mistMat = new Material(sprayShader);
                mistMat.SetFloat("_EdgeSharpness", 0f);
                mistMat.SetFloat("_Breakup", 0.7f);
                mistMat.SetFloat("_Softness", 1.2f);
                mistMat.SetFloat("_ForwardScatter", 2.5f);
                AssetDatabase.CreateAsset(mistMat, MistMaterialPath);
            }
            sharedMaterialsMade = true;
            splashes.dropletMaterial = dropletMat;
            splashes.mistMaterial = mistMat;
            ship.AddComponent<ShipTeam>().team = ShipTeam.PlayerTeam;
            return ship;
        }

        // ------------------------------------------------------------------ target dummy

        /// <summary>
        /// A copy of the finished player ship under AI command (ShipAI gives the same helm orders the player's input
        /// does): no player input, no aiming, sails furled. It keeps its own buoyancy, rig, guns and hit zones. The wake,
        /// the trail and the ocean hull mask stay with the player's ship (they are one-ship shader globals for now).
        /// </summary>
        static GameObject CreateAIShip(GameObject player, string name, Vector3 position, int team)
        {
            var ship = Object.Instantiate(player);
            ship.name = name;
            ship.transform.SetPositionAndRotation(position, player.transform.rotation);
            Object.DestroyImmediate(ship.GetComponent<ShipAiming>());
            Object.DestroyImmediate(ship.GetComponent<SailingGame.UI.AmmoHud>());
            Object.DestroyImmediate(ship.GetComponent<PlayerShipInput>());
            Object.DestroyImmediate(ship.GetComponent<ShipTrail>());
            Object.DestroyImmediate(ship.GetComponent<ShipWake>());
            ship.GetComponent<ShipHull>().oceanGlobals = false;
            var sails = ship.GetComponent<ShipSails>();
            if (sails != null) sails.startLevel = 0f;
            ship.GetComponent<ShipTeam>().team = team;
            ship.AddComponent<SailingGame.AI.ShipAI>();
            return ship;
        }

        /// <summary>The target dummy: an AI ship that does nothing, at anchor off the starboard side.</summary>
        static void CreateTargetDummy(GameObject player, Vector3 bowDir)
        {
            Vector3 starboard = Vector3.Cross(Vector3.up, bowDir).normalized;
            var dummy = CreateAIShip(player, "TargetFrigate", player.transform.position + starboard * DummyDistance, 1);
            dummy.GetComponent<SailingGame.AI.ShipAI>().passive = true;
            dummy.AddComponent<ShipAnchor>();
        }

        /// <summary>
        /// Test battles (BattleManager): two enemy ships and an ally, inactive until a battle places them;
        /// the difficulty assets in Data/AI (made once with default values; edit them there).
        /// </summary>
        static SailingGame.AI.BattleManager CreateBattle(GameObject player, Vector3 bowDir)
        {
            Vector3 park = player.transform.position - bowDir * 2000f;   // out of the way until a battle places them
            var enemy1 = CreateAIShip(player, "Enemy1", park, 1);
            var enemy2 = CreateAIShip(player, "Enemy2", park + Vector3.right * 200f, 1);
            var ally = CreateAIShip(player, "Ally", park + Vector3.right * 400f, ShipTeam.PlayerTeam);
            enemy1.SetActive(false);
            enemy2.SetActive(false);
            ally.SetActive(false);

            var go = new GameObject("Battle");
            var battle = go.AddComponent<SailingGame.AI.BattleManager>();
            battle.player = player.GetComponent<ShipTeam>();
            battle.dummy = GameObject.Find("TargetFrigate");
            battle.enemies = new[] { enemy1.GetComponent<SailingGame.AI.ShipAI>(), enemy2.GetComponent<SailingGame.AI.ShipAI>() };
            battle.ally = ally.GetComponent<SailingGame.AI.ShipAI>();
            battle.difficulties = LoadOrCreateDifficulties();
            return battle;
        }

        /// <summary>
        /// Battle scene: the other ships of the game, each with its own enemy and ally copies, all switched off, and the
        /// window that picks the player's ship and the enemy's at the start.
        /// </summary>
        static void BuildShipChoice(GameObject firstShip, SailingGame.AI.BattleManager battle, Vector3 bowDir,
                                    ShipCamera cam, WindStreaks streaks, TestBuoys buoys)
        {
            var first = Profile;
            var entries = new List<SailingGame.UI.ShipSelectWindow.Entry>
            {
                new SailingGame.UI.ShipSelectWindow.Entry
                {
                    title = first.title, note = first.note, player = firstShip.GetComponent<ShipTeam>(),
                    enemy1 = battle.enemies[0], enemy2 = battle.enemies[1], ally = battle.ally,
                },
            };
            int k = 1;
            foreach (var p in AllShips)
            {
                if (p == first) continue;
                Profile = p;
                SailPolar polar = null;
                Vector3 bd = bowDir;
                var ship = BuildShip(null, ref bd, ref polar);
                if (ship == null) continue;
                Vector3 park = firstShip.transform.position - bowDir * 2000f + Vector3.right * (600f * k++);
                var e1 = CreateAIShip(ship, "Enemy1", park, 1);
                var e2 = CreateAIShip(ship, "Enemy2", park + Vector3.right * 200f, 1);
                var al = CreateAIShip(ship, "Ally", park + Vector3.right * 400f, ShipTeam.PlayerTeam);
                e1.SetActive(false); e2.SetActive(false); al.SetActive(false);
                ship.SetActive(false);
                entries.Add(new SailingGame.UI.ShipSelectWindow.Entry
                {
                    title = p.title, note = p.note, player = ship.GetComponent<ShipTeam>(),
                    enemy1 = e1.GetComponent<SailingGame.AI.ShipAI>(), enemy2 = e2.GetComponent<SailingGame.AI.ShipAI>(),
                    ally = al.GetComponent<SailingGame.AI.ShipAI>(),
                });
            }
            Profile = first;
            battle.waitForShipChoice = true;
            var window = battle.gameObject.AddComponent<SailingGame.UI.ShipSelectWindow>();
            window.ships = entries.ToArray();
            window.battle = battle;
            window.shipCamera = cam;
            window.streaks = streaks;
            window.buoys = buoys;
            window.enemyIndex = entries.Count > 1 ? 1 : 0;
        }

        static SailingGame.AI.AIDifficulty[] LoadOrCreateDifficulties()
        {
            const string folder = "Assets/_Project/Data/AI";
            if (!AssetDatabase.IsValidFolder("Assets/_Project/Data")) AssetDatabase.CreateFolder("Assets/_Project", "Data");
            if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets/_Project/Data", "AI");
            string[] levels = { "Easy", "Normal", "Hard" };
            var result = new SailingGame.AI.AIDifficulty[levels.Length];
            for (int k = 0; k < levels.Length; k++)
            {
                string path = $"{folder}/{levels[k]}.asset";
                var d = AssetDatabase.LoadAssetAtPath<SailingGame.AI.AIDifficulty>(path);
                if (d == null)
                {
                    d = SailingGame.AI.AIDifficulty.Create(levels[k]);
                    AssetDatabase.CreateAsset(d, path);
                }
                result[k] = d;
            }
            return result;
        }

        // ------------------------------------------------------------------ hull measurement

        /// <summary>Measures keel, underwater length and waterline widths from the ship's meshes (local space).</summary>
        /// <summary>Round shot, chain shot, grapeshot: assets in Data/Ammo (made with default values the first time; edit them there).</summary>
        static AmmoType[] LoadOrCreateAmmo()
        {
            const string folder = "Assets/_Project/Data/Ammo";
            if (!AssetDatabase.IsValidFolder("Assets/_Project/Data")) AssetDatabase.CreateFolder("Assets/_Project", "Data");
            if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets/_Project/Data", "Ammo");
            var result = new AmmoType[3];
            for (int k = 0; k < 3; k++)
            {
                var kind = (AmmoKind)k;
                string path = $"{folder}/{kind}.asset";
                var a = AssetDatabase.LoadAssetAtPath<AmmoType>(path);
                if (a == null)
                {
                    a = AmmoType.CreateDefault(kind);
                    AssetDatabase.CreateAsset(a, path);
                }
                result[k] = a;
            }
            return result;
        }

        static SailPolar LoadOrCreateSailPolar()
        {
            var polar = AssetDatabase.LoadAssetAtPath<SailPolar>(SailPolarPath);
            if (polar != null) return polar;
            if (!AssetDatabase.IsValidFolder("Assets/_Project/Data")) AssetDatabase.CreateFolder("Assets/_Project", "Data");
            polar = ScriptableObject.CreateInstance<SailPolar>();
            AssetDatabase.CreateAsset(polar, SailPolarPath);
            return polar;
        }

        static void MeasureHull(GameObject ship, ShipHull hull)
        {
            var root = ship.transform;
            var points = new List<Vector3>(700000);
            foreach (var mf in ship.GetComponentsInChildren<MeshFilter>())
            {
                var mesh = mf.sharedMesh;
                if (mesh == null) continue;
                Matrix4x4 m = root.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                foreach (var v in mesh.vertices) points.Add(m.MultiplyPoint3x4(v));
            }
            if (points.Count == 0)
            {
                Debug.LogWarning("Hull measurement: no vertices readable, using defaults.");
                return;
            }

            float keel = float.MaxValue;
            foreach (var p in points) keel = Mathf.Min(keel, p.y);
            float waterline = keel + ShipDraft;

            // Underwater body -> length, centerline
            float zMin = float.MaxValue, zMax = float.MinValue, xMin = float.MaxValue, xMax = float.MinValue;
            foreach (var p in points)
            {
                if (p.y > waterline) continue;
                zMin = Mathf.Min(zMin, p.z); zMax = Mathf.Max(zMax, p.z);
                xMin = Mathf.Min(xMin, p.x); xMax = Mathf.Max(xMax, p.x);
            }
            float cx = (xMin + xMax) * 0.5f;

            // Half-width per slice, from the hull just above the waterline (below the gun ports)
            var widths = new float[ShipHull.Slices];
            float bandTop = waterline + 0.6f;
            foreach (var p in points)
            {
                if (p.y > bandTop) continue;
                float t = (p.z - zMin) / Mathf.Max(zMax - zMin, 0.01f);
                if (t < 0f || t > 1f) continue;
                int i = Mathf.Clamp(Mathf.RoundToInt(t * (ShipHull.Slices - 1)), 0, ShipHull.Slices - 1);
                widths[i] = Mathf.Max(widths[i], Mathf.Abs(p.x - cx));
            }

            // Ocean mask: whole hull up to the deck (wider and longer than the underwater body)
            float deck = waterline + ShipFreeboardToDeck;
            float mzMin = float.MaxValue, mzMax = float.MinValue;
            foreach (var p in points)
            {
                if (p.y > deck) continue;
                mzMin = Mathf.Min(mzMin, p.z); mzMax = Mathf.Max(mzMax, p.z);
            }
            // Width per slice at 4 heights (keel, half draft, waterline, deck): the hull narrows toward the keel
            float[] levelY = { keel, (keel + waterline) * 0.5f, waterline, deck };
            const float band = 0.5f;
            var maskWidths = new float[ShipHull.Slices * ShipHull.Levels];
            foreach (var p in points)
            {
                if (p.y > deck + band) continue;
                float t = (p.z - mzMin) / Mathf.Max(mzMax - mzMin, 0.01f);
                if (t < 0f || t > 1f) continue;
                int i = Mathf.Clamp(Mathf.RoundToInt(t * (ShipHull.Slices - 1)), 0, ShipHull.Slices - 1);
                for (int k = 0; k < ShipHull.Levels; k++)
                {
                    if (Mathf.Abs(p.y - levelY[k]) > band) continue;
                    int idx = i * ShipHull.Levels + k;
                    maskWidths[idx] = Mathf.Max(maskWidths[idx], Mathf.Abs(p.x - cx));
                }
            }
            hull.maskZMin = mzMin;
            hull.maskZMax = mzMax;
            hull.maskHalfWidths = maskWidths;
            hull.maskTopY = deck + 5f;

            hull.centerX = cx;
            hull.zMin = zMin;
            hull.zMax = zMax;
            hull.keelY = keel;
            hull.waterlineY = waterline;
            hull.deckY = waterline + ShipFreeboardToDeck;
            hull.halfWidths = widths;
            Debug.Log($"Hull measured: keel {keel:F2}, waterline {waterline:F2}, deck {hull.deckY:F2}, " +
                      $"length {zMax - zMin:F1} m ({zMin:F1}..{zMax:F1}), beam {(xMax - xMin):F1} m");
        }

        /// <summary>Bow = the end with the figurehead (falls back to +Z).</summary>
        static Vector3 FindBowDirection(GameObject ship, ShipHull hull)
        {
            foreach (var r in ship.GetComponentsInChildren<Renderer>())
            {
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || !m.name.Contains("FigureHead")) continue;
                    float z = ship.transform.InverseTransformPoint(r.bounds.center).z;
                    float mid = (hull.zMin + hull.zMax) * 0.5f;
                    return ship.transform.TransformDirection(z < mid ? Vector3.back : Vector3.forward);
                }
            }
            return ship.transform.forward;
        }

        // ------------------------------------------------------------------ URP asset

        static void ConfigureRenderPipeline()
        {
            var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (urp == null)
            {
                Debug.LogWarning("Active render pipeline is not URP; skipping URP settings.");
                return;
            }

            var so = new SerializedObject(urp);
            void SetFloat(string name, float v) { var p = so.FindProperty(name); if (p != null) p.floatValue = v; else Debug.LogWarning($"URP field {name} not found"); }
            void SetInt(string name, int v) { var p = so.FindProperty(name); if (p != null) p.intValue = v; else Debug.LogWarning($"URP field {name} not found"); }

            SetFloat("m_ShadowDistance", 400f);
            SetInt("m_ShadowCascadeCount", 4);
            SetInt("m_MainLightShadowmapResolution", 4096);
            SetInt("m_HDRColorBufferPrecision", 1);  // 64-bit
            SetInt("m_ColorGradingMode", 1);         // HDR
            SetInt("m_ColorGradingLutSize", 64);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(urp);
            AssetDatabase.SaveAssetIfDirty(urp);
            Debug.Log($"URP asset '{urp.name}' configured: shadows 400 m @ 4096, HDR 64-bit, HDR grading.");
        }

        // ------------------------------------------------------------------ sky

        static Texture2D PrepareSkyTexture(string path)
        {
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
            {
                Debug.LogError($"Sky HDRI not found at {path}");
                return null;
            }

            bool changed = importer.textureShape != TextureImporterShape.Texture2D
                           || importer.mipmapEnabled
                           || importer.maxTextureSize != 4096
                           || importer.wrapModeU != TextureWrapMode.Repeat
                           || importer.wrapModeV != TextureWrapMode.Clamp;
            if (changed)
            {
                importer.textureShape = TextureImporterShape.Texture2D;
                importer.mipmapEnabled = false; // lat-long panorama: mips create a seam
                importer.maxTextureSize = 4096;
                importer.wrapModeU = TextureWrapMode.Repeat;
                importer.wrapModeV = TextureWrapMode.Clamp;
                importer.filterMode = FilterMode.Bilinear;
                importer.textureCompression = TextureImporterCompression.CompressedHQ;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        static Material CreateSkyMaterial(Texture2D tex)
        {
            AssetDatabase.DeleteAsset(SkyMaterialPath);
            var mat = new Material(Shader.Find("Skybox/Panoramic"));
            mat.SetTexture("_MainTex", tex);
            mat.SetFloat("_Mapping", 1f);   // Latitude Longitude
            mat.SetFloat("_ImageType", 0f); // 360
            mat.SetFloat("_Exposure", 1f);
            mat.SetFloat("_Rotation", 0f);
            mat.DisableKeyword("_MAPPING_6_FRAMES_LAYOUT");
            mat.EnableKeyword("_MAPPING_LATITUDE_LONGITUDE_LAYOUT");
            AssetDatabase.CreateAsset(mat, SkyMaterialPath);
            return mat;
        }

        struct SkyInfo
        {
            public Vector3 sunDirection; // direction toward the sun
            public float sunElevation;
            public Color sunColor;
            public Color horizonColor;
        }

        /// <summary>
        /// Finds the sun (brightest texel) and the horizon colour on the GPU-downsampled panorama.
        /// Mapping matches Unity's Skybox/Panoramic: u = 0.5 - atan2(z, x) / 2π, v = 1 - acos(y) / π.
        /// </summary>
        static SkyInfo AnalyzeSky(Texture2D tex)
        {
            var info = new SkyInfo
            {
                sunDirection = Quaternion.Euler(-30f, 145f, 0f) * Vector3.forward,
                sunElevation = 30f,
                sunColor = new Color(1f, 0.95f, 0.86f),
                horizonColor = new Color(0.65f, 0.75f, 0.85f),
            };
            if (tex == null) return info;

            const int w = 2048, h = 1024;
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            Graphics.Blit(tex, rt);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var read = new Texture2D(w, h, TextureFormat.RGBAFloat, false, true);
            read.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            read.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);

            Color[] px = read.GetPixels();
            Object.DestroyImmediate(read);

            float best = -1f;
            int bestIndex = 0;
            Vector3 horizon = Vector3.zero;
            int horizonCount = 0;
            for (int y = 0; y < h; y++)
            {
                float v = (y + 0.5f) / h;
                float latitudeDeg = 90f - (1f - v) * 180f;
                for (int x = 0; x < w; x++)
                {
                    Color c = px[y * w + x];
                    float lum = 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
                    if (lum > best) { best = lum; bestIndex = y * w + x; }
                    if (latitudeDeg > 0.5f && latitudeDeg < 5f)
                    {
                        horizon += new Vector3(c.r, c.g, c.b);
                        horizonCount++;
                    }
                }
            }

            int bx = bestIndex % w, by = bestIndex / w;
            float u = (bx + 0.5f) / w, vv = (by + 0.5f) / h;
            float lat = (1f - vv) * Mathf.PI;          // polar angle from +Y
            float lon = (0.5f - u) * 2f * Mathf.PI;    // atan2(z, x)
            info.sunDirection = new Vector3(Mathf.Sin(lat) * Mathf.Cos(lon), Mathf.Cos(lat), Mathf.Sin(lat) * Mathf.Sin(lon)).normalized;
            info.sunElevation = 90f - lat * Mathf.Rad2Deg;

            Color s = px[bestIndex];
            float m = Mathf.Max(s.r, Mathf.Max(s.g, s.b));
            if (m > 0f) info.sunColor = new Color(s.r / m, s.g / m, s.b / m);

            if (horizonCount > 0)
            {
                horizon /= horizonCount;
                float hm = Mathf.Max(horizon.x, Mathf.Max(horizon.y, horizon.z));
                if (hm > 1f) horizon /= hm;
                // Fog colour is specified in gamma space
                info.horizonColor = new Color(horizon.x, horizon.y, horizon.z).gamma;
            }
            return info;
        }

        // ------------------------------------------------------------------ post-processing

        static VolumeProfile CreatePostProfile()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PostProfilePath));
            AssetDatabase.DeleteAsset(PostProfilePath);
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, PostProfilePath);

            T Add<T>() where T : VolumeComponent
            {
                var c = profile.Add<T>(true);
                c.name = typeof(T).Name;
                AssetDatabase.AddObjectToAsset(c, profile);
                return c;
            }

            var tonemapping = Add<Tonemapping>();
            tonemapping.mode.Override(TonemappingMode.ACES);

            var bloom = Add<Bloom>();
            bloom.threshold.Override(1.0f);
            bloom.intensity.Override(0.6f);
            bloom.scatter.Override(0.65f);
            bloom.highQualityFiltering.Override(true);

            var color = Add<ColorAdjustments>();
            color.postExposure.Override(0.45f);   // +0.25: the ambient without the sun is darker
            color.contrast.Override(12f);
            color.saturation.Override(15f);

            var wb = Add<WhiteBalance>();
            wb.temperature.Override(-4f);

            var vignette = Add<Vignette>();
            vignette.intensity.Override(0.18f);
            vignette.smoothness.Override(0.4f);

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return profile;
        }
    }
}
