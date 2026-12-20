"""HMS Pandora (#282): a finished model (one node per material, no names) -> the node layout VictoryRigBuilder reads.

blender -b --factory-startup -P import_pandora.py -- <source.glb> <our HMSVictory.gltf> <out dir>

The steps are ship_import.py's; here are this model's own numbers, in the SOURCE frame (metres, bow -Y, keel at z 0).
"""
import sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ship_import import Ship

SRC, OURS, OUT = sys.argv[sys.argv.index("--") + 1:][:3]
MATS = {"z_bort_5.001": "SideOchre", "z_bort_2.001": "SideBlack", "z_bort_5.002": "SideBlackLow", "z_bort_2": "SideBottom",
        "z_bort_2.002": "SideBlue", "z_bort_2.003": "SideRed", "z_bort_5": "SideRedUp", "z_bort_1": "InsideRed", "painted_wood": "RailStem",
        "rail_wood_001_s": "RailBlack", "rail_wood_001_s.001": "RailOchre", "z_railing_2": "RailWhite", "pandora_d": "Fittings",
        "swivelgun": "FittingsSwivel", "pnd_figure": "FigureHead", "deck_001": "Deck", "lamp_d": "Lantern", "z_glass_dirt_01": "SternGlass",
        "masts_constructor_d": "SparBlack", "masts_constructor_d.001": "SparOchre", "rope_black": "RopeBlack"}
s = Ship(SRC, OURS, OUT, "HMSPandora", "PA_", cx=10.33, oy=31.3, wl=4.1, mat_names=MATS,      # wl: the edge of the bottom's paint amidships
         sails={55, 56, 57, 58, 64, 65, 66, 69, 72, 75, 77, 78, 79, 80, 81, 84, 87, 89, 91, 93}, shrouds={770691, 770700}, nets={62},
         guns=set(range(4, 34)), standing={59}, running={36},
         spars={60, 61, 67, 68, 70, 71, 73, 74, 76, 82, 83, 85, 86, 88, 90, 92, 94}, skip={35})      # (35: the swivel guns' twin)
s.deck()
WELL = s.well(20, 37, 6.5)

places = {"Upper": [], "Quarter": []}
for k in s.GUNS:
    ps = [p for p in s.parts if p.src == k]
    barrel, foot = max((p for p in ps if p.n in (642, 554)), key=lambda p: p.n), min(p.a.z for p in ps)
    if barrel.c.x > s.cx:
        places["Upper" if foot < 7 else "Quarter"].append(s.gun_place(barrel, foot))
# 9-pounders and 6-pounders: our Victory's light guns (2.00 m; the model's are 2.03 and 1.84 m). Full ones in the open waist
s.guns([("Upper", .84, .15, places["Upper"], lambda y: "waist" if WELL[0] < y < WELL[1] else None),
        ("Quarter", .84, .15, places["Quarter"], lambda y: "deck")])

s.masts({"Fore": dict(y=(18.6, 19.4), lower=(60, 60, 18.6, 19.4, 10, 15), top=(19.1, 22.25), cross=(29.3, 31.45), pole=60),
         "Main": dict(y=(33, 34.2), lower=(60, 60, 33, 34, 10, 15), top=(21.0, 24.75), cross=(31.9, 34.6), pole=60),
         "Mizzen": dict(y=(42.8, 43.8), lower=(60, 60, 42.8, 43.8, 10, 15), top=(19.5, 22.55), cross=(27.9, 29.95), pole=60)},
        [("Yard_Fore_Course", (67, 68), 0, 99), ("Yard_Fore_Topsail", (70, 71), 0, 99), ("Yard_Fore_Topgallant", (73,), 0, 99), ("Yard_Fore_Royal", (74,), 0, 99),
         ("Yard_Main_Course", (82, 83), 0, 99), ("Yard_Main_Topsail", (85, 86), 0, 99), ("Yard_Main_Topgallant", (88,), 0, 99), ("Yard_Main_Royal", (90,), 0, 99),
         ("Yard_Mizzen_Crossjack", (92,), 0, 23), ("Yard_Mizzen_Topsail", (92,), 23, 99), ("Yard_Mizzen_Topgallant", (94,), 0, 99)],
        boom_srcs={68, 71, 83, 86}, deck_y=40, yardarm_z=12)
s.spanker({76}, s.part({76}, 70, 49, 51, 10, 11), s.part({76}, 70, 46, 48.5, 20, 23), (10.3, 11), (17.2, 24.7))
s.shrouds(deck_top=12, inner=True)
s.bowsprit([s.part({60}, 60, 11, 12, 9, 10)], [s.part({60}, 18, 2, 3, 14, 16), s.part({61}, 43, 6.5, 7.5, 12, 13)], s.part({61}, 112, 7.5, 8, 10.5, 11.5), heel_y=14.6)
s.tops()
s.stays(bow_y=15, rail_z=10.5, blocks=(36,))
s.running(quarter=(3.2, 49.0, 9.4))
s.fore_and_aft([("ForeStaysail", 58, "Fore", False), ("Jib", 57, "Fore", False), ("FlyingJib", 56, "Fore", False),
                ("MainStaysail", 64, "Main", True), ("MainTopmastStaysail", 78, "Main", True), ("MainTopgallantStaysail", 79, "Main", True),
                ("MizzenStaysail", 65, "Mizzen", True), ("MizzenTopmastStaysail", 80, "Mizzen", True)], cloth=True)
s.rudder({1, 2, 3, 770664, 770673}, irons={3}, head_z=7.2)
posts = s.wheel(41.6, lambda p: p.src == 38 and 41.6 < p.a.y and p.b.y < 42.75 and abs(p.c.x - s.cx) < .95 and 8.0 < p.a.z and p.b.z < 9.7)
s.drop_air(11.5)
s.nettings(s.mat("RopeBlack"), top_z=15, near=(.17, .012), far=(.7, .03), metric=True)
s.lining(along=[(15.5, WELL[0], 5.95, 7.45), (WELL[1], 48, 6.0, 7.5)], across=[(2.9, 48.3, 6.6, 8.2)], under=[(2.9, WELL[0], WELL[1], 4.6)])
s.node("Figurehead", s.take(lambda p: p.src == 0))
s.hull({39, 40, 41, 51, 52, 53, 770718, 770727, 770736}, first="SideOchre", bottom=("SideBottom",))
s.node("HullDetails", s.take(lambda p: p.src in (37, 42, 43, 44, 45, 46, 48, 49, 54, 770709)))
s.node("DeckFittings", posts + s.take(lambda p: p.src in (34, 38, 50)))
s.node("DeckDressing", s.take(lambda p: p.src in s.SPARS | s.ROPES))
s.finish()
