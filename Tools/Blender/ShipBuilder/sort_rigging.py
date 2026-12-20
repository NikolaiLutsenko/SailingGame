"""The rigging of the two 17th-century models is one mesh: masts, yards, ropes, blocks and the old sails' gear. Here its loose parts get numbers of
their own by shape and place (source frame), so that ship_import.py can take them one kind at a time."""
import math
from mathutils import Vector
from mathutils.bvhtree import BVHTree
from ship_import import Part, verts_of

SPARS, YARDS, LATEEN, LADDERS, STANDING, LOW = 9001, 9002, 9003, 9004, 9005, 9006


def sort_rigging(s, src, ladders, yards, masts, low_z, lateen=(), drop=(), no_stays=()):
    """ladders: faces of the shrouds (real ropes with their ratlines); yards: (z, y) of their middles; masts: the y of each mast; low_z: what
    lies lower than this and is no rope stays with the hull; lateen: (faces, z0, z1) of the slanting yard; drop: (faces, z0, z1) of rolled
    sails; no_stays: faces of the ropes over the middle line that are no stays."""
    kept, gone = [], 0
    for p in s.parts:
        if p.src != src:
            kept.append(p)
            continue
        d = p.b - p.a
        L, vs = d.length, verts_of(p)
        wide = max(abs(p.a.x - s.cx), abs(p.b.x - s.cx))
        top = [v for v in vs if v.z > p.b.z - .1]
        near_mast = min(abs(p.c.y - y) for y in masts)
        if any(p.n == n and z0 < p.c.z < z1 for n, z0, z1 in drop):
            gone += 1
            continue
        if any(p.n == n and z0 < p.c.z < z1 for n, z0, z1 in lateen):
            p.src = LATEEN
        elif p.n in ladders and d.z > 3:
            p.src = LADDERS
        elif d.x > 4 and d.z < 1 and abs(p.c.x - s.cx) < .5:
            p.src = YARDS
        elif p.n in s.ROUND and L > 1.2 and wide < .8 and (d.z > d.x * 2 or d.y > 3) and not (d.x < .09 and d.y > .8):      # masts, poles, the bowsprit
            p.src = SPARS
        elif p.a.z > low_z - 1.5 and d.x < .4 and wide < .4 and d.y > 1.2 and d.z > .6 and (L < 2.6 or p.b.z < low_z + 2.2 or p.n in no_stays):
            gone += 1                                                                          # (tackles and halliards of the old sails)
            continue
        elif p.a.z > low_z - 1.5 and d.x < .4 and wide < .4 and d.y > 1.2 and d.z > .6:          # the stays, over the middle line
            p.src = STANDING
        elif L > 6 and p.a.z < low_z and sum(abs(v.x - s.cx) for v in top) / len(top) < 1.1:      # backstays
            p.src = STANDING
        elif L > 1.6 and d.x > .5 and not (abs(p.c.x - s.cx) < .5 and d.z < .7):                   # lifts, braces, sheets: made anew
            gone += 1
            continue
        elif any(abs(p.c.z - z) < 1 and abs(p.c.y - y) < 1 for z, y in yards) and wide < 5 and p.c.z > low_z:
            p.src = YARDS if wide > 1 else SPARS
        elif p.c.z < low_z:
            p.src = LOW
        elif wide < 1.4 and near_mast < 2.6:
            p.src = SPARS
        else:
            gone += 1
            continue
        kept.append(p)
    # blocks and ends of the old sails' ropes, low over the deck: what hangs on nothing goes
    bv, bf = [], []
    for p in kept:
        if p.src < 1000 and p.src not in s.SAILS or p.src in (YARDS, LATEEN) or p.src == SPARS and p.n in s.ROUND:
            for f in p.faces:
                bf.append(range(len(bv), len(bv) + len(f)))
                bv += [v for v, _ in f]
    tree = BVHTree.FromPolygons(bv, bf)
    low = [p for p in kept if p.src == LOW or p.src == SPARS and p.n not in s.ROUND]
    held = [p for p in low if any(tree.find_nearest(v, .06)[0] for v in verts_of(p))]
    loose = [p for p in low if not any(p is h for h in held)]
    touch = lambda p, q: all(p.a[i] - .04 < q.b[i] and q.a[i] - .04 < p.b[i] for i in range(3))
    while (more := [p for p in loose if any(touch(p, h) for h in held)]):
        held += more
        loose = [p for p in loose if not any(p is m for m in more)]
    ropes = [p for p in held if p.src == LOW and p.n <= 100 and (p.b - p.a).length > 1.6]
    print("[low] in the air", len(loose), "rope ends", len(ropes))
    out = {id(p) for p in loose + ropes}
    s.parts = [p for p in kept if id(p) not in out]
    print("[rigging]", {k: sum(p.src == k for p in kept) for k in (SPARS, YARDS, LATEEN, LADDERS, STANDING, LOW)}, "dropped", gone)


def new_stays(s, ends, r=.03):
    """The models' stays ended on the old sails; straight ones instead. ends: ((y, z), (y, z)) - on the mast and where each is made fast."""
    s.parts = [p for p in s.parts if not (p.src == STANDING and p.b.x - p.a.x < .4)]
    mat = next(p.mat for p in s.parts if p.src == YARDS)
    for (y0, z0), (y1, z1) in ends:
        a, b = Vector((s.cx, y0, z0)), Vector((s.cx, y1, z1))
        u = (b - a).normalized()
        e, f = Vector((1, 0, 0)), u.cross(Vector((1, 0, 0)))
        ring = [(e * math.cos(i * math.tau / 5) + f * math.sin(i * math.tau / 5)) * r for i in range(5)]
        p = Part()
        p.src, p.mat, p.done = STANDING, mat, False
        at = [a, a.lerp(b, .5), b]
        p.faces = [[(v, Vector((.02, .02))) for v in (c + ring[i], d + ring[i], d + ring[(i + 1) % 5], c + ring[(i + 1) % 5])] for c, d in zip(at, at[1:]) for i in range(5)]
        vs = verts_of(p)
        p.n, p.a, p.b = len(p.faces), *(Vector([g(v[i] for v in vs) for i in range(3)]) for g in (min, max))
        p.c = (p.a + p.b) / 2
        n = (p.faces[0][1][0] - p.faces[0][0][0]).cross(p.faces[0][2][0] - p.faces[0][0][0])
        if n.dot(ring[0] + ring[1]) < 0:
            p.faces = [q[::-1] for q in p.faces]
        s.parts.append(p)


def split_paint(s, side, other, keep):
    """One picture paints the sides and all that stands on them: what keep() leaves out gets a material of its own with the same picture, or
    the game would measure the hull (ShipHitZonesBuilder) with the head and the galleries."""
    old = s.mat(side)
    new = s.mats[s.prefix + other] = old.copy()
    new.name = s.prefix + other
    for p in s.parts:
        if p.mat == old and not keep(p):
            p.mat = new
