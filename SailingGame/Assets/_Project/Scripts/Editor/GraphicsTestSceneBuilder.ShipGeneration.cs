using System.Collections.Generic;
using System.IO;
using SailingGame.Combat;
using SailingGame.Ship;
using SailingGame.Wind;
using UnityEditor;
using UnityEngine;

namespace SailingGame.EditorTools
{
    public static partial class GraphicsTestSceneBuilder
    {
        static void BuildFrigateRig(GameObject ship, ShipHull hull)
        {
            SailRigBuilder.Build(ship, hull, FrigateRudder, helmSpec: FrigateHelm);
            // The model's two capstans have no bars: add them (drumheads measured from the model, mesh space)
            var model = ship.transform.Find("Model");
            var modelFilter = model != null ? model.GetComponentInChildren<MeshFilter>() : null;
            if (modelFilter != null)
                CapstanBarsBuilder.Build(ship, ship.transform.worldToLocalMatrix * modelFilter.transform.localToWorldMatrix,
                    Vector3.forward, FrigateCapstans, "WoodBrown", "Rope_02",
                    "Assets/_Project/Art/Ships/AleksandrFrigate/Generated/CapstanBars.asset");
        }

        static string ShipPath => Profile.modelPath;
        static float ShipDraft => Profile.draft;
        static float ShipFreeboardToDeck => Profile.freeboardToDeck;

        const string WakeComputePath = "Assets/_Project/Shaders/ShipWake.compute";

        const string TrailComputePath = "Assets/_Project/Shaders/ShipTrail.compute";

        const string DropletMaterialPath = "Assets/_Project/Materials/SprayDroplets.mat";

        const string MistMaterialPath = "Assets/_Project/Materials/SprayMist.mat";

        const string SailPolarPath = "Assets/_Project/Data/SailPolar_Frigate.asset";

        const string AimOverlayMaterialPath = "Assets/_Project/Materials/AimOverlay.mat";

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

        // Measured on the imported mesh, transformed into the frigate's ship space.
        static readonly SailRigBuilder.HelmSpec FrigateHelm = new SailRigBuilder.HelmSpec
        {
            wheelAxle = new Vector3(-0.141f, 3.956f, -17.727f),
            tiller = new Vector3(-0.142f, 3.736f, -20.564f),
            aftGunStation = -19.45f,
        };
        // Waves come from this many degrees off the bow

        /// <summary>Generates the ship in an isolated editor scene before it is saved as a prefab.</summary>
        static GameObject BuildShip()
        {
            ShipSurfaceBuilder.PrepareTextures(ShipPath);   // before loading: may reimport the model
            if (Profile.texturesModelPath != null) ShipSurfaceBuilder.PrepareTextures(Profile.texturesModelPath);
            var shipAsset = AssetDatabase.LoadAssetAtPath<GameObject>(ShipPath);
            if (shipAsset == null)
                throw new IOException($"{Profile.name}: Unity could not load the ship model at {ShipPath}.");
            // Physics root with a clean orientation; the imported model (which carries its own
            // Z-up -> Y-up rotation) is a child, so it can be swapped later without touching physics.
            var ship = new GameObject(Profile.name);
            var model = (GameObject)PrefabUtility.InstantiatePrefab(shipAsset);
            model.name = "Model";
            model.transform.SetParent(ship.transform, false);
            var hull = ship.AddComponent<ShipHull>();
            hull.shipClass = Profile.name;   // per-ship tables (ShipLanterns) find the ship by it; copies keep it
            hull.shipOfTheLine = Profile.shipOfTheLine;
            MeasureHull(ship, hull);
            Vector3 bowDir = FindBowDirection(ship, hull);
            hull.bowSign = ship.transform.InverseTransformDirection(bowDir).z >= 0f ? 1f : -1f;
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
            var propulsionPolar = LoadOrCreateSailPolar();
            propulsion.polar = propulsionPolar;
            propulsion.minSteerSpeed = 3f; // stopped head to wind the ship still turns, slowly (~3°/s)
            wake.gravityScale = propulsionPolar.gameSpeedMultiplier * propulsionPolar.gameSpeedMultiplier;
            ShipHitZonesBuilder.Build(ship, hull, Profile.hitZones);   // before the rig is cut out of the model
            var dmg = ship.AddComponent<ShipDamage>();
            dmg.crewMax = Profile.crewMax;
            dmg.hullToughness = Profile.hullToughness;
            dmg.rigToughness = Profile.rigToughness;
            dmg.hullHPMax = Profile.hullHP;
            ship.AddComponent<ShipCrewOrders>();
            ship.AddComponent<ShipFire>();
            if (string.IsNullOrEmpty(Profile.rigPath))
                BuildFrigateRig(ship, hull);
            else
                VictoryRigBuilder.Build(ship, hull, Profile.rigPath, Profile.lodModelPath, Profile.generatedFolder);
            if (ship.GetComponent<ShipSails>() is not ShipSails sails || sails.sails.Length == 0)
                throw new System.InvalidOperationException($"{Profile.name}: rig generation did not produce any sails.");
            // Wood that looks used: baked AO, per-plank variation, wet waterline (after the rig has cut the model up)
            ShipSurfaceBuilder.Build(ship, hull, Profile.generatedFolder, Profile.materialFolder);
            // A ship without decimated copies of its own (no LODGroup) gets Unity's mesh LODs (MECHANICS.md -> M15.4)
            ShipMeshLods.Generate(ship);
            // A ship with decimated copies of her own: the copies made again from LOD0, UV-safe (#73, MECHANICS.md -> M15)
            ShipLodRemesh.Apply(ship, Profile.generatedFolder, true);
            GunLodBuilder.Apply(ship, Profile.generatedFolder);   // the guns' simple meshes for a distance (#275, M15.12)
            ship.GetComponent<ShipMasts>()?.BakeRigging();
            var shipCannons = ship.GetComponent<ShipCannons>();
            if (shipCannons != null)
            {
                shipCannons.ammoTypes = LoadOrCreateAmmo();
                ship.AddComponent<SailingGame.UI.AmmoHud>();
            }
            // Player aiming (mouse on the water); the rig builder has added the guns
            var aimMat = AssetDatabase.LoadAssetAtPath<Material>(AimOverlayMaterialPath);
            ship.AddComponent<ShipAiming>().overlayMaterial = aimMat;
            // The enemy picked by holding the right button (camera focus, range fans) and what the pick shows
            ship.AddComponent<TargetSelector>();
            ship.AddComponent<SailingGame.UI.TargetingHud>();
            var splashes = ship.AddComponent<ShipSplashes>();
            splashes.dropletMaterial = AssetDatabase.LoadAssetAtPath<Material>(DropletMaterialPath);
            splashes.mistMaterial = AssetDatabase.LoadAssetAtPath<Material>(MistMaterialPath);
            var shipTeam = ship.AddComponent<ShipTeam>();
            shipTeam.team = ShipTeam.PlayerTeam;
            shipTeam.nation = Profile.nation;
            return ship;
        }

        static void ConfigureAIShip(GameObject ship)
        {
            Object.DestroyImmediate(ship.GetComponent<ShipAiming>());
            Object.DestroyImmediate(ship.GetComponent<SailingGame.UI.AmmoHud>());
            Object.DestroyImmediate(ship.GetComponent<PlayerShipInput>());
            Object.DestroyImmediate(ship.GetComponent<ShipTrail>());
            Object.DestroyImmediate(ship.GetComponent<ShipWake>());
            ship.GetComponent<ShipHull>().oceanGlobals = false;
            var sails = ship.GetComponent<ShipSails>();
            if (sails != null) sails.startLevel = 0f;
            ship.AddComponent<SailingGame.AI.ShipAI>();
        }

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
            var shell = new List<Vector3>(100000);   // the generated ships' "Hull" part: planking, bulwarks, decks
            foreach (var mf in ship.GetComponentsInChildren<MeshFilter>())
            {
                var mesh = mf.sharedMesh;
                if (mesh == null) continue;
                Matrix4x4 m = root.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                bool isShell = mf.name == "Hull" || (mf.transform.parent != null && mf.transform.parent.name == "Hull");
                foreach (var v in mesh.vertices)
                {
                    var p = m.MultiplyPoint3x4(v);
                    points.Add(p);
                    if (isShell) shell.Add(p);
                }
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
                for (int k = 0; k < levelY.Length; k++)
                {
                    if (Mathf.Abs(p.y - levelY[k]) > band) continue;
                    int idx = i * ShipHull.Levels + k;
                    maskWidths[idx] = Mathf.Max(maskWidths[idx], Mathf.Abs(p.x - cx));
                }
            }
            // Over the deck (MECHANICS.md M8.7): the hull shell's half-width at deck + 0, 1, 2, 3 m, from the "Hull" part
            // only (guns, channels, catheads and carvings stick out past the side). A wide stern above a narrow
            // waterline is then covered: min(waterline, deck) left the aft ~6 m of the quarterdeck unmasked and the
            // sea showed over the stern corners. A level the shell does not reach takes the one below it. Ships
            // without a "Hull" part (Aleksandr) keep min(waterline, deck), as before.
            int A = ShipHull.AboveDeckLevel;
            float shellZMin = float.MaxValue, shellZMax = float.MinValue;
            // Width near the slice itself (within a quarter of the spacing), not over the whole bin: at a fine bow
            // the bin's widest end overshot the stem by ~1 m. A slice with no shell there takes the whole bin
            var near = new float[ShipHull.Slices * ShipHull.AboveDeckCount];
            var whole = new float[ShipHull.Slices * ShipHull.AboveDeckCount];
            foreach (var p in shell)
            {
                if (p.y < deck - band || p.y > deck + ShipHull.AboveDeckCount - 1 + band) continue;
                shellZMin = Mathf.Min(shellZMin, p.z); shellZMax = Mathf.Max(shellZMax, p.z);
                float t = (p.z - mzMin) / Mathf.Max(mzMax - mzMin, 0.01f);
                if (t < 0f || t > 1f) continue;
                float f = t * (ShipHull.Slices - 1);
                int i = Mathf.Clamp(Mathf.RoundToInt(f), 0, ShipHull.Slices - 1);
                bool isNear = Mathf.Abs(f - i) <= 0.25f;
                for (int k = 0; k < ShipHull.AboveDeckCount; k++)
                {
                    if (Mathf.Abs(p.y - (deck + k)) > band) continue;
                    int idx = i * ShipHull.AboveDeckCount + k;
                    float w = Mathf.Abs(p.x - cx);
                    whole[idx] = Mathf.Max(whole[idx], w);
                    if (isNear) near[idx] = Mathf.Max(near[idx], w);
                }
            }
            for (int i = 0; i < ShipHull.Slices; i++)
                for (int k = 0; k < ShipHull.AboveDeckCount; k++)
                {
                    int idx = i * ShipHull.AboveDeckCount + k;
                    maskWidths[i * ShipHull.Levels + A + k] = near[idx] > 0f ? near[idx] : whole[idx];
                }
            for (int i = 0; i < ShipHull.Slices; i++)
            {
                int b = i * ShipHull.Levels;
                if (shell.Count == 0)
                {
                    float old = Mathf.Min(maskWidths[b + 2], maskWidths[b + 3]);
                    for (int k = 0; k < ShipHull.AboveDeckCount; k++) maskWidths[b + A + k] = old;
                    continue;
                }
                for (int k = 1; k < ShipHull.AboveDeckCount; k++)
                    if (maskWidths[b + A + k] <= 0f) maskWidths[b + A + k] = maskWidths[b + A + k - 1];
            }
            hull.maskZMin = mzMin;
            hull.maskZMax = mzMax;
            hull.maskHalfWidths = maskWidths;
            // the over-deck mask ends where the shell does (BHR's stern balcony and carvings reach past the transom)
            bool hasShell = shellZMax > shellZMin;
            hull.maskShellZMin = hasShell ? shellZMin : 0f;
            hull.maskShellZMax = hasShell ? shellZMax : 0f;
            hull.maskTopY = deck + 5f;
            Debug.Log(hasShell
                ? $"[HullMask] {Profile.name}: over the deck from the Hull shell, z {shellZMin:F2}..{shellZMax:F2} (mask {mzMin:F2}..{mzMax:F2}); " +
                  $"end slices 0 / 15 at deck +0 m: {maskWidths[A]:F2} / {maskWidths[(ShipHull.Slices - 1) * ShipHull.Levels + A]:F2}"
                : $"[HullMask] {Profile.name}: no Hull part, over the deck min(waterline, deck) as before");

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
                var mats = r.sharedMaterials;
                var mesh = r.TryGetComponent<MeshFilter>(out var mf) ? mf.sharedMesh : null;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null || !m.name.Contains("FigureHead")) continue;
                    // The figurehead's own submesh, not the whole part: the part carrying it (HullDetails) also holds the
                    // stern's carving, and its middle can lie aft of amidships (Santisima Trinidad, issue #105)
                    Vector3 c = mesh != null && i < mesh.subMeshCount
                        ? r.transform.TransformPoint(mesh.GetSubMesh(i).bounds.center) : r.bounds.center;
                    float z = ship.transform.InverseTransformPoint(c).z;
                    float mid = (hull.zMin + hull.zMax) * 0.5f;
                    return ship.transform.TransformDirection(z < mid ? Vector3.back : Vector3.forward);
                }
            }
            return ship.transform.forward;
        }
    }
}
