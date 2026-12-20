"""Ingermanland (#285): a finished model (one node per material, no names) -> the node layout VictoryRigBuilder reads.

blender -b --factory-startup -P import_ingermanland.py -- <source.glb> <our HMSVictory.gltf> <out dir>
The source.glb is made of the found .fbx by prepare_ingermanland.py (3.3 of its size, the yards square to the ship).

The steps are ship_import.py's; here are this model's own numbers, in the SOURCE frame (metres, bow -Y, keel at z 0).
The model has no carriage guns: they stand in its ports, 12 + 13 + 7 a side. She carries no jibs: a sprit topmast stands on the bowsprit.
"""
import sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mathutils import Vector
from ship_import import Ship, mean, rope, verts_of

SRC, OURS, OUT = sys.argv[sys.argv.index("--") + 1:][:3]
P = "000001CCA0"
MATS = {P + "EBEF70": "SideBlack", P + "ED0EF0": "SideBottom", P + "ECFC30": "SideYellow", P + "ED0270": "InsideDoors", P + "ECC6F0": "Deck", P + "ECCD30": "Carving",
        P + "ECA4B0": "SternWindows", P + "EC3A70": "SparPine", P + "EADF70": "SparDark", P + "EADC70": "RopeAndBlocks", P + "EC2470": "FittingsProps", P + "ECA7B0": "FittingsSwivels"}
MATS = {k + e: v for k, v in MATS.items() for e in ("", ".png", ".png.001", ".png.002", ".png.003", ".png.png", ".png.png.001")}
SPARS, TUBES, HEAD, BOOMS = 9001, 9002, 9003, 9004
s = Ship(SRC, OURS, OUT, "Ingermanland", "IN_", cx=.01, oy=-1.7, wl=5.6, mat_names=MATS,
         sails=range(2275, 2287), shrouds={TUBES}, nets=set(), guns=set(), standing={2254, 2266, 2267, 2268, HEAD}, running=set(),
         spars={SPARS, BOOMS, 2255, 2256, 2257, 2258, 2259, 2260, 2261, 2262, 2263, 2264, 2265, 2272, 2273, 2274},
         skip={2269, 2270, 2271, 2287, 2288, 2289})      # the ratlines' pictures, the pennants
chains = [p for p in s.parts if p.src == 2246 and p.n == 2 and p.b.z < 12]      # pictures of the chains under the channels: ropes instead
for p in [p for p in s.parts if p.src == 2246 or p.src in (2256, 2258, 2260, 2262) and p.n == 8 and (p.b - p.a).length > 3]:      # (and the lifts: ours follow the yards)
    s.parts.remove(p)
for p in s.parts:
    L = (p.b - p.a).length
    if p.src in (2266, 2267, 2268) and L > 4 and not (p.n == 8 and L > 15):
        p.src = TUBES
    elif p.src in (2241, 2242) and (p.a.z > 14.9 or p.src == 2241 and L > 6):
        p.src = SPARS
    elif p.src == 2238 and (p.a.z > 13.3 or p.c.y < -28):
        p.src = HEAD

for yards, gear, z0, z1, half in ((2259, 2260, 24.5, 27, 12.8), (2261, 2262, 40.5, 42.5, 9.2), (2261, 2262, 48.5, 50.5, 5.8)):      # the studding-sail booms with their irons
    for p in s.parts:
        if z0 < p.c.z < z1 and (p.src == yards and p.n == 44 or p.src == gear and abs(p.c.x) > half):
            p.src = BOOMS


def fuse(q, p):
    """A spar drawn in two pieces -> one part."""
    q.faces += p.faces
    q.n += p.n
    q.a, q.b = (Vector([f(q.a[i] if f is min else q.b[i], p.a[i] if f is min else p.b[i]) for i in range(3)]) for f in (min, max))
    q.c = (q.a + q.b) / 2
    s.parts.remove(p)
    return q


feet = {k: next(p for p in s.parts if p.src == SPARS and p.n == n and y0 < p.c.y < y1 and p.b.z < 15) for k, n, y0, y1 in ((2265, 96, -21, -18), (2264, 84, 0, 2), (2263, 60, 13, 15))}
low = {k: fuse(next(p for p in s.parts if p.src == k and p.n == 46), f) for k, f in feet.items()}
for p in low.values():
    p.src = SPARS
s.deck()
WELL = (-16.5, 2)

# the ports of the port side, as rays through the sides found them: y, the middle's z, the side's x
LOWER = [(-20.22, 7.68, 4.65), (-16.32, 7.6, 5.08), (-13.24, 7.6, 5.33), (-9.72, 7.52, 5.4), (-6.2, 7.6, 5.45), (-2.68, 7.6, 5.42), (.76, 7.52, 5.38), (4.36, 7.6, 5.32), (7.88, 7.68, 5.2),
         (11.4, 7.76, 5.14), (14.92, 7.84, 4.9), (18.4, 7.92, 4.5)]
UPPER = [(-21.8, 9.72, 4.2), (-18.33, 9.61, 4.7), (-14.96, 9.56, 4.9), (-11.48, 9.56, 5.0), (-7.85, 9.57, 5.02), (-4.63, 9.61, 5.02), (-.96, 9.64, 5.03), (2.52, 9.64, 5.0), (6.0, 9.68, 4.93),
         (9.52, 9.8, 4.88), (13.0, 9.84, 4.7), (16.52, 9.88, 4.42), (18.88, 9.88, 4.2)]
QUARTER = [(5.92, 11.2, 4.63), (8.48, 11.36, 4.6), (10.88, 11.52, 4.52), (13.28, 11.68, 4.4), (15.68, 11.92, 4.2), (18.16, 12.16, 3.94), (20.64, 12.56, 3.57)]


def stand(rows, out, floor):
    return [(y, x + out, z, s.deck_z(y, x - 1.2, floor) if floor else 0) for y, z, x in rows]


# 30-, 12- and 4-pounders: our Victory's lower, upper and quarterdeck guns. The carriages of the open decks are lowered to their ports
s.guns([("Lower", 1.26, .2, stand(LOWER, .75, 0), lambda y: None),
        ("Upper", 1.134, .17, stand(UPPER, .75, 9.5), lambda y: "waist" if WELL[0] < y < WELL[1] else None),
        ("Quarter", .84, .15, stand(QUARTER, .7, 12.4), lambda y: "waist" if y < 20 else None)])


def mast(k, y, top, cross):
    return dict(y=y, lower=(SPARS, low[k].n, low[k].a.y - .1, low[k].b.y + .1, 14, 26), top=top, cross=cross, pole=k)


s.masts({"Fore": mast(2265, (-19.8, -18.7), (27.0, 32.3), (39.7, 43.4)), "Main": mast(2264, (.4, 1.4), (27.5, 33.3), (42.0, 46.0)),
         "Mizzen": mast(2263, (13.7, 14.6), (25.7, 29.6), (37.1, 39.0))},
        [("Yard_Fore_Course", (2259, 2260, BOOMS), 24.5, 27), ("Yard_Fore_Topsail", (2259, 2260), 38, 40), ("Yard_Fore_Topgallant", (2259, 2260), 45.5, 47),
         ("Yard_Main_Course", (2261, 2262), 25, 27.5), ("Yard_Main_Topsail", (2261, 2262, BOOMS), 40.5, 42.5), ("Yard_Main_Topgallant", (2261, 2262, BOOMS), 48.5, 50.5),
         ("Yard_Mizzen_Crossjack", (2257, 2258), 24, 26), ("Yard_Mizzen_Topsail", (2257, 2258), 35, 37)],
        boom_srcs={BOOMS}, deck_y=-13.8)
s.lateen({2255, 2256}, s.part({2255}, 108, 10, 20, 15, 30), throat_y=15.2, sail=2276)
s.spanker_p[0] = Vector((0, 15.3 + s.off.y, 15.3 + s.off.z))      # (the game's sail hangs abaft the mast: its tack too)
s.shrouds(deck_top=15, tubes={TUBES})
s.bowsprit([s.part({SPARS}, 68, -30, -26, 11, 14)], [s.part({SPARS}, 34, -38, -36, 21, 24)], s.part({SPARS}, 108, -34, -33, 15, 16), heel_y=-24.5)
s.tops(rim_n=112)
s.stays(bow_y=-23.5, rail_z=13.6)
s.running(quarter=(3.9, 21.5, 13.6))
s.fore_and_aft([])
s.rudder({2247, 2248}, irons={2247}, head_z=8.6)
posts = s.wheel(16.9, lambda p: p.src in (2238, 2242) and 15.3 < p.c.y < 17.2 and abs(p.c.x) < .7 and 11 < p.c.z < 13.2)
s.drop_air(27)
s.lining(along=[(-20.5, 19, 6.7, 8.3), (-20.5, WELL[0], 8.9, 10.0), (WELL[1], 19.5, 8.9, 10.2), (20.4, 21.8, 11.9, 13.2)],
         across=[(3.3, 20.3, 8.9, 11.2), (2.7, 22.0, 11.9, 13.4)],
         under=[(2.0, -19.5, WELL[0], 9.9), (2.2, 4.9, 12, 10.1),
                # both gun decks let the sky through at their edges: screens under them as wide as the hull allows
                (3.8, -21, -17, 8.4), (4.8, -17, 13, 8.35), (4.2, 13, 19, 8.45), (3.9, -21, -18, 6.42), (5.5, -18, 14, 6.38), (4.4, 14, 18.5, 6.5)])
for p in s.parts:          # the small things of the black mesh are not the hull
    if p.src == 2236 and (p.b - p.a).length < 5:
        p.src = 2940
s.hull({2236, 2237, 2243, 2245}, first="SideBlack", bottom=("SideBottom",))
links = [f for p in chains for q in [verts_of(p)] for f in rope(*[mean(v for v in q if abs(v.z - z) < .12) + s.off for z in (p.a.z, p.b.z)], .03, s.rope_mat)]
lids = {k * 100 + i for k in (2251, 2252, 2253) for i in range(1, 50)}
s.node("HullDetails", links + s.take(lambda p: p.src in {2239, 2240, 2940, 2251, 2252, 2253} | lids or p.src in (2238, 2242) and (p.b.z < 9 and abs(p.c.x) > 3.5 or p.c.y < -21 or p.c.y > 19.5)))
s.node("DeckFittings", posts + s.take(lambda p: p.src in (2238, 2241, 2242, 2243, 2244, 2249)))
s.node("DeckDressing", s.take(lambda p: p.src in s.SPARS | s.ROPES))
s.finish()
