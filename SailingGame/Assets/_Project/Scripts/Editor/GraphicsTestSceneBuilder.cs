using System.IO;
using SailingGame.CameraControl;
using SailingGame.Combat;
using System.Collections.Generic;
using SailingGame.Ocean;
using SailingGame.Ship;
using SailingGame.Wind;
using SailingGame.Weather;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SailingGame.EditorTools
{
    /// <summary>
    /// Menu: SailingGame → Create Graphics Test Scene.
    /// Builds the Stage 0 test scene from scratch: the weather's sky and sun (Weather/WeatherSky, set at runtime), fog,
    /// post-processing, ocean, ship, camera. Also tunes the active URP asset (shadows, HDR).
    /// </summary>
    public static partial class GraphicsTestSceneBuilder
    {
        static ShipProfile Profile;

        public const string GameScenePath = "Assets/_Project/Scenes/Game.unity";
        public static string ScenePath => GameScenePath;
        const string OceanMaterialPath = "Assets/_Project/Materials/Ocean.mat";
        const string SkyMaterialPath = "Assets/_Project/Materials/Sky.mat";
        const string PostProfilePath = "Assets/_Project/Settings/GraphicsTestPost.asset";
        const string OceanComputePath = "Assets/_Project/Shaders/OceanFFT.compute";
        const string CannonballMaterialPath = "Assets/_Project/Materials/Cannonball.mat";
        const string BallTrailMaterialPath = "Assets/_Project/Materials/CannonballTrail.mat";
        const string GunSmokeMaterialPath = "Assets/_Project/Materials/GunSmoke.mat";
        const string MuzzleFlashMaterialPath = "Assets/_Project/Materials/MuzzleFlash.mat";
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
        public static void Create() => CreateIncrementally(force: true, ask: true);

        /// <summary>Batch: Unity -batchmode -projectPath … -executeMethod SailingGame.EditorTools.GraphicsTestSceneBuilder.CreateBatch</summary>
        public static void CreateBatch()
        {
            try
            {
                CreateIncrementally();
                EditorApplication.Exit(0);
            }
            catch (System.Exception error)
            {
                Debug.LogError($"[CreateBatch] Failed: {error.Message}");
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        /// <param name="ask">false: no dialogs (automated runs: ShipViewCapture)</param>
        public static void Create(bool ask) => CreateIncrementally(force: true, ask: ask);

        static void CreateScene(WeatherDatabase weather)
        {
            Profile = AllShips[0];
            BotKnowledgeBuilder.Rebuild(true);

            File.Delete(SceneCachePath);
            ConfigureRenderPipeline();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            try { Fill(scene, weather); }
            catch
            {
                // Don't leave a half-built Untitled scene open (the next Create would ask where to save it): back to
                // the last saved game scene
                Debug.LogError("[Scene] building the game scene failed (the error follows); the last saved scene is reopened");
                if (File.Exists(ScenePath)) EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
                throw;
            }
        }

        /// <summary>
        /// Asks to save the open scenes that Create would throw away, except the game scene itself (it is about to be
        /// made again) and Untitled ones (what a failed Create left behind). false: the user cancelled.
        /// </summary>
        static bool SaveOtherModifiedScenes()
        {
            var ask = new List<UnityEngine.SceneManagement.Scene>();
            for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++)
            {
                var sc = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
                if (sc.isDirty && !string.IsNullOrEmpty(sc.path) && sc.path != ScenePath) ask.Add(sc);
            }
            return ask.Count == 0 || EditorSceneManager.SaveModifiedScenesIfUserWantsTo(ask.ToArray());
        }

        static void Fill(UnityEngine.SceneManagement.Scene scene, WeatherDatabase weather)
        {
            new GameObject("World Loader").AddComponent<SailingGame.World.WorldSceneLoader>();

            // --- Sun and sky: placed, coloured and baked at runtime by WeatherSky (added with the weather below) ---
            var sunGo = new GameObject("Sun");
            var sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 2.6f;
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.9f;
            RenderSettings.sun = sun;
            RenderSettings.skybox = CreateSkyMaterial();
            // Ambient light and reflections come from the baked sky (WeatherSky), not from Unity's own bake
            RenderSettings.ambientMode = AmbientMode.Custom;
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            RenderSettings.reflectionIntensity = 1f;

            // Haze: WeatherSky gives the fog the colour of the horizon
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Exponential;
            // 0.00045 → 0.00025 (2026-12-09, the user: the islands 2–3 km away were half lost in a blue haze; the
            // references show them clear): half the colour is left at 2.8 km (was 1.5 km)
            // → 0.00008 (2026-12-09, evening, the user: "a fog badly spoils the islands, weaken it a lot"; the scene
            // still had 0.00045 — the 0.00025 above never reached it): 15% fog at 2 km, 27% at 4 km, half at 8.7 km
            RenderSettings.fogDensity = 0.00008f;

            // --- Post-processing ---
            var volumeGo = new GameObject("Global Volume");
            var volume = volumeGo.AddComponent<Volume>();
            volume.isGlobal = true;
            volume.priority = 1f;
            volume.sharedProfile = CreatePostProfile();

            // --- Ship ---
            var ship = InstantiateShip(Profile);
            Vector3 bowDir = ShipBow(ship);
            CreateTargetDummy(ship, bowDir);
            var battle = CreateBattle(ship, bowDir);

            // --- Wind: the single source of wind; it drives the ocean spectrum from now on.
            // Created inactive so its fields are set before OnEnable pushes them to the ocean.
            var windGo = new GameObject("Wind");
            windGo.SetActive(false);
            var wind = windGo.AddComponent<WindSystem>();
            wind.baseDirection = WaveDirection(bowDir);
            wind.baseSpeed = WindSpeed;
            windGo.SetActive(true);
            // Weather: what each battle's wind comes from (Data/Weather)
            windGo.AddComponent<WeatherSystem>().database = weather;
            // The weather's sky and light (inactive while its fields are set: it bakes as soon as it is enabled)
            var skyGo = new GameObject("Sky");
            skyGo.SetActive(false);
            var weatherSky = skyGo.AddComponent<WeatherSky>();
            weatherSky.sun = sun;
            weatherSky.bakeShader = Shader.Find("Hidden/SailingGame/SkyBake");
            if (weatherSky.bakeShader == null) Debug.LogError("Shader Hidden/SailingGame/SkyBake not found");
            skyGo.SetActive(true);
            // (the white wind streaks over the water were removed from the game 2026-12-11, the user)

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
            BuildShipChoice(ship, battle, bowDir, shipCamera);

            if (!EditorSceneManager.SaveScene(scene, ScenePath))
                throw new System.IO.IOException($"Could not save {ScenePath}");
            // the only scene of the game: File → Build uses it too
            RegisterGameScenes();
            Selection.activeGameObject = ship;
            Debug.Log($"Game scene created: {ScenePath}. {weatherSky.Summary}");
        }

        // ------------------------------------------------------------------ target dummy

        /// <summary>
        /// A copy of the finished player ship under AI command (ShipAI gives the same helm orders the player's input
        /// does): no player input, no aiming, sails furled. It keeps its own buoyancy, rig, guns and hit zones. The wake,
        /// the trail and the ocean hull mask stay with the player's ship (they are one-ship shader globals for now).
        /// </summary>
        static GameObject CreateAIShip(GameObject player, string name, Vector3 position, int team)
        {
            var hull = player.GetComponent<ShipHull>();
            var profile = System.Array.Find(AllShips, candidate => candidate.name == hull.shipClass);
            var ship = InstantiateShip(profile, ai: true);
            ship.name = name;
            ship.transform.SetPositionAndRotation(position, player.transform.rotation);
            var affiliation = ship.GetComponent<ShipTeam>();
            affiliation.team = team;
            PrefabUtility.RecordPrefabInstancePropertyModifications(ship);
            PrefabUtility.RecordPrefabInstancePropertyModifications(ship.transform);
            PrefabUtility.RecordPrefabInstancePropertyModifications(affiliation);
            return ship;
        }

        /// <summary>The target dummy: an AI ship that does nothing, at anchor off the starboard side.</summary>
        static GameObject CreateTargetDummy(GameObject player, Vector3 bowDir)
        {
            Vector3 starboard = Vector3.Cross(Vector3.up, bowDir).normalized;
            var dummy = CreateAIShip(player, "TargetFrigate", player.transform.position + starboard * DummyDistance, 1);
            var ai = dummy.GetComponent<SailingGame.AI.ShipAI>();
            ai.passive = true;
            PrefabUtility.RecordPrefabInstancePropertyModifications(ai);
            dummy.AddComponent<ShipAnchor>();
            return dummy;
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
            SetSceneShipActive(enemy1, false);
            SetSceneShipActive(enemy2, false);
            SetSceneShipActive(ally, false);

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
                                    ShipCamera cam)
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
                var ship = InstantiateShip(p);
                Vector3 park = firstShip.transform.position - bowDir * 2000f + Vector3.right * (600f * k++);
                var e1 = CreateAIShip(ship, "Enemy1", park, 1);
                var e2 = CreateAIShip(ship, "Enemy2", park + Vector3.right * 200f, 1);
                var al = CreateAIShip(ship, "Ally", park + Vector3.right * 400f, ShipTeam.PlayerTeam);
                SetSceneShipActive(e1, false);
                SetSceneShipActive(e2, false);
                SetSceneShipActive(al, false);
                SetSceneShipActive(ship, false);
                entries.Add(new SailingGame.UI.ShipSelectWindow.Entry
                {
                    title = p.title, note = p.note, player = ship.GetComponent<ShipTeam>(),
                    enemy1 = e1.GetComponent<SailingGame.AI.ShipAI>(), enemy2 = e2.GetComponent<SailingGame.AI.ShipAI>(),
                    ally = al.GetComponent<SailingGame.AI.ShipAI>(),
                });
            }
            battle.waitForShipChoice = true;
            var window = battle.gameObject.AddComponent<SailingGame.UI.ShipSelectWindow>();
            window.ships = entries.ToArray();
            window.battle = battle;
            window.shipCamera = cam;
            window.enemyIndex = entries.Count > 1 ? 1 : 0;
        }

        static void SetSceneShipActive(GameObject ship, bool active)
        {
            ship.SetActive(active);
            PrefabUtility.RecordPrefabInstancePropertyModifications(ship);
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

            // 4 cascades to 1200 m (#265, M15.2): 48 / 144 / 420 / 1200 m; the sails take the sun's shadow from this map
            // (the local per-ship maps are gone)
            SetFloat("m_ShadowDistance", 1200f);
            SetFloat("m_CascadeBorder", 0.5f);
            SetInt("m_ShadowCascadeCount", 4);
            var split4 = so.FindProperty("m_Cascade4Split");
            if (split4 != null) split4.vector3Value = new Vector3(0.04f, 0.12f, 0.35f);
            SetInt("m_MainLightShadowmapResolution", 2048);
            // soft shadows High: Medium (−0.1 ms of GPU) streaked the tree shadows on the slopes (2026-12-10, the user;
            // MECHANICS.md -> M15.2)
            SetInt("m_SoftShadowQuality", 3);
            SetInt("m_HDRColorBufferPrecision", 1);  // 64-bit (32-bit: −0.1 ms of GPU, but colour banding in an overcast sky; M15.6)
            // The GPU Resident Drawer stays off (M15.6, measured 2026-12-10: the main thread +0.25 ms, no fewer draws —
            // the ships' parts are all different meshes and materials)
            SetInt("m_ColorGradingMode", 1);         // HDR
            SetInt("m_ColorGradingLutSize", 64);
            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(urp);
            AssetDatabase.SaveAssetIfDirty(urp);
            Debug.Log($"URP asset '{urp.name}' configured: shadows 3 cascades 1000 m @ 2048, fade from 500 m, soft High, HDR 64-bit, HDR grading.");
        }

        // ------------------------------------------------------------------ sky

        /// <summary>The skybox: SailingGame/Sky shows what WeatherSky bakes (all from globals, the asset never changes).</summary>
        static Material CreateSkyMaterial()
        {
            AssetDatabase.DeleteAsset(SkyMaterialPath);
            var mat = new Material(Shader.Find("SailingGame/Sky"));
            AssetDatabase.CreateAsset(mat, SkyMaterialPath);
            return mat;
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

            // The colour correction (exposure, contrast, saturation, white balance) is the weather's: WeatherPost owns it
            // in its own volume (task D, 2026-12-09), so the neutral grade lives in one place

            var vignette = Add<Vignette>();
            vignette.intensity.Override(0.18f);
            vignette.smoothness.Override(0.4f);

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssets();
            return profile;
        }
    }
}
