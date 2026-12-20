"""HMS Leopard (#283): a finished model (one node per material, no names) -> the node layout VictoryRigBuilder reads.

blender -b --factory-startup -P import_leopard.py -- <source.glb> <our HMSVictory.gltf> <out dir>
The source.glb is made of the found .fbx by prepare_source.py (bow +x, scale 1, the keel at -0.04).

The steps are ship_import.py's; here are this model's own numbers, in the SOURCE frame (metres, bow -Y, keel at z 0).
The model has no guns and no wheel: the guns stand in its ports, the wheel is our Victory's.
"""
import sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mathutils import Vector
from ship_import import Ship, mean, rope, verts_of

SRC, OURS, OUT = sys.argv[sys.argv.index("--") + 1:][:3]
P0, P1 = "0000022B29", "0000022B94"
MATS = {P1 + "3D9DB0": "SideYellow", P1 + "402DF0": "SideBlue", P1 + "3FB730": "SideBottom", P1 + "3E33B0": "InsideRed", P1 + "3E7EB0": "Carving",
        P0 + "59A8B0": "Deck", P0 + "56CA30": "SparYards", P1 + "3E5630": "SparMasts", P0 + "590F70": "RopeTan", P0 + "5A8670": "RopeBlack",
        P0 + "5A0330": "SternWindows", P1 + "749EB0": "FittingsBoats", P1 + "756370": "FittingsBlocks", P0 + "576FF0": "FittingsProps"}
TUBES = 9000
s = Ship(SRC, OURS, OUT, "HMSLeopard", "LE_", cx=.02, oy=-2.0, wl=5.3, mat_names=MATS,       # wl: 0.3 m under the edge of the bottom's paint
         sails=range(2414, 2435), shrouds={TUBES}, nets={2365}, guns=set(), standing={2362, 2379, 2405, 2406, 2407}, running={2367, 2383, 2387, 2389},
         spars={2360, 2361, 2368, 2380, 2381, 2382, 2384, 2385, 2386, 2388, 2390, 2391, 2392, 2393, 2394, 2395, 2396, 2397, 2398, 2402, 2403, 2404, 2411, 2412, 2413},
         skip={2374, 2375, 2376, 2377, 2378, 2408, 2409, 2410, 2435, 2436, 2437})      # things inside the hull; the ratlines' pictures
plates = [p for p in s.parts if p.src == 2365 and p.n == 2]             # pictures of the chains under the channels: ropes instead
sheets = [p for p in s.parts if p.src in (2399, 2400, 2401, 2367) and p.n == 2]
halyards = [p for p in s.parts if p.src == 2380 and p.n in (8, 16) and (p.b - p.a).length > 3]
for p in plates + sheets + halyards:
    s.parts.remove(p)
for p in s.parts:
    if p.src in (2405, 2406, 2407) and p.n == 16 and (p.b - p.a).length > 5:
        p.src = TUBES


def fuse(*ps):
    """A spar drawn in pieces -> one part."""
    q = ps[0]
    for p in ps[1:]:
        q.faces += p.faces
        q.n += p.n
        q.a, q.b = (Vector([f(q_[i], p_[i]) for i in range(3)]) for f, q_, p_ in ((min, q.a, p.a), (max, q.b, p.b)))
        s.parts.remove(p)
    q.c = (q.a + q.b) / 2
    return q


boom = fuse(*[p for p in s.parts if p.src == 2381 and p.c.z < 15 and p.n != 44])
gaff = fuse(*[p for p in s.parts if p.src == 2381 and p.c.z > 20 and p.n != 44])
s.deck()
WELL = s.well(-14, 5, 9.6)

ports = sorted((p for p in s.parts if p.src == 2358 and p.n in (24, 32) and p.c.x > 3 and .7 < p.b.y - p.a.y < 1.1), key=lambda p: p.c.z)
places = {"Lower": [], "Upper": [], "Quarter": []}
for p in ports:
    k = "Lower" if p.c.z < 8.3 else "Upper" if p.b.z < 10.3 else "Quarter"
    if k == "Upper" and p.c.y < -18:      # the bow port of the upper deck: 22 12-pounders, not 24
        continue
    places[k].append((p.c.y, p.b.x + .75, p.c.z, 0))
# 24-, 12- and 6-pounders: our Victory's middle, upper and quarterdeck guns. The two aftermost of the quarterdeck stand in the cabin under the poop
s.guns([("Lower", 1.218, .19, places["Lower"], lambda y: None), ("Upper", 1.134, .17, places["Upper"], lambda y: None),
        ("Quarter", .84, .15, places["Quarter"], lambda y: "deck" if y < 11 else None)])

s.masts({"Fore": dict(y=(-18.5, -17.8), lower=(2411, 34, -18.6, -17.9, 18, 22), top=(23.2, 27.3), cross=(35.0, 36.9), pole=2411),
         "Main": dict(y=(.25, 1.7), lower=(2412, 34, .2, .95, 18, 22), top=(24.6, 28.7), cross=(38.9, 41.1), pole=2412),
         "Mizzen": dict(y=(12.5, 13.2), lower=(2413, 24, 12.5, 13.3, 18, 20), top=(22.4, 25.2), cross=(32.7, 34.1), pole=2413)},
        [("Yard_Fore_Course", (2390, 2391, 2392), 21, 24), ("Yard_Fore_Topsail", (2390, 2391, 2392), 33.5, 35.5), ("Yard_Fore_Topgallant", (2390, 2392), 41, 43),
         ("Yard_Fore_Royal", (2390, 2392), 45.5, 47), ("Yard_Main_Course", (2385, 2386, 2388), 22, 25), ("Yard_Main_Topsail", (2385, 2386, 2388), 37.5, 39.5),
         ("Yard_Main_Topgallant", (2385, 2388), 45.7, 47.5), ("Yard_Main_Royal", (2385, 2388), 51, 53),
         ("Yard_Mizzen_Crossjack", (2382, 2384), 21, 23), ("Yard_Mizzen_Topsail", (2382, 2384), 32, 33.5), ("Yard_Mizzen_Topgallant", (2382, 2384), 38, 39.5)],
        boom_srcs={2386, 2391}, deck_y=4, yardarm_z=15)
s.spanker({2380, 2381}, boom, gaff, (14, 14.8), (20.4, 28))
s.shrouds(deck_top=15, tubes={TUBES})
s.bowsprit([s.part({2361}, 24, -27, -26, 12, 13)], [p for p in s.parts if p.src == 2361 and p.c.y < -33], s.part({2360}, 68, -32, -31, 13.5, 14.8), heel_y=-21.5)
s.tops(rim_n=120)
s.stays(bow_y=-21.5, rail_z=14.7)
s.running(quarter=(3.3, 22.0, 13.6))
s.fore_and_aft([("ForeStaysail", 2417, "Fore", False), ("Jib", 2415, "Fore", False), ("FlyingJib", 2416, "Fore", False),
                ("MainStaysail", 2420, "Main", True), ("MainTopmastStaysail", 2418, "Main", True), ("MainTopgallantStaysail", 2419, "Main", True),
                ("MizzenStaysail", 2421, "Mizzen", True), ("MizzenTopmastStaysail", 2422, "Mizzen", True), ("MizzenTopgallantStaysail", 2423, "Mizzen", True)], cloth=True)
s.rudder({2369, 2370}, irons={2370}, head_z=8.5)
posts = s.wheel(8.6, lambda p: False)
s.drop_air(15.5)
s.nettings(s.mat("RopeBlack"), top_z=20, near=(.17, .012), far=(.7, .03), metric=True)
s.lining(along=[(-17.5, 18.5, 6.2, 8.4), (-18.5, WELL[0], 8.7, 10.1), (WELL[1], 18.8, 8.7, 10.3), (12.2, 18.8, 10.8, 12.1)],
         across=[(3.5, 19.6, 9.0, 11.0), (3.2, 20.0, 11.3, 12.9)],
         under=[(3.4, WELL[0], WELL[1], 8.4),
                # the lower deck lets the sky through from above: a screen under it, as wide as the hull allows
                (2.6, -20, -17.5, 6.55), (4.4, -17.5, -14, 6.55), (5.5, -14, 8, 6.45), (4.9, 8, 13, 6.5), (3.6, 13, 17, 6.6)])
for p in s.parts:          # the rails' posts and other small things are not the hull
    if p.src == 2356 and (p.b - p.a).length < 5:
        p.src = 2355
s.hull({2354, 2356, 2357}, first="SideYellow", bottom=("SideBottom",))
chains = [f for p in plates for q in [verts_of(p)] for f in rope(*[mean(v for v in q if abs(v.z - z) < .1) + s.off for z in (p.a.z, p.b.z)], .03, s.mat("RopeBlack"))]
s.node("HullDetails", chains + s.take(lambda p: p.src in (2355, 2358, 2363, 2364, 2399, 2400, 2401)))
s.node("DeckFittings", posts + s.take(lambda p: p.src in (2359, 2366, 2371, 2372, 2373)))
s.node("DeckDressing", s.take(lambda p: p.src in s.SPARS | s.ROPES))
s.finish()
