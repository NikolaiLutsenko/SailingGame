"""The Dutch ship (#286): a finished model of three meshes -> the node layout VictoryRigBuilder reads.

blender -b --factory-startup -P import_dutch.py -- <source.glb> <our HMSVictory.gltf> <out dir>
The source.glb is made of the found .gltf by prepare_source.py (bow +x, scale 1, the keel at -1.92).

The steps are ship_import.py's; here are this model's own numbers, in the SOURCE frame (metres, bow -Y, keel at z 0).
The model is drawn small for men (its doors are 1.25 m high): the ship is made 1.4 times larger, the guns and the wheel are not.
Her ports are shut in the model and she has no guns and no wheel: the ports are opened, the barrels run out of them.
"""
import sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mathutils import Vector
from ship_import import Part, Ship, mean, verts_of
from sort_rigging import LADDERS, LATEEN, LOW, SPARS, STANDING, YARDS, new_stays, sort_rigging, split_paint

SRC, OURS, OUT = sys.argv[sys.argv.index("--") + 1:][:3]
Ship.ROUND = {36}
s = Ship(SRC, OURS, OUT, "DutchShip", "DU_", cx=-.09, oy=0, wl=2.9, grow=1.4, number=lambda o: {"hull": 1, "rigging": 2, "sails": 3}[o.name.split("_")[-1]],
         mat_names={"dutch_ship_large_01_hull_diff_2k": "Side", "dutch_ship_large_01_rigging_diff_2k": "Spar"},
         sails={3}, shrouds=set(), nets=set(), guns=set(), standing={STANDING}, running=set(), spars={SPARS, YARDS, LATEEN})
FORE, MAIN, MIZZEN = -9.9, .85, 8.6
sort_rigging(s, 2, ladders={778, 394, 356, 354, 152}, yards=[(11.35, -10.3), (21.15, -10.5), (14.9, .5), (24.85, .8)], masts=(FORE, MAIN, MIZZEN), low_z=8.6,
             lateen=[(252, 17, 18)], drop=[(320, 8, 8.2), (320, 17, 18)], no_stays={18})
for p in s.parts:
    if p.src == STANDING and p.c.y > 11:
        p.src = LOW
new_stays(s, [((-10.35, 13.9), (-16.5, 7.95)), ((-10.6, 22.8), (-19.9, 9.7)), ((.35, 17.2), (-9.6, 7.3)), ((.6, 26.5), (-9.9, 14.4)), ((8.3, 20.0), (1.35, 11))])
split_paint(s, "Side", "Fittings", lambda p: p.n > 5000 and p.b.z - p.a.z > 5 or p.n in (550, 351))
s.planks({1}, lambda c: abs(c.x - s.cx) < 2.95 - max(0, c.y - 4) * .13 and (c.y < -7.1 and 4.5 < c.z < 6.5 or -7.1 < c.y < .25 and 4.5 < c.z < 4.95 or .2 < c.y < 5.2 and 6.1 < c.z < 6.7
                                                         or 5.1 < c.y < 9 and 7.7 < c.z < 8.6 or 8.8 < c.y < 13 and 9.8 < c.z < 11.3))
s.deck()

LOWER = [(-7.54, 4.0), (-5.19, 3.83), (-2.71, 3.78), (-.24, 3.80), (2.12, 3.91), (4.45, 4.09)]
UPPER = [(-8.68, 5.23), (-6.42, 5.03), (-3.88, 4.98), (-1.39, 5.01), (1.08, 5.17), (3.15, 5.34), (5.58, 5.62)]
lids = [p for p in s.parts if p.src == 1 and p.n in (10, 12) and .6 < p.b.y - p.a.y < .85 and .6 < p.b.z - p.a.z < .8 and p.b.x - p.a.x < .5 and p.b.z < 6.1]
print("[lids]", len(lids))
raised, at = s.open_ports(LOWER + UPPER, lids)
# behind the closed sides barrels alone, our Victory's upper and quarterdeck guns; three ports open on the waist's deck, .25 m under their
# middles: small guns on their carriages, with men
lower, upper = at[:len(LOWER)], at[len(LOWER):]
waist = [p for p in upper if -7 < p[0] < 0]
s.guns([("Lower", 1.3, .17, [(y, x + .6, z - .04, 0) for y, x, z in lower], lambda y: None),
        ("Upper", 1.1, .15, [(y, x + .5, z - .04, 0) for y, x, z in upper if not -7 < y < 0], lambda y: None),
        ("Waist", .85, .12, [(y, x + .4, z, 0) for y, x, z in waist], lambda y: "deck")])

s.masts({"Fore": dict(y=(FORE - .4, FORE + .4), lower=(SPARS, 36, -10.2, -9.4, 10, 12), top=(13.4, 15.4), cross=(22.7, 24.0), pole=SPARS),
         "Main": dict(y=(MAIN - .4, MAIN + .4), lower=(SPARS, 36, .4, 1.3, 11, 14), top=(16.6, 18.7), cross=(26.3, 27.5), pole=SPARS),
         "Mizzen": dict(y=(MIZZEN - .4, MIZZEN + .4), lower=(SPARS, 36, 8, 8.8, 10, 12), top=(19.7, 20.5), cross=(20.6, 21.1), pole=SPARS)},
        [("Yard_Fore_Course", (YARDS,), 11, 12), ("Yard_Fore_Topsail", (YARDS,), 20.5, 21.6), ("Yard_Main_Course", (YARDS,), 14.5, 15.4), ("Yard_Main_Topsail", (YARDS,), 24.4, 25.2)],
        boom_srcs=set(), deck_y=-3)
s.lateen({LATEEN}, s.part({LATEEN}, 252, 8, 10, 17, 18), throat_y=9.0, sail=(Vector((s.cx, 9.1, 10.6)), Vector((s.cx, 12.7, 13.0))))
s.unknot(LADDERS, 9100)
s.shrouds(deck_top=10, tubes={9100})
staff = max((p for p in s.parts if p.src == SPARS and p.n == 36 and p.c.y < -18.3 and p.b.z > 10), key=lambda p: p.b.z)
s.bowsprit([s.part({SPARS}, 36, -16.5, -14.5, 7, 8)], [staff], s.part({YARDS}, 252, -19.5, -18.8, 8, 8.7), heel_y=-12)
rims = {mn: max((p for p in s.parts if p.src == SPARS and p.n == n and z0 < p.c.z < z1), key=lambda p: p.b.x - p.a.x) for mn, n, z0, z1 in (("Fore", 484, 13, 15), ("Main", 484, 16, 18), ("Mizzen", 12, 19.5, 20.5))}
s.tops(rim_n=rims)
s.stays(bow_y=-11, rail_z=8)
s.running(quarter=(1.2, 12.4, 11.4))
s.fore_and_aft([])

# the rudder is one mesh with the keel: the faces abaft the slanting gap
keel = s.part({1}, 550, -5, 0, 3, 4)
line = lambda z: 9.72 + z * .272
rud = Part()
rud.faces, rud.mat, rud.src, rud.done = [f for f in keel.faces if mean(v for v, _ in f).y > line(mean(v for v, _ in f).z)], keel.mat, 1000, False
keel.faces = [f for f in keel.faces if mean(v for v, _ in f).y <= line(mean(v for v, _ in f).z)]
vs = verts_of(rud)
rud.n, rud.a, rud.b = len(rud.faces), *(Vector([g(v[i] for v in vs) for i in range(3)]) for g in (min, max))
rud.c = (rud.a + rud.b) / 2
s.parts.append(rud)
print("[rudder] faces", rud.n, [round(x, 2) for x in (*rud.a, *rud.b)])
s.rudder({1000}, irons=set(), head_z=5.0)
posts = s.wheel(4.0, lambda p: False)
s.drop_air(40)
s.node("Figurehead", s.take(lambda p: p.src == 1 and p.n == 13698))
for p in s.parts:          # the hull: the big sheet with the decks, the keel, the wales
    if p.src == 1 and (p.n > 5000 or p is keel or p.n == 351 or p.mat.name == "Deck"):
        p.src = 100
s.hull({100}, first="Side", bottom=("Side",))
s.node("HullDetails", raised + s.take(lambda p: p.src in (1, LOW) and (max(abs(p.a.x), abs(p.b.x)) > 2.3 or p.c.y > 12 or p.c.y < -10.3)))
s.node("DeckFittings", posts + s.take(lambda p: p.src in (1, LOW)))
s.node("DeckDressing", s.take(lambda p: p.src in s.SPARS | s.ROPES))
s.finish()
