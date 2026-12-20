"""HMS Agamemnon (#276): a finished model (one node per material, no names) -> the node layout VictoryRigBuilder reads.

blender -b --factory-startup -P import_agamemnon.py -- <source.glb> <our HMSVictory.gltf> <out dir>

The steps are ship_import.py's; here are this model's own numbers, in the SOURCE frame (metres, bow -Y, keel at z 0).
"""
import sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ship_import import Ship

SRC, OURS, OUT = sys.argv[sys.argv.index("--") + 1:][:3]
MATS = {"z_bort_2": "SideBlack", "z_bort_2.001": "SideBottom", "bort_inner_sm": "SideKeel", "bort_inner_sm.001": "SideTuck",
        "z_bort_1": "SideOchre", "z_bort_5": "SideOchreUp", "z_bort_5.001": "SideBlackUp", "bort_inside": "Inside",
        "rail_wood_001_s": "RailOchre", "rail_wood_001_s.001": "RailRed", "rail_wood_001_s.002": "RailBlack", "painted_wood": "RailHead",
        "agm_detale": "Fittings", "agm_detale.001": "FittingsIron", "agm_figure_back": "Carving", "agm_figure_front": "FigureHead",
        "masts_constructor_d": "SparBlack", "masts_constructor_d.001": "SparOchre", "deck_02": "Deck", "lamp_d": "Lantern",
        "z_glass_dirt_01": "SternGlass", "rope_black_sm": "RopeBlack"}
LOWER = 42                                                # the lower deck's guns, one mesh (43 is its twin)
s = Ship(SRC, OURS, OUT, "HMSAgamemnon", "AG_", cx=14.655, oy=47.3, wl=5.7, mat_names=MATS,      # wl: 0.3 m under the edge of the bottom's paint
         sails={64, 65, 66, 67, 74, 76, 77, 78, 79, 80, 83, 86, 89, 91, 92, 95, 97, 99}, shrouds={71, 72}, nets={73},
         guns=set(range(4, 43)), standing={68}, running={44}, spars={69, 70, 75, 81, 82, 84, 85, 87, 88, 90, 93, 94, 96, 98, 100}, skip={43})
s.deck()
WELL = s.well(30, 56, 10.5)
POOP_Y = 63.4            # the guns before it stand clear of the poop, or under its fore edge with their breeches in the open

places = {"Lower": [], "Upper": [], "Quarter": []}
for p in s.parts:
    if p.src == LOWER and p.n == 266 and p.c.x > s.cx:
        places["Lower"].append(s.gun_place(p, 0))
for k in s.GUNS - {LOWER}:
    ps = [p for p in s.parts if p.src == k]
    barrel, foot = max(ps, key=lambda p: (p.b.x - p.a.x, p.n)), min(p.a.z for p in ps)
    if barrel.c.x > s.cx:
        places["Upper" if foot < 11 else "Quarter"].append(s.gun_place(barrel, foot))
# the scales are our Victory's: 24-pounders as her middle deck, 12-pounders as her upper one, the light ones as her quarterdeck
s.guns([("Lower", 1.218, .19, places["Lower"], lambda y: None),
        ("Upper", 1.134, .17, places["Upper"], lambda y: "waist" if WELL[0] - .5 < y < WELL[1] + .5 else None),
        ("Quarter", .84, .15, places["Quarter"], lambda y: "deck" if y < POOP_Y else None)])

s.masts({"Fore": dict(y=(26.9, 29), lower=(70, 60, 27, 29.5, 15, 25), top=(26.9, 33.7), cross=(41.8, 46.2), pole=70),
         "Main": dict(y=(49.5, 51.5), lower=(70, 60, 49.5, 51.5, 15, 25), top=(27.7, 34.9), cross=(44.3, 48.8), pole=70),
         "Mizzen": dict(y=(64, 65.5), lower=(70, 60, 64, 65.5, 15, 25), top=(25.2, 30.7), cross=(39.3, 42.95), pole=70)},
        [("Yard_Fore_Course", (81, 82), 0, 99), ("Yard_Fore_Topsail", (87, 88), 0, 99), ("Yard_Fore_Topgallant", (75,), 0, 99),
         ("Yard_Main_Course", (84, 85), 0, 99), ("Yard_Main_Topsail", (93, 94), 0, 99), ("Yard_Main_Topgallant", (96,), 0, 99),
         ("Yard_Mizzen_Crossjack", (98,), 0, 32), ("Yard_Mizzen_Topsail", (98,), 32, 99), ("Yard_Mizzen_Topgallant", (100,), 0, 99)],
        boom_srcs={82, 85, 88, 94}, deck_y=57.8)
s.spanker({90}, s.part({90}, 46, 70, 76, 16, 18), s.part({90}, 70, 68, 76, 24, 37), (16, 18.6), (23.4, 37.5))
s.shrouds()
# each spar of the bow is two parts, one for each paint
s.bowsprit([s.part({70}, 60, 19, 22, 11, 14), s.part({69}, 24, 10, 13, 15, 17)], [s.part({70}, 20, 2, 6, 19, 22), s.part({69}, 31, 10, 13, 16, 18)],
           s.part({70}, 112, 10, 12, 15, 17), heel_y=23)
s.tops()
s.stays(bow_y=24, rail_z=16.8)
s.running(quarter=(3.9, 75.3, 14.8))
s.fore_and_aft([("ForeStaysail", 66, "Fore", False), ("Jib", 65, "Fore", False), ("FlyingJib", 64, "Fore", False),
                ("MainStaysail", 76, "Main", True), ("MainTopmastStaysail", 80, "Main", True), ("MainTopgallantStaysail", 77, "Main", True),
                ("MizzenStaysail", 79, "Mizzen", True), ("MizzenTopmastStaysail", 78, "Mizzen", True)], cloth=True)
s.rudder({1, 2, 3, 770772}, irons={3}, head_z=9.9)
# The model's wheel stands under the poop, 1.9 m high. Ours stands before it, over the grating of the after hatch: the men stand a
# metre off the centre line, beside the grating (0.79 m)
posts = s.wheel(58.3, lambda p: p.src in (48, 50, 69) and p.c.y > 62.35 and p.b.y < 63.5 and abs(p.c.x - s.cx) < .9 and 11.8 < p.a.z and p.b.z < 13.95)
s.drop_air(17.5)
s.nettings(s.mat("RopeBlack"), top_z=20, near=(.17, .012), far=(.7, .03), metric=True)
s.lining(along=[(30, 68, 1.5, 7.2), (23.5, 73, 7.3, 9.2), (25, WELL[0], 9.7, 11.25), (WELL[1], 74, 9.7, 11.25), (65.4, 74, 12.4, 13.7)],
         across=[(3.9, 73.8, 10.2, 11.9), (3.3, 74.0, 12.4, 14.0)],
         under=[(3.9, 26.5, WELL[0], 11.28), (3.9, WELL[1], 73.5, 11.28), (3.9, WELL[0], WELL[1], 9.5),
                # the lower deck's planks face down: from above one saw the sky through her ports. As wide as the hull lets it
                (2.7, 23.5, 27, 7.2), (4.6, 27, 32, 7.2), (5.9, 32, 58, 7.2), (5.5, 58, 64, 7.2), (4.0, 64, 70, 7.2)])
s.node("Figurehead", s.take(lambda p: p.src == 0))
s.hull({45, 46, 47, 49, 52, 57, 58, 59, 62, 770754, 770763}, first="SideBlack", bottom=("SideBottom", "SideKeel", "SideTuck"))
s.node("HullDetails", s.take(lambda p: p.src in (48, 51, 53, 54, 55, 56, 60, 61, 63)))
s.node("DeckFittings", posts + s.take(lambda p: p.src == 50))
s.node("DeckDressing", s.take(lambda p: p.src in s.SPARS | s.ROPES))
s.finish()
