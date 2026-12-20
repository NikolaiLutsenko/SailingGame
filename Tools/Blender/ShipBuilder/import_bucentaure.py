"""Bucentaure (#278): a finished model (one node per material, no names) -> the node layout VictoryRigBuilder reads.

blender -b --factory-startup -P import_bucentaure.py -- <source.glb> <our HMSVictory.gltf> <out dir>

The steps are ship_import.py's; here are this model's own numbers. The model is 8 % smaller than the ship was (14.07 m broad, not
15.27), so it is enlarged first: every number is in the ENLARGED source frame (metres, bow -Y, keel at z 0).
"""
import sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ship_import import Ship

SRC, OURS, OUT = sys.argv[sys.argv.index("--") + 1:][:3]
MATS = {"z_bort_1": "SideOchre", "z_bort_5": "SideBlack", "board_wood_2_s": "SideBottom", "z_bort_1.001": "Inside", "board_wood_s": "InsidePorts",
        "board_wood_fresh2": "InsideRed", "painted_wood": "RailStem", "rail_wood_ds_d": "RailBlack", "rail_wood_ds_d.001": "RailHead",
        "rail_wood_001_s": "RailOchre", "bct_detale_d": "Fittings", "bcnt_decor": "Carving", "bcnt_figure": "FigureHead", "deck_02": "Deck",
        "lamp_d": "Lantern", "z_glass_dirt_01": "SternGlass", "masts_constructor_d": "SparBlack", "masts_constructor_d.001": "SparOchre",
        "rope_black": "RopeBlack"}
LOWER = 60                                                # the lower deck's guns, one mesh (61 is its twin)
s = Ship(SRC, OURS, OUT, "Bucentaure", "BU_", cx=14.85, oy=52.3, wl=6.5, mat_names=MATS, scale=1.085,      # wl: 0.3 m under the edge of the bottom's paint
         sails={68, 69, 70, 71, 88, 91, 93, 95, 97, 98, 99, 100, 101, 102, 103, 105, 107, 109}, shrouds={66, 67}, nets=(),
         guns=set(range(4, 61)), standing={65}, running={62}, spars={63, 64, 89, 90, 92, 94, 96, 104, 106, 108, 110}, skip={61})
s.deck()
WELL = s.well(34, 58, 11.5)
POOP_Y = 69.5            # the poop's fore edge: the two guns abaft it are barrels alone

places = {"Lower": [], "Upper": [], "Quarter": []}
for p in s.parts:
    if p.src == LOWER and p.n == 266 and p.c.x > s.cx:
        places["Lower"].append(s.gun_place(p, 0))
for k in s.GUNS - {LOWER}:
    ps = [p for p in s.parts if p.src == k]
    barrel, foot = max(ps, key=lambda p: (p.b.x - p.a.x, p.n)), min(p.a.z for p in ps)
    if barrel.c.x > s.cx:
        places["Upper" if foot < 11.5 else "Quarter"].append(s.gun_place(barrel, foot))
# the scales are our Victory's: 36-pounders as her lower deck, 24-pounders as her middle one, the light ones as her quarterdeck.
# The upper deck's guns stand under the gangways: barrels alone
s.guns([("Lower", 1.26, .2, places["Lower"], lambda y: None),
        ("Upper", 1.218, .19, places["Upper"], lambda y: None),
        ("Quarter", .84, .15, places["Quarter"], lambda y: "deck" if y < POOP_Y else None)])

s.masts({"Fore": dict(y=(29.4, 30.4), lower=(64, 60, 29.3, 30.5, 18, 23), top=(30.4, 36.3), cross=(45.8, 51.7), pole=63),
         "Main": dict(y=(55.5, 56.4), lower=(64, 60, 55.4, 56.6, 18, 24), top=(33.6, 39.2), cross=(49.5, 55.9), pole=63),
         "Mizzen": dict(y=(71.7, 72.9), lower=(64, 60, 71.6, 73, 18, 24), top=(30.1, 34.2), cross=(44.4, 46.1), pole=63)},
        [("Yard_Fore_Course", (92,), 0, 99), ("Yard_Fore_Topsail", (94,), 0, 99), ("Yard_Fore_Topgallant", (89,), 0, 99),
         ("Yard_Main_Course", (90,), 0, 99), ("Yard_Main_Topsail", (104,), 0, 99), ("Yard_Main_Topgallant", (106,), 0, 99),
         ("Yard_Mizzen_Crossjack", (108,), 0, 35), ("Yard_Mizzen_Topsail", (108,), 35, 99), ("Yard_Mizzen_Topgallant", (110,), 0, 99)],
        boom_srcs=(), boom_n={32, 44, 16}, deck_y=65)
s.take(lambda p: p.src == 96 and p.n == 36 and p.a.z > 33.8 and (74.7 < p.a.y < 74.9 or 81.6 < p.a.y < 81.9))      # two blocks of the peak halyards, which are not brought over
s.spanker({96}, s.part({96}, 70, 80, 85, 17, 20), s.part({96}, 60, 77, 82, 30, 35), (17.5, 19.2), (26.8, 38))
s.shrouds()
s.bowsprit([s.part({64}, 60, 18, 22, 12, 16)], [s.part({64}, 61, 5, 10, 19, 24)], s.part({63}, 112, 11, 14, 16, 19), heel_y=25)
s.tops(rim_n=144)
s.stays(bow_y=25.5, rail_z=17.2)
s.running(quarter=(5.0, 82.5, 16.3))
s.fore_and_aft([("ForeStaysail", 70, "Fore", False), ("Jib", 69, "Fore", False), ("FlyingJib", 68, "Fore", False),
                # all five staysails of the model (the user, 2026-12-20); three of hers have four corners, ours are triangles on the stay
                ("MainStaysail", 101, "Main", False), ("MainTopmastStaysail", 100, "Main", True), ("MainTopgallantStaysail", 102, "Main", True),
                ("MizzenStaysail", 98, "Mizzen", False), ("MizzenTopmastStaysail", 99, "Mizzen", True)], cloth=True)
s.rudder({0, 1, 2}, irons={2}, head_z=10.7)
# The model has no wheel. Ours stands on the long grating of the quarterdeck, before the companion
posts = s.wheel(61.6, lambda p: False, floor=12.6)
s.drop_air(18)
s.lining(along=[(32, 74, 1.5, 7.8), (26, 80, 7.95, 10.3), (27.5, WELL[0], 10.55, 12.2), (WELL[1], 80, 10.55, 12.2), (70.5, 80, 12.8, 14.8)],
         across=[(4.2, 81.0, 11.0, 12.9), (4.2, 81.5, 13.6, 15.4)],
         under=[(4.2, 27.5, WELL[0], 12.2), (4.2, WELL[1], 79.5, 12.2), (4.2, WELL[0], WELL[1], 10.38),
                (2.9, 25.5, 29, 7.85), (5.0, 29, 35, 7.85), (6.4, 35, 63, 7.85), (6.0, 63, 69, 7.85), (4.3, 69, 76, 7.85)])
s.node("Figurehead", s.take(lambda p: p.src == 3))
s.hull({72, 73, 78, 79, 80, 83, 84, 85, 86}, first="SideOchre", bottom=("SideBottom",))
s.node("HullDetails", s.take(lambda p: p.src in (74, 76, 77, 81, 82, 87)))
s.node("DeckFittings", posts + s.take(lambda p: p.src == 75))
s.node("DeckDressing", s.take(lambda p: p.src in s.SPARS | s.ROPES))
s.finish()
