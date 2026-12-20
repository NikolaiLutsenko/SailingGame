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
    /// Builds the Stage 0 test scene from scratch: the weather's sky and sun (Weather/WeatherSky, set at runtime), fog,
    /// post-processing, ocean, ship, camera. Also tunes the active URP asset (shadows, HDR).
    /// </summary>
    public static partial class GraphicsTestSceneBuilder
    {
        /// <summary>Which ship the test scene is built around (model, draft, how its rig is made).</summary>
        public class ShipProfile
        {
            public string name, modelPath, generatedFolder, materialFolder, texturesModelPath;
            /// <summary>For the ship choice window (Battle scene).</summary>
            public string title, note;
            /// <summary>The country she sails for (pennants, MECHANICS.md -> M18).</summary>
            public Nation nation = Nation.None;
            public bool shipOfTheLine;   // not a frigate (ShipHull.shipOfTheLine)
            public float draft, freeboardToDeck;
            public float centerOfMassBelowWaterline = 2.6f;   // 2026-12-11: the frigate capsized in storms at 1.8 (M8.6)
            public bool buoyancyFollowsHeel = true;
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
            nation = Nation.Russia,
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
            SailRigBuilder.Build(ship, hull, FrigateRudder, helmSpec: FrigateHelm);
            // The model's two capstans have no bars: add them (drumheads measured from the model, mesh space)
            var model = ship.transform.Find("Model");
            var modelFilter = model != null ? model.GetComponentInChildren<MeshFilter>() : null;
            if (modelFilter != null)
                CapstanBarsBuilder.Build(ship, ship.transform.worldToLocalMatrix * modelFilter.transform.localToWorldMatrix,
                    Vector3.forward, FrigateCapstans, "WoodBrown", "Rope_02",
                    "Assets/_Project/Art/Ships/AleksandrFrigate/Generated/CapstanBars.asset");
        }

        // HMS Victory (Tools/Blender/ShipBuilder): origin at the waterline amidships, keel 6.69 m below it there and 7.02 m
        // at the stern post (historical draft, trim 0.6 m by the stern, 2026-12-12; was the plan's copper line 5.97),
        // quarterdeck/forecastle ~7.6 m above
        const string VictoryFolder = "Assets/_Project/Art/Ships/HMSVictory";
        static readonly ShipProfile Victory = new ShipProfile
        {
            name = "HMSVictory",
            title = "HMS Victory (1765)",
            nation = Nation.England,
            shipOfTheLine = true,
            note = "Британський лінійний корабель 1-го рангу: три гарматні палуби.",
            modelPath = VictoryFolder + "/HMSVictory.gltf",
            generatedFolder = VictoryFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/HMSVictory",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",   // shared textures
            // draft = the lowest point under the WL ("[trim] lowest point" 7.019: the keel at the post). 2026-12-12 (#105):
            // 6.6 / 7.4 -> 5.97 / 8.3 (plan line) -> 7.02 / 7.6 (historical draft, the user; deck 14.27 - WL 6.69)
            draft = 7.02f, freeboardToDeck = 7.6f,
            // ballast and the lower-deck 32-pounders: low in a deep hull, 3.02 m over the keel as before
            // (WL amidships 5.97 -> 6.69: 2.95 -> 3.67)
            centerOfMassBelowWaterline = 3.67f,
            // deep hull: the keel is 3 m below the centre of mass, the push must follow the heel or she lies down in a turn
            buoyancyFollowsHeel = true,
            // Complement of a first-rate 100-gun ship: ~850 (821 aboard at Trafalgar, 1805)
            crewMax = 850,
            // Sides ~60 cm of oak at the lower gun deck, masts ~1 m thick at the deck: far tougher than a frigate
            hullToughness = 1.6f, rigToughness = 1.5f,
            // A first-rate: three gun decks of heavy frames, ~3x a frigate
            hullHP = 3400f,   // 2026-12-11 (v30): 3000 -> 3400, Trinidad won 41:18 (the user: ~35:25, by the hull)
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, VictoryFolder + "/HMSVictory.rig.json",
                                                               VictoryFolder + "/HMSVictory_LOD.gltf", VictoryFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "HullBlack", "HullOchre", "Copper" }, maxAboveDeck = 3f },
        };

        // Santisima Trinidad (Tools/Blender/ShipBuilder, ShipProjects/Santisima_Trinidad): four gun decks; origin at the
        // drawn waterline (sheets 5/6: 6.95 m at the stem, 7.60 m at the post, the model turned 0.66 deg by the stern;
        // 7.27 m amidships), the top (4th) deck 14.26 m above the keel amidships (issue #105, MECHANICS.md M13.6)
        const string TrinidadFolder = "Assets/_Project/Art/Ships/SantisimaTrinidad";
        static readonly ShipProfile Trinidad = new ShipProfile
        {
            name = "SantisimaTrinidad",
            title = "Santísima Trinidad (1769)",
            nation = Nation.Spain,
            shipOfTheLine = true,
            note = "Іспанський велетень: чотири гарматні палуби, найбільший корабель свого часу.",
            modelPath = TrinidadFolder + "/SantisimaTrinidad.gltf",
            generatedFolder = TrinidadFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/SantisimaTrinidad",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",   // shared textures
            // draft = the lowest point under the WL ([trim] 7.599: the keel at the post); was 7.8 level (2026-12-12, #105)
            draft = 7.6f, freeboardToDeck = 6.9f,   // 4th deck 14.26 - WL 7.27, less the camber at the side (was 6.2)
            // four batteries of heavy guns and the ballast of a deeper, wider hull than Victory's; 0.54 x the draught
            // amidships as before (4.2 / 7.8): 3.9 now that she floats at 7.27 amidships (proposal, #105)
            centerOfMassBelowWaterline = 3.9f,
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

        // Bon Homme Richard (Tools/Blender/ShipBuilder, ShipProjects/Bon_Homme_Richard): John Paul Jones's frigate, 1779, a
        // converted French East Indiaman; origin at the waterline. Since 2026-12-12 night a LOW frigate silhouette after the
        // user's references (MECHANICS.md M13.8): low solid bulwark + open rail, open waist. Since 2026-12-15 (issue #191)
        // the waterline is the plan's again: keel 5.44 m under it (was 4.84: WL 6.72 over the keel, the underwater body
        // x 0.72). 42 guns: 28 12-pdrs (the waist ones open), eight 9-pdrs on the forecastle and quarterdeck, six 18-pdrs
        // low aft (back with the plan's waterline: sills 1.74 m over the water)
        const string RichardFolder = "Assets/_Project/Art/Ships/BonHommeRichard";
        static readonly ShipProfile Richard = new ShipProfile
        {
            name = "BonHommeRichard",
            title = "Bon Homme Richard (1779)",
            nation = Nation.USA,
            note = "Американський фрегат Джона Пола Джонса: колишній індіамен, 42 гармати, 380 людей.",
            modelPath = RichardFolder + "/BonHommeRichard.gltf",
            generatedFolder = RichardFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/BonHommeRichard",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",   // shared textures
            // draft = the lowest point under the waterline: 4.84 -> 5.44 m (2026-12-15, #191: the plan's waterline, the
            // keel as drawn; 2026-12-12 night: 6.40 -> 4.84, WL 6.72 and the underwater body x 0.72); deck = the top deck
            // (forecastle, gangways, quarterdeck) 9.8-10.9 m over the keel: 3.1 -> 4.38 m over the WL amidships
            draft = 5.44f, freeboardToDeck = 4.38f,
            // the same share of the draft as before (0.62): 3.0 -> 3.37 m (proposal)
            centerOfMassBelowWaterline = 3.37f,
            buoyancyFollowsHeel = true,
            // Complement at Flamborough Head (1779): ~380 (Wikipedia)
            crewMax = 380,
            // An old merchant hull of ~1000 t (Victory ~3500 t): stouter than the light rowing frigate, far below a
            // first-rate; her timbers were old and weak (she sank after the battle), so the hull is not much tougher than
            // the frigate's per hit
            hullToughness = 1.2f, rigToughness = 1.2f,
            hullHP = 1800f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, RichardFolder + "/BonHommeRichard.rig.json",
                                                               RichardFolder + "/BonHommeRichard_LOD.gltf", RichardFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "HullBlack", "HullOchre", "BottomWood", "HullWhite" }, maxAboveDeck = 3f },   // HullOchre = the white strake (2026-12-12)
        };

        // HMS Ajax (Tools/Blender/ShipBuilder, ShipProjects/HMS_Ajax): the Euromodel kit's "Fregata inglese AIAX", 1765
        // version - a frigate of one covered battery (the historical Ajax of 1767 was a 74, see the project NOTES.md);
        // origin at the waterline amidships; the model is turned by the drawn drag (0.64 deg, stern down, MECHANICS.md
        // M13.9): keel 4.81 m under the water aft, 4.37 m forward, the upper deck ~7.9 m above the keel. 38 guns: 26 12-pdrs on
        // the battery deck, eight 4-pdrs on the quarterdeck and four on the forecastle
        const string AjaxFolder = "Assets/_Project/Art/Ships/HMSAjax";
        static readonly ShipProfile Ajax = new ShipProfile
        {
            name = "HMSAjax",
            title = "HMS Ajax (1765)",
            nation = Nation.England,
            note = "Британський фрегат: одна батарейна палуба 12-фунтових гармат, 38 гармат, 260 людей.",
            modelPath = AjaxFolder + "/HMSAjax.gltf",
            generatedFolder = AjaxFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/HMSAjax",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",   // shared textures
            // draft = the deepest point (the keel at the stern post, "[trim] lowest point" of build_ship.py): the
            // waterline is measured from there, so the drawn waterline lies level at the origin
            draft = 4.81f, freeboardToDeck = 3.2f,
            // one battery of 12-pdrs and the ballast: Victory's 3.6 m scaled by the draft (4.66 / 6.6)
            centerOfMassBelowWaterline = 2.55f,
            buoyancyFollowsHeel = true,
            // Complement of a 32-36 gun 12-pdr frigate of the 1760s: 220-260 (proposal: 260 for 38 guns)
            crewMax = 260,
            // A ~700 t frigate (Victory ~3500 t, Bon Homme Richard ~1000 t): a little stouter than the light Aleksandr
            hullToughness = 1.15f, rigToughness = 1.15f,
            hullHP = 1400f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, AjaxFolder + "/HMSAjax.rig.json",
                                                               AjaxFolder + "/HMSAjax_LOD.gltf", AjaxFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "HullBlack", "HullOchre", "BottomWood", "HullWhite" }, maxAboveDeck = 3f },
        };

        // HMS Victory V2 (#268, Tools/Blender/ShipBuilder/import_victory_v2.py, ShipProjects/HMS_Victory_V2): a finished model of
        // the same ship, cut into the nodes of our rig; origin at the waterline amidships, the keel 7.02 m below it. The user,
        // 2026-12-19: the numbers of HMS Victory; only the deck's height is the model's own
        const string VictoryV2Folder = "Assets/_Project/Art/Ships/HMSVictoryV2";
        static readonly ShipProfile VictoryV2 = new ShipProfile
        {
            name = "HMSVictoryV2",
            title = "HMS Victory V2 (1765)",
            nation = Nation.England,
            shipOfTheLine = true,
            note = "Британський лінійний корабель 1-го рангу: інша модель, ті самі характеристики.",
            modelPath = VictoryV2Folder + "/HMSVictoryV2.gltf",
            generatedFolder = VictoryV2Folder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/HMSVictoryV2",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",   // shared textures
            draft = 7.02f, freeboardToDeck = 8f,
            centerOfMassBelowWaterline = 3.67f,
            buoyancyFollowsHeel = true,
            crewMax = 850,
            hullToughness = 1.6f, rigToughness = 1.5f,
            hullHP = 3400f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, VictoryV2Folder + "/HMSVictoryV2.rig.json",
                                                               VictoryV2Folder + "/HMSVictoryV2_LOD.gltf", VictoryV2Folder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "V2_Side", "V2_Board" }, maxAboveDeck = 3f },
        };

        // Santisima Trinidad 2 (#270, Tools/Blender/ShipBuilder/import_santisima_2.py, ShipProjects/Santisima_Trinidad_2): a
        // finished model of the same ship, cut into the nodes of our rig; origin at the waterline amidships, the keel 7.6 m
        // below it. The user, 2026-12-20: the numbers of our Trinidad, but every gun of the model (138); the deck's height
        // is the model's own
        const string Trinidad2Folder = "Assets/_Project/Art/Ships/SantisimaTrinidad2";
        static readonly ShipProfile Trinidad2 = new ShipProfile
        {
            name = "SantisimaTrinidad2",
            title = "Santísima Trinidad 2 (1769)",
            nation = Nation.Spain,
            shipOfTheLine = true,
            note = "Іспанський велетень: інша модель, ті самі характеристики, 138 гармат.",
            modelPath = Trinidad2Folder + "/SantisimaTrinidad2.gltf",
            generatedFolder = Trinidad2Folder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/SantisimaTrinidad2",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",   // shared textures
            draft = 7.6f, freeboardToDeck = 7.65f,
            centerOfMassBelowWaterline = 3.9f,
            buoyancyFollowsHeel = true,
            crewMax = 1050,
            hullToughness = 1.7f, rigToughness = 1.5f,
            hullHP = 3600f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, Trinidad2Folder + "/SantisimaTrinidad2.rig.json",
                                                               Trinidad2Folder + "/SantisimaTrinidad2_LOD.gltf", Trinidad2Folder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "T2_Side" }, maxAboveDeck = 3f },
        };

        // HMS Implacable (#273, Tools/Blender/ShipBuilder/import_implacable.py, ShipProjects/HMS_Implacable): a finished model cut into
        // the nodes of our rig; origin at the waterline amidships, the keel 7.0 m below it. 90 guns in the model's places, the
        // meshes our old Victory's. The numbers are the user's choice (2026-12-20): a two-decker between Bon Homme Richard and Victory
        const string ImplacableFolder = "Assets/_Project/Art/Ships/HMSImplacable";
        static readonly ShipProfile Implacable = new ShipProfile
        {
            name = "HMSImplacable",
            title = "HMS Implacable (1805)",
            nation = Nation.England,
            shipOfTheLine = true,
            note = "Британський двопалубний лінійний корабель: 90 гармат, 670 людей.",
            modelPath = ImplacableFolder + "/HMSImplacable.gltf",
            generatedFolder = ImplacableFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/HMSImplacable",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",   // shared textures
            draft = 7f, freeboardToDeck = 5.42f,
            centerOfMassBelowWaterline = 3.65f,   // Victory's share of the draught (3.67 / 7.02)
            buoyancyFollowsHeel = true,
            crewMax = 670,
            hullToughness = 1.45f, rigToughness = 1.4f,
            hullHP = 2700f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, ImplacableFolder + "/HMSImplacable.rig.json",
                                                               ImplacableFolder + "/HMSImplacable_LOD.gltf", ImplacableFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "IM_Side" }, maxAboveDeck = 3f },
        };

        // HMS Agamemnon (#276, Tools/Blender/ShipBuilder/import_agamemnon.py, ShipProjects/HMS_Agamemnon): a finished model cut into
        // the nodes of our rig; origin at the waterline amidships, the keel 5.7 m below it. 64 guns in the model's places, the
        // meshes our old Victory's. The numbers are the user's choice (2026-12-20): between Bon Homme Richard and HMS Implacable
        const string AgamemnonFolder = "Assets/_Project/Art/Ships/HMSAgamemnon";
        static readonly ShipProfile Agamemnon = new ShipProfile
        {
            name = "HMSAgamemnon",
            title = "HMS Agamemnon (1781)",
            nation = Nation.England,
            shipOfTheLine = true,
            note = "Британський двопалубний лінійний корабель: 64 гармати, 500 людей.",
            modelPath = AgamemnonFolder + "/HMSAgamemnon.gltf",
            generatedFolder = AgamemnonFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/HMSAgamemnon",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",   // shared textures
            draft = 5.7f, freeboardToDeck = 6.1f,
            centerOfMassBelowWaterline = 2.98f,   // Victory's share of the draught (3.67 / 7.02)
            buoyancyFollowsHeel = true,
            crewMax = 500,
            hullToughness = 1.35f, rigToughness = 1.3f,
            hullHP = 2200f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, AgamemnonFolder + "/HMSAgamemnon.rig.json",
                                                               AgamemnonFolder + "/HMSAgamemnon_LOD.gltf", AgamemnonFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "AG_Side" }, maxAboveDeck = 3f },
        };

        // Admiraal de Ruyter (#277, Tools/Blender/ShipBuilder/import_ruyter.py, ShipProjects/Admiraal_de_Ruyter): a finished model cut
        // into the nodes of our rig; origin at the waterline amidships, the keel 5.8 m below it. 78 guns in the model's places, the
        // meshes our old Victory's. The numbers are the user's choice (2026-12-20): between HMS Agamemnon and HMS Implacable
        const string RuyterFolder = "Assets/_Project/Art/Ships/AdmiraalDeRuyter";
        static readonly ShipProfile Ruyter = new ShipProfile
        {
            name = "AdmiraalDeRuyter",
            title = "Admiraal de Ruyter (1808)",
            nation = Nation.Netherlands,
            shipOfTheLine = true,
            note = "Нідерландський двопалубний лінійний корабель: 78 гармат, 580 людей.",
            modelPath = RuyterFolder + "/AdmiraalDeRuyter.gltf",
            generatedFolder = RuyterFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/AdmiraalDeRuyter",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",   // shared textures
            draft = 5.8f, freeboardToDeck = 6.17f,
            centerOfMassBelowWaterline = 3.03f,   // Victory's share of the draught (3.67 / 7.02)
            buoyancyFollowsHeel = true,
            crewMax = 580,
            hullToughness = 1.4f, rigToughness = 1.35f,
            hullHP = 2450f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, RuyterFolder + "/AdmiraalDeRuyter.rig.json",
                                                               RuyterFolder + "/AdmiraalDeRuyter_LOD.gltf", RuyterFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "RU_Side" }, maxAboveDeck = 3f },
        };

        // Bucentaure (#278, Tools/Blender/ShipBuilder/import_bucentaure.py, ShipProjects/Bucentaure): a finished model, enlarged 1.085
        // times to the ship's breadth and cut into the nodes of our rig; origin at the waterline amidships, the keel 6.5 m below it. 88
        // guns in the model's places, the meshes our old Victory's. The numbers are the user's choice (2026-12-20): between HMS
        // Implacable and HMS Victory
        const string BucentaureFolder = "Assets/_Project/Art/Ships/Bucentaure";
        static readonly ShipProfile Bucentaure = new ShipProfile
        {
            name = "Bucentaure",
            title = "Bucentaure (1803)",
            nation = Nation.France,
            shipOfTheLine = true,
            note = "Французький двопалубний лінійний корабель: 88 гармат, 750 людей.",
            modelPath = BucentaureFolder + "/Bucentaure.gltf",
            generatedFolder = BucentaureFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/Bucentaure",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",   // shared textures
            draft = 6.5f, freeboardToDeck = 6.02f,
            centerOfMassBelowWaterline = 3.4f,   // Victory's share of the draught (3.67 / 7.02)
            buoyancyFollowsHeel = true,
            crewMax = 750,
            hullToughness = 1.5f, rigToughness = 1.45f,
            hullHP = 2950f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, BucentaureFolder + "/Bucentaure.rig.json",
                                                               BucentaureFolder + "/Bucentaure_LOD.gltf", BucentaureFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "BU_Side" }, maxAboveDeck = 3f },
        };

        // HMS Pandora (#282, Tools/Blender/ShipBuilder/import_pandora.py, ShipProjects/HMS_Pandora): a finished model cut into the
        // nodes of our rig; origin at the waterline amidships, the keel 4.1 m below it. 30 guns in the model's places, the meshes our old
        // Victory's. The numbers are provisional, the user has yet to settle them
        const string PandoraFolder = "Assets/_Project/Art/Ships/HMSPandora";
        static readonly ShipProfile Pandora = new ShipProfile
        {
            name = "HMSPandora",
            title = "HMS Pandora (1779)",
            nation = Nation.England,
            note = "Малий англійський фрегат, 30 легких гармат на одній палубі й квартердеку. Найлегший із фрегатів: слабкий корпус, мала команда.",
            modelPath = PandoraFolder + "/HMSPandora.gltf",
            generatedFolder = PandoraFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/HMSPandora",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",
            draft = 4.1f, freeboardToDeck = 1.91f,
            centerOfMassBelowWaterline = 2.15f,   // Victory's share of the draught (3.67 / 7.02)
            buoyancyFollowsHeel = true,
            crewMax = 160,
            hullToughness = 1.05f, rigToughness = 1.05f,
            hullHP = 1100f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, PandoraFolder + "/HMSPandora.rig.json",
                                                               PandoraFolder + "/HMSPandora_LOD.gltf", PandoraFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "PA_Side" }, maxAboveDeck = 3f },
        };

        // HMS Leopard (#283, Tools/Blender/ShipBuilder/import_leopard.py, ShipProjects/HMS_Leopard): a finished model cut into the nodes
        // of our rig; origin at the waterline amidships, the keel 5.3 m below it. 50 guns in the model's ports, the meshes our old
        // Victory's. The numbers are provisional, the user has yet to settle them
        const string LeopardFolder = "Assets/_Project/Art/Ships/HMSLeopard";
        static readonly ShipProfile Leopard = new ShipProfile
        {
            name = "HMSLeopard",
            title = "HMS Leopard (1790)",
            nation = Nation.England,
            shipOfTheLine = true,
            note = "Англійський двопалубник на 50 гармат. Найменший серед лінійних: сильніший за фрегат бортом, слабший за 64-гарматні.",
            modelPath = LeopardFolder + "/HMSLeopard.gltf",
            generatedFolder = LeopardFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/HMSLeopard",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",
            draft = 5.3f, freeboardToDeck = 5.107f,
            centerOfMassBelowWaterline = 2.77f,   // Victory's share of the draught (3.67 / 7.02)
            buoyancyFollowsHeel = true,
            crewMax = 350,
            hullToughness = 1.25f, rigToughness = 1.2f,
            hullHP = 1950f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, LeopardFolder + "/HMSLeopard.rig.json",
                                                               LeopardFolder + "/HMSLeopard_LOD.gltf", LeopardFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "LE_Side" }, maxAboveDeck = 3f },
        };

        // USS Constitution (#284, Tools/Blender/ShipBuilder/import_constitution.py, ShipProjects/USS_Constitution): a finished model cut into the
        // nodes of our rig; origin at the waterline amidships, the keel 7.0 m below it. 54 guns in the model's places, the meshes our
        // old Victory's. The numbers are provisional, the user has yet to settle them
        const string ConstitutionFolder = "Assets/_Project/Art/Ships/USSConstitution";
        static readonly ShipProfile Constitution = new ShipProfile
        {
            name = "USSConstitution",
            title = "USS Constitution (1798)",
            nation = Nation.USA,
            note = "Важкий американський фрегат: 54 гармати й товстий дубовий борт. Найсильніший із фрегатів, але з лінійними борт до борту не стоїть.",
            modelPath = ConstitutionFolder + "/USSConstitution.gltf",
            generatedFolder = ConstitutionFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/USSConstitution",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",
            draft = 7.0f, freeboardToDeck = 2.997f,
            centerOfMassBelowWaterline = 3.66f,   // Victory's share of the draught (3.67 / 7.02)
            buoyancyFollowsHeel = true,
            crewMax = 450,
            hullToughness = 1.35f, rigToughness = 1.3f,
            hullHP = 2100f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, ConstitutionFolder + "/USSConstitution.rig.json",
                                                               ConstitutionFolder + "/USSConstitution_LOD.gltf", ConstitutionFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "UC_Side" }, maxAboveDeck = 3f },
        };

        // Ingermanland (#285, Tools/Blender/ShipBuilder/import_ingermanland.py, ShipProjects/Ingermanland): a finished model cut into the
        // nodes of our rig; origin at the waterline amidships, the keel 5.6 m below it. 64 guns in the model's places, the meshes our
        // old Victory's. The numbers are provisional, the user has yet to settle them
        const string IngermanlandFolder = "Assets/_Project/Art/Ships/Ingermanland";
        static readonly ShipProfile Ingermanland = new ShipProfile
        {
            name = "Ingermanland",
            title = "Ingermanland (1715)",
            nation = Nation.Russia,
            shipOfTheLine = true,
            note = "Флагман Петра I: 64 гармати на двох палубах. Менший за пізніші лінійні кораблі, зате сидить неглибоко.",
            modelPath = IngermanlandFolder + "/Ingermanland.gltf",
            generatedFolder = IngermanlandFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/Ingermanland",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",
            draft = 5.6f, freeboardToDeck = 2.995f,
            centerOfMassBelowWaterline = 2.93f,   // Victory's share of the draught (3.67 / 7.02)
            buoyancyFollowsHeel = true,
            crewMax = 470,
            hullToughness = 1.35f, rigToughness = 1.3f,
            hullHP = 2200f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, IngermanlandFolder + "/Ingermanland.rig.json",
                                                               IngermanlandFolder + "/Ingermanland_LOD.gltf", IngermanlandFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "IN_Side" }, maxAboveDeck = 3f },
        };

        // the Dutch ship (#286, Tools/Blender/ShipBuilder/import_dutch.py, ShipProjects/Dutch_Ship): a finished model cut into the
        // nodes of our rig; origin at the waterline amidships, the keel 4.06 m below it (1.4 times the model: its doors are 1.25 m high). 26 guns in the model's ports, which were
        // shut; the meshes our old Victory's. The numbers are provisional, the user has yet to settle them
        const string DutchShipFolder = "Assets/_Project/Art/Ships/DutchShip";
        static readonly ShipProfile DutchShip = new ShipProfile
        {
            name = "DutchShip",
            title = "Dutch Ship (17th century)",
            nation = Nation.Netherlands,
            note = "Озброєний голландський торговець XVII століття: 26 легких гармат, висока корма й латинська бізань.",
            modelPath = DutchShipFolder + "/DutchShip.gltf",
            generatedFolder = DutchShipFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/DutchShip",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",
            draft = 4.06f, freeboardToDeck = 2.678f,
            centerOfMassBelowWaterline = 2.12f,   // Victory's share of the draught (3.67 / 7.02)
            buoyancyFollowsHeel = true,
            crewMax = 150,
            hullToughness = 1.05f, rigToughness = 1.0f,
            hullHP = 1150f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, DutchShipFolder + "/DutchShip.rig.json",
                                                               DutchShipFolder + "/DutchShip_LOD.gltf", DutchShipFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "DU_Side" }, maxAboveDeck = 3f },
        };

        // the Dutch pinnace (#287, Tools/Blender/ShipBuilder/import_pinnace.py, ShipProjects/Pinnace): a finished model cut into the
        // nodes of our rig; origin at the waterline amidships, the keel 4.29 m below it (1.3 times the model: its doors are 1.36 m high). 32 guns in the model's ports, which were
        // shut, and in the rails' openings; the meshes our old Victory's. The numbers are provisional, the user has yet to settle them
        const string PinnaceFolder = "Assets/_Project/Art/Ships/Pinnace";
        static readonly ShipProfile Pinnace = new ShipProfile
        {
            name = "Pinnace",
            title = "Dutch Pinnace (c. 1700)",
            nation = Nation.Netherlands,
            note = "Голландський пінас: 32 гармати, половина з них легкі, на відкритих палубах. Прямі вітрила на всіх трьох щоглах.",
            modelPath = PinnaceFolder + "/Pinnace.gltf",
            generatedFolder = PinnaceFolder + "/Generated",
            materialFolder = "Assets/_Project/Materials/Ships/Pinnace",
            texturesModelPath = "Assets/_Project/Art/Ships/AleksandrFrigate/AleksandrFrigate.gltf",
            draft = 4.29f, freeboardToDeck = 2.716f,
            centerOfMassBelowWaterline = 2.24f,   // Victory's share of the draught (3.67 / 7.02)
            buoyancyFollowsHeel = true,
            crewMax = 170,
            hullToughness = 1.1f, rigToughness = 1.05f,
            hullHP = 1300f,
            buildRig = (ship, hull) => VictoryRigBuilder.Build(ship, hull, PinnaceFolder + "/Pinnace.rig.json",
                                                               PinnaceFolder + "/Pinnace_LOD.gltf", PinnaceFolder + "/Generated"),
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "PN_Side" }, maxAboveDeck = 3f },
        };

        static ShipProfile Profile = Frigate;
        /// <summary>Every ship of the game, in the order of the choice window; the first one is the default.</summary>
        static ShipProfile[] AllShips => new[] { Frigate, Victory, Trinidad, Richard, Ajax, VictoryV2, Trinidad2, Implacable, Agamemnon, Ruyter, Bucentaure, Pandora, Leopard, Constitution, Ingermanland, DutchShip, Pinnace };   // (the old Victory and Trinidad first: the arena takes the first title with its word)
        public const string GameScenePath = "Assets/_Project/Scenes/Game.unity";
        /// <summary>Aim overlay and spray materials: made once per scene build (every ship refers to the same ones).</summary>
        static bool sharedMaterialsMade;
        public static string ScenePath => GameScenePath;
        static string ShipPath => Profile.modelPath;
        static float ShipDraft => Profile.draft;
        static float ShipFreeboardToDeck => Profile.freeboardToDeck;
        const string OceanMaterialPath = "Assets/_Project/Materials/Ocean.mat";
        const string SkyMaterialPath = "Assets/_Project/Materials/Sky.mat";
        const string PostProfilePath = "Assets/_Project/Settings/GraphicsTestPost.asset";
        const string OceanComputePath = "Assets/_Project/Shaders/OceanFFT.compute";
        const string WakeComputePath = "Assets/_Project/Shaders/ShipWake.compute";
        const string TrailComputePath = "Assets/_Project/Shaders/ShipTrail.compute";
        const string DropletMaterialPath = "Assets/_Project/Materials/SprayDroplets.mat";
        const string MistMaterialPath = "Assets/_Project/Materials/SprayMist.mat";
        const string SailPolarPath = "Assets/_Project/Data/SailPolar_Frigate.asset";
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

        // Measured on the imported mesh, transformed into the frigate's ship space.
        static readonly SailRigBuilder.HelmSpec FrigateHelm = new SailRigBuilder.HelmSpec
        {
            wheelAxle = new Vector3(-0.141f, 3.956f, -17.727f),
            tiller = new Vector3(-0.142f, 3.736f, -20.564f),
            aftGunStation = -19.45f,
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
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        /// <param name="ask">false: no dialogs (automated runs: ShipViewCapture)</param>
        public static void Create(bool ask) => Create(ask, null);

        static void Create(bool ask, System.Action<UnityEngine.SceneManagement.Scene> beforeSave)
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogWarning("Stop Play mode first, then create the scene.");
                return;
            }
            Profile = AllShips[0];               // the scene is built around the first ship; the others join it
            BotKnowledgeBuilder.Rebuild(true);   // the AI starts from everyone's battles
            sharedMaterialsMade = false;
            if (ask && !SaveOtherModifiedScenes()) return;
            if (ask && File.Exists(ScenePath) &&
                !EditorUtility.DisplayDialog("Game Scene",
                    "Scene already exists. Recreate it from scratch?", "Recreate", "Cancel"))
                return;

            var oceanShader = Shader.Find("SailingGame/Ocean");
            if (oceanShader == null)
            {
                if (!ask) throw new System.InvalidOperationException("Shader 'SailingGame/Ocean' not found.");
                EditorUtility.DisplayDialog("Graphics Test Scene", "Shader 'SailingGame/Ocean' not found.", "OK");
                return;
            }

            File.Delete(SceneCachePath);
            ConfigureRenderPipeline();

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            try { Fill(scene, oceanShader, beforeSave); }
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

        static void Fill(UnityEngine.SceneManagement.Scene scene, Shader oceanShader,
            System.Action<UnityEngine.SceneManagement.Scene> beforeSave)
        {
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

            // --- Ocean ---
            // Always recreate the material so it picks up the shader's current defaults
            AssetDatabase.DeleteAsset(OceanMaterialPath);
            var oceanMat = new Material(oceanShader);
            AssetDatabase.CreateAsset(oceanMat, OceanMaterialPath);

            var ocean = new GameObject("Ocean");
            var fft = ocean.AddComponent<OceanFFT>();
            fft.compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(OceanComputePath);
            if (fft.compute == null) Debug.LogError($"Ocean compute shader not found at {OceanComputePath}");
            fft.heightScale = 0.85f;   // 2026-12-07: waves 15% lower
            fft.windSpeed = WindSpeed; // fresh breeze: ~1 m waves, right for a low-freeboard rowing frigate
            ocean.AddComponent<OceanSurface>();
            var oceanRenderer = ocean.GetComponent<MeshRenderer>();
            oceanRenderer.sharedMaterial = oceanMat;
            oceanRenderer.shadowCastingMode = ShadowCastingMode.Off;

            // --- Islands: a new map each battle, placed around the ships (World/IslandMap, MECHANICS.md M19) ---
            const string TerrainMaterialPath = "Assets/_Project/Materials/IslandTerrain.mat";
            AssetDatabase.DeleteAsset(TerrainMaterialPath);
            var islandsGo = new GameObject("Islands");
            var islandMap = islandsGo.AddComponent<SailingGame.World.IslandMap>();
            var terrainShader = Shader.Find("Universal Render Pipeline/Terrain/Lit");
            if (terrainShader != null)
            {
                // Instancing variants on: the terrain is drawn instanced (IslandMap: drawInstanced) and the project strips
                // instancing variants no material uses — without this the build drew the land flat at the sea floor,
                // only the water's shallow colour showed where the islands were (2026-12-09)
                var terrainMat = new Material(terrainShader) { enableInstancing = true };
                // The slopes' light from the terrain's own normal map, per pixel: the inspector sets this keyword from
                // _EnableInstancedPerPixelNormal, a material made by script did not get it (2026-12-09, the user: "the
                // sunny and the shaded side of a high island are exactly the same colour")
                terrainMat.SetFloat("_EnableInstancedPerPixelNormal", 1f);
                terrainMat.EnableKeyword("_TERRAIN_INSTANCED_PERPIXEL_NORMAL");
                AssetDatabase.CreateAsset(terrainMat, TerrainMaterialPath);
                islandMap.terrainMaterial = terrainMat;
            }
            else Debug.LogWarning("Shader 'Universal Render Pipeline/Terrain/Lit' not found: the islands use Unity's default terrain material");
            // Textures, terrain layers, trees, bushes and rocks (MECHANICS.md M19.6)
            IslandArtBuilder.Setup(islandsGo, islandMap, islandMap.terrainMaterial);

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
            // Weather: what each battle's wind comes from (Data/Weather)
            windGo.AddComponent<SailingGame.Weather.WeatherSystem>().database = WeatherDataBuilder.Rebuild();
            // The weather's sky and light (inactive while its fields are set: it bakes as soon as it is enabled)
            var skyGo = new GameObject("Sky");
            skyGo.SetActive(false);
            var weatherSky = skyGo.AddComponent<SailingGame.Weather.WeatherSky>();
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
            if (ship != null && battle != null)
                BuildShipChoice(ship, battle, bowDir, shipCamera, beforeSave != null);

            beforeSave?.Invoke(scene);
            if (!EditorSceneManager.SaveScene(scene, ScenePath))
                throw new System.IO.IOException($"Could not save {ScenePath}");
            // the only scene of the game: File → Build uses it too
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
            Selection.activeGameObject = ocean;
            Debug.Log($"Game scene created: {ScenePath}. {weatherSky.Summary}");
        }

        /// <summary>One ship of <see cref="Profile"/>, finished for the player (physics, rig, guns, damage, HUD): the
        /// test scene's ship, and in the Battle scene every ship one can choose. fft: the ocean whose waves are turned
        /// to come from ~60° off this ship's bow (null: leave them).</summary>
        static GameObject BuildShip(OceanFFT fft, ref Vector3 bowDir, ref SailPolar propulsionPolar, bool reuseLods = false)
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
            hull.shipClass = Profile.name;   // per-ship tables (ShipLanterns) find the ship by it; copies keep it
            hull.shipOfTheLine = Profile.shipOfTheLine;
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
            ship.AddComponent<ShipFire>();
            Profile.buildRig(ship, hull);
            // Wood that looks used: baked AO, per-plank variation, wet waterline (after the rig has cut the model up)
            ShipSurfaceBuilder.Build(ship, hull, Profile.generatedFolder, Profile.materialFolder);
            // A ship without decimated copies of its own (no LODGroup) gets Unity's mesh LODs (MECHANICS.md -> M15.4)
            ShipMeshLods.Generate(ship);
            // A ship with decimated copies of her own: the copies made again from LOD0, UV-safe (#73, MECHANICS.md -> M15)
            ShipLodRemesh.Apply(ship, Profile.generatedFolder, reuseLods);
            GunLodBuilder.Apply(ship, Profile.generatedFolder);   // the guns' simple meshes for a distance (#275, M15.12)
            ship.GetComponent<ShipMasts>()?.BakeRigging();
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
            var shipTeam = ship.AddComponent<ShipTeam>();
            shipTeam.team = ShipTeam.PlayerTeam;
            shipTeam.nation = Profile.nation;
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
        static GameObject CreateTargetDummy(GameObject player, Vector3 bowDir)
        {
            Vector3 starboard = Vector3.Cross(Vector3.up, bowDir).normalized;
            var dummy = CreateAIShip(player, "TargetFrigate", player.transform.position + starboard * DummyDistance, 1);
            dummy.GetComponent<SailingGame.AI.ShipAI>().passive = true;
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
                                    ShipCamera cam, bool validateReferences)
        {
            var references = validateReferences ? new SceneAssetReferences() : null;
            if (references != null)
                foreach (var root in firstShip.scene.GetRootGameObjects()) references.Capture(root);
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
                if (references != null)
                    foreach (var instance in new[] { ship, e1, e2, al }) references.Capture(instance);
            }
            references?.Validate();
            Profile = first;
            battle.waitForShipChoice = true;
            var window = battle.gameObject.AddComponent<SailingGame.UI.ShipSelectWindow>();
            window.ships = entries.ToArray();
            window.battle = battle;
            window.shipCamera = cam;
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
