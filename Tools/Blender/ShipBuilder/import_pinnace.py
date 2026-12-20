"""The Dutch pinnace (#287): a finished model of seven meshes -> the node layout VictoryRigBuilder reads.

blender -b --factory-startup -P import_pinnace.py -- <source.glb> <our HMSVictory.gltf> <out dir>
The source.glb is made of the found .gltf by prepare_source.py (scale 1, the keel at -2.41).

The steps are ship_import.py's; here are this model's own numbers, in the SOURCE frame (metres, bow -Y, keel at z 0).
The model is drawn small for men (its doors are 1.36 m high): the ship is made 1.3 times larger, the guns and the wheel are not.
Her ports are shut in the model and she has no guns and no wheel: the ports are opened, the barrels run out of them.
"""
import sys, os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from ship_import import Ship
from sort_rigging import LADDERS, LOW, SPARS, STANDING, YARDS, new_stays, sort_rigging, split_paint

SRC, OURS, OUT = sys.argv[sys.argv.index("--") + 1:][:3]
WORDS = {"aft": 1, "deck": 2, "details": 3, "hull": 4, "interior": 5, "rigging": 6, "sails": 7}
Ship.ROUND = {60}
s = Ship(SRC, OURS, OUT, "Pinnace", "PN_", cx=0, oy=0, wl=3.3, grow=1.3, number=lambda o: WORDS[o.name.split("_")[-1]],
         mat_names={f"ship_pinnace_{w}_diff_2k": n for w, n in (("aft", "RailAft"), ("deck", "FittingsDeck"), ("details", "FittingsDetails"), ("hull", "Side"), ("interior", "Inside"), ("rigging", "Spar"))},
         sails={7}, shrouds=set(), nets=set(), guns=set(), standing={STANDING}, running=set(), spars={SPARS, YARDS})
FORE, MAIN, MIZZEN = -9.15, 1.65, 11.5
sort_rigging(s, 6, ladders={968, 1920, 920, 495, 896}, yards=[(13.2, -9.4), (19.2, -9.7), (23.1, -9.7), (14.0, 1.5), (20.65, 1.3), (26.4, 1.55), (14.5, 11.4), (20.2, 11.3), (24.0, 11.5)],
             masts=(FORE, MAIN, MIZZEN), low_z=9.2)
for p in s.parts:
    if p.src in (STANDING, SPARS) and p.c.y > 14:
        p.src = LOW
new_stays(s, [((-9.6, 15.4), (-16.8, 9.0)), ((-9.75, 24.2), (-20.4, 10.8)), ((1.2, 17.9), (-8.9, 7.9)), ((1.4, 27.3), (-9.2, 15.9)), ((11.0, 16.4), (2.0, 9.0)), ((11.2, 24.9), (1.9, 18.4))])
s.parts = [p for p in s.parts if not (p.src == 5 and 60 < p.n < 151 and p.b.z - p.a.z > 3.4)]      # (the frames and the ceiling of the hold: nobody sees them)
split_paint(s, "Side", "Rail", lambda p: p.n > 580 and p.c.z < 6)
s.planks({2, 5}, lambda c: abs(c.x) < 3.9 and (-14.4 < c.y < -6 and 5.3 < c.z < 7.2 or -6.5 < c.y < 3.2 and 5.3 < c.z < 5.45 or .9 < c.y < 13.1 and 7.2 < c.z < 8.5 or 13.3 < c.y < 18 and 9.7 < c.z < 11.5))
s.deck()

lids = [p for p in s.parts if p.src == 4 and p.n == 12 and .6 < p.b.y - p.a.y < .85 and .6 < p.b.z - p.a.z < .8 and p.b.x - p.a.x < .5]
ports = sorted({(round(p.c.y, 2), round(p.c.z, 2)) for p in lids if p.c.x > 0})
LOWER, UPPER = [q for q in ports if q[1] < 5], [q for q in ports if q[1] > 5]
print("[lids]", len(lids), LOWER, UPPER)
raised, at = s.open_ports(LOWER + UPPER, lids, w=.74, h=.7)
lower, upper = at[:len(LOWER)], at[len(LOWER):]
waist = [p for p in upper if -6.2 < p[0] < .8]
# behind the closed sides barrels alone, our Victory's upper and quarterdeck guns; on the open decks small guns on their carriages, with men:
# in the waist's ports and in the rails' round openings
OPENINGS = [(-10.6, 3.35), (-7.7, 3.6), (5.35, 3.6), (8.0, 3.45)]
s.guns([("Lower", 1.3, .17, [(y, x + .62, z - .04, 0) for y, x, z in lower], lambda y: None),
        ("Upper", 1.1, .15, [(y, x + .52, z - .04, 0) for y, x, z in upper if not -6.2 < y < .8], lambda y: None),
        ("Waist", .85, .12, [(y, x + .4, z, 0) for y, x, z in waist], lambda y: "deck"),
        ("Quarter", .85, .12, [(y, x + .35, s.deck_z(y, 2.2) + .55, 0) for y, x in OPENINGS], lambda y: "deck")])

s.masts({"Fore": dict(y=(FORE - .4, FORE + .4), lower=(SPARS, 60, -9.6, -8.8, 10.5, 13), top=(14.9, 16.9), cross=(24.0, 24.3), pole=SPARS),
         "Main": dict(y=(MAIN - .4, MAIN + .4), lower=(SPARS, 60, 1.2, 2.1, 11, 14), top=(17.4, 19.4), cross=(27.2, 27.5), pole=SPARS),
         "Mizzen": dict(y=(MIZZEN - .4, MIZZEN + .4), lower=(SPARS, 60, 11, 12, 12, 14), top=(16.0, 18.0), cross=(24.8, 25.2), pole=SPARS)},
        [("Yard_Fore_Course", (YARDS,), 13, 13.5), ("Yard_Fore_Topsail", (YARDS,), 19, 19.4), ("Yard_Fore_Topgallant", (YARDS,), 23, 23.3),
         ("Yard_Main_Course", (YARDS,), 13.9, 14.2), ("Yard_Main_Topsail", (YARDS,), 20.4, 20.9), ("Yard_Main_Topgallant", (YARDS,), 26.2, 26.6),
         ("Yard_Mizzen_Crossjack", (YARDS,), 14.4, 14.7), ("Yard_Mizzen_Topsail", (YARDS,), 20.1, 20.4), ("Yard_Mizzen_Topgallant", (YARDS,), 23.9, 24.1)],
        boom_srcs=set(), deck_y=-6.1)
s.unknot(LADDERS, 9100)
s.shrouds(deck_top=10, tubes={9100})
staff = max((p for p in s.parts if p.src in (SPARS, LOW) and p.n == 60 and p.c.y < -17.5 and p.b.z > 10), key=lambda p: p.b.z)
s.bowsprit([s.part({SPARS}, 60, -17.5, -15.5, 8, 9.5)], [staff], s.part({YARDS}, 252, -18.6, -18, 8.6, 9.1), heel_y=-13.5)
rims = {mn: max((p for p in s.parts if p.src == SPARS and p.n == 76 and abs(p.c.z - z) < .4), key=lambda p: p.b.x - p.a.x) for mn, z in (("Fore", 15.37), ("Main", 17.86), ("Mizzen", 16.53))}
s.tops(rim_n=rims)
s.stays(bow_y=-12, rail_z=9)
s.running(quarter=(1.8, 16.8, 11.0))
s.fore_and_aft([])

for p in s.parts:
    if p.src == 4 and p.n == 139:
        p.src = 1000
s.rudder({1000}, irons=set(), head_z=4.8)
posts = s.wheel(10.1, lambda p: False)
s.node("Figurehead", s.take(lambda p: p.src == 3 and p.n == 13699))
for p in s.parts:          # the hull: the sides with the keel, the decks, the lining of the bulwarks
    if p.src == 4 and p.n > 580 and p.c.z < 6 or p.src == 5 and p.n > 1000 or p.mat and p.mat.name == "Deck":
        p.src = 100
s.hull({100}, first="Side", bottom=("Side",))
s.node("HullDetails", raised + s.take(lambda p: p.src in (1, 4) or p.src in (3, LOW) and (max(abs(p.a.x), abs(p.b.x)) > 2.9 or p.c.y > 13 or p.c.y < -12.5)))
s.node("DeckFittings", posts + s.take(lambda p: p.src in (2, 3, 5, LOW)))
s.node("DeckDressing", s.take(lambda p: p.src in s.SPARS | s.ROPES))
s.finish()
