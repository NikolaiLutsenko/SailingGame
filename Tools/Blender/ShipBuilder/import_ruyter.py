"""Admiraal de Ruyter (#277): a finished model (prep_ruyter.py's glb) -> the node layout VictoryRigBuilder reads.

blender -b --factory-startup -P import_ruyter.py -- <source.glb> <our HMSVictory.gltf> <out dir>

The steps are ship_import.py's; here are this model's own numbers, in the SOURCE frame (metres, bow -Y, waterline at z 0).
"""
import sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ship_import import Ship, tris

SRC, OURS, OUT = sys.argv[sys.argv.index("--") + 1:][:3]
MATS = {n: n for n in ("SideBlack", "SideGrey", "SideBlue", "SideCopper", "Inside", "RailBlack", "RailOchre", "RailBrown", "RailDark", "Fittings",
                       "Carving", "CarvingPost", "FigureHead", "Deck", "SternGlass", "Lantern", "SparBlack", "SparOchre", "RopeBlack")}
s = Ship(SRC, OURS, OUT, "AdmiraalDeRuyter", "RU_", cx=0, oy=-1, wl=0, mat_names=MATS,
         sails={4, 5, 6, 7, 113, 116, 118, 119, 121, 124, 126, 127, 128, 129, 130, 133, 136, 138, 140, 142}, shrouds={29, 34}, nets={33},
         guns=set(range(35, 113)), standing={30}, running={3}, spars={31, 32, 114, 115, 117, 120, 122, 123, 125, 131, 132, 134, 135, 137, 139, 141, 143})
s.deck()
WELL = s.well(-18, 4.5, 5.2)
POOP_Y = 13.8            # the poop's fore edge: the guns abaft it are barrels alone

places = {"Lower": [], "Upper": [], "Quarter": []}
for k in s.GUNS:         # one mesh a gun; the decks stand 2 m apart
    ps = [p for p in s.parts if p.src == k]
    barrel, foot = max(ps, key=lambda p: (p.b.x - p.a.x, p.n)), min(p.a.z for p in ps)
    if barrel.c.x > s.cx:
        places["Lower" if foot < 3 else "Upper" if foot < 5 else "Quarter"].append(s.gun_place(barrel, foot))
# the scales are our Victory's: 32-pounders as her lower deck, the short 24-pounders as her upper one, the light ones as her quarterdeck
s.guns([("Lower", 1.26, .2, places["Lower"], lambda y: None),
        ("Upper", 1.134, .17, places["Upper"], lambda y: "waist" if WELL[0] - .5 < y < WELL[1] + .5 else None),
        ("Quarter", .84, .15, places["Quarter"], lambda y: "deck" if y < POOP_Y else None)])

s.masts({"Fore": dict(y=(-23.8, -22.7), lower=(32, 84, -24, -22.5, 10, 14), top=(21.6, 26.9), cross=(37.3, 40.4), pole=31),
         "Main": dict(y=(.3, 1.8), lower=(32, 72, 0, 2, 10, 14), top=(22.6, 27.9), cross=(40.0, 43.8), pole=31),
         "Mizzen": dict(y=(16.5, 18), lower=(32, 72, 16, 18.5, 10, 14), top=(20.1, 24.2), cross=(32.3, 35.4), pole=31)},
        [("Yard_Fore_Course", (114, 115), 0, 99), ("Yard_Fore_Topsail", (122, 123), 0, 99), ("Yard_Fore_Topgallant", (117,), 0, 99), ("Yard_Fore_Royal", (125,), 0, 99),
         ("Yard_Main_Course", (131, 132), 0, 99), ("Yard_Main_Topsail", (134, 135), 0, 99), ("Yard_Main_Topgallant", (137,), 0, 99), ("Yard_Main_Royal", (139,), 0, 99),
         ("Yard_Mizzen_Crossjack", (141,), 0, 25), ("Yard_Mizzen_Topsail", (141,), 25, 99), ("Yard_Mizzen_Topgallant", (143,), 0, 99)],
        boom_srcs={115, 122, 132, 134}, deck_y=13.7, yardarm_z=14.3)
s.lateen({120}, s.part({120}, 48, 15, 23, 15, 23), throat_y=17.6, sail=121)
s.shrouds(deck_top=11)
# each spar of the bow is two parts, one for each paint
s.bowsprit([s.part({31}, 24, -30, -27, 4, 7), s.part({32}, 60, -36, -34, 7, 9.5)], [s.part({31}, 24, -42, -39, 9, 12), s.part({32}, 58, -48, -44, 11, 15)],
           s.part({31}, 112, -41, -39, 9, 11), heel_y=-28.5)
s.tops()
s.stays(bow_y=-27.5, rail_z=11)
s.running(quarter=(4.9, 28.3, 10.0))
s.fore_and_aft([("ForeStaysail", 7, "Fore", False), ("Jib", 6, "Fore", False), ("FlyingJib", 5, "Fore", False),
                ("MainStaysail", 118, "Main", True), ("MainTopmastStaysail", 127, "Main", True), ("MainTopgallantStaysail", 128, "Main", True),
                ("MizzenStaysail", 129, "Mizzen", True), ("MizzenTopmastStaysail", 119, "Mizzen", True)], cloth=True)
s.rudder({1, 2}, irons={1}, head_z=4.3)
# The model's wheel stands under the poop, 1.9 m high. Ours stands before it, over the after end of the gratings
posts = s.wheel(11.2, lambda p: p.src == 23 and 14.1 < p.c.y < 15.3 and abs(p.c.x) < .7 and p.a.z > 6.1 and p.b.z < 8.3, floor=6.2)
s.drop_air(21)         # (the ensign staff reaches 20.5)
s.nettings(s.mat("RopeBlack"), top_z=15, near=(.17, .012), far=(.7, .03), metric=True, outboard=False)      # (the beakhead's; those along the rails are solid in the model)
s.lining(along=[(-20, 22, -4, 1.45), (-26.3, 27, 1.65, 3.55), (-25.8, WELL[0], 3.95, 5.7), (WELL[1], 27.5, 3.95, 5.75), (16.4, 27.5, 6.3, 7.9)],
         across=[(4.4, 28.2, 4.8, 6.8), (4.0, 28.6, 7.2, 8.9)],
         under=[(3.9, -24.5, WELL[0], 5.7), (3.9, WELL[1], 27, 5.7), (3.9, WELL[0], WELL[1], 3.5),
                # the lower deck's planks face down: as wide as the hull lets it
                (4.2, -26, -24, 1.42), (5.4, -24, -22, 1.42), (6.0, -22, -18, 1.42), (6.5, -18, -14, 1.42), (6.7, -14, 6, 1.42), (6.4, 6, 12, 1.42),
                (6.0, 12, 16, 1.42), (5.4, 16, 20, 1.42), (4.9, 20, 22, 1.42), (4.2, 22, 24, 1.42), (2.5, 24, 25.5, 1.42)])
s.node("Figurehead", s.take(lambda p: p.src == 0))
s.hull({9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 28}, first="SideBlack", bottom=("SideCopper",))
s.node("HullDetails", s.take(lambda p: p.src in (8, 19, 20, 21, 22, 24, 25, 26, 27)))
s.node("DeckFittings", posts + s.take(lambda p: p.src == 23))
# The anchor cables and the strops of two blocks, without distant copies: simplified, they fold into flat dark triangles
whole = s.take(lambda p: p.src in s.ROPES and (p.b.z < 5.5 and p.b.y - p.a.y > 7 or p.a.z > 8 and p.b.z < 9.3 and -12.3 < p.c.y < -10.2 and 1.5 < abs(p.c.x) < 1.8))
s.node("DeckDressing_Ropes", whole)
print("[whole] triangles", tris(s.made["DeckDressing_Ropes"]))
s.node("DeckDressing", s.take(lambda p: p.src in s.SPARS | s.ROPES))
s.finish()
