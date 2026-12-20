using SailingGame.Ship;

namespace SailingGame.EditorTools
{
    public static partial class GraphicsTestSceneBuilder
    {
        /// <summary>Which ship the test scene is built around (model, draft, how its rig is made).</summary>
        [System.Serializable]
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
            public string rigPath, lodModelPath;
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
            rigPath = RichardFolder + "/BonHommeRichard.rig.json",
            lodModelPath = RichardFolder + "/BonHommeRichard_LOD.gltf",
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
            rigPath = AjaxFolder + "/HMSAjax.rig.json",
            lodModelPath = AjaxFolder + "/HMSAjax_LOD.gltf",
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
            rigPath = VictoryV2Folder + "/HMSVictoryV2.rig.json",
            lodModelPath = VictoryV2Folder + "/HMSVictoryV2_LOD.gltf",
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
            rigPath = Trinidad2Folder + "/SantisimaTrinidad2.rig.json",
            lodModelPath = Trinidad2Folder + "/SantisimaTrinidad2_LOD.gltf",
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
            rigPath = ImplacableFolder + "/HMSImplacable.rig.json",
            lodModelPath = ImplacableFolder + "/HMSImplacable_LOD.gltf",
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
            rigPath = AgamemnonFolder + "/HMSAgamemnon.rig.json",
            lodModelPath = AgamemnonFolder + "/HMSAgamemnon_LOD.gltf",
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
            rigPath = RuyterFolder + "/AdmiraalDeRuyter.rig.json",
            lodModelPath = RuyterFolder + "/AdmiraalDeRuyter_LOD.gltf",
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
            rigPath = BucentaureFolder + "/Bucentaure.rig.json",
            lodModelPath = BucentaureFolder + "/Bucentaure_LOD.gltf",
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
            rigPath = PandoraFolder + "/HMSPandora.rig.json",
            lodModelPath = PandoraFolder + "/HMSPandora_LOD.gltf",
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
            rigPath = LeopardFolder + "/HMSLeopard.rig.json",
            lodModelPath = LeopardFolder + "/HMSLeopard_LOD.gltf",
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
            rigPath = ConstitutionFolder + "/USSConstitution.rig.json",
            lodModelPath = ConstitutionFolder + "/USSConstitution_LOD.gltf",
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
            rigPath = IngermanlandFolder + "/Ingermanland.rig.json",
            lodModelPath = IngermanlandFolder + "/Ingermanland_LOD.gltf",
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
            rigPath = DutchShipFolder + "/DutchShip.rig.json",
            lodModelPath = DutchShipFolder + "/DutchShip_LOD.gltf",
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
            rigPath = PinnaceFolder + "/Pinnace.rig.json",
            lodModelPath = PinnaceFolder + "/Pinnace_LOD.gltf",
            hitZones = new ShipHitZonesBuilder.HullSpec { materials = new[] { "PN_Side" }, maxAboveDeck = 3f },
        };

        /// <summary>Every ship of the game, in the order of the choice window; the first one is the default.</summary>
        static ShipProfile[] AllShips => new[] { Frigate, Richard, Ajax, VictoryV2, Trinidad2, Implacable, Agamemnon, Ruyter, Bucentaure, Pandora, Leopard, Constitution, Ingermanland, DutchShip, Pinnace };
    }
}
