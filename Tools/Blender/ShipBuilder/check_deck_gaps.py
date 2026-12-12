# Deck-edge gap check (2026-12-12, MECHANICS.md M13.10): blender -b <ship>.blend -P check_deck_gaps.py
# Gaps at the deck edges of the Hull object (ship frame: x across, y along (+ aft), z up from the WL).
# A) outer deck edges vs the hull's inner side: horizontal gap at the edge's height (+2 cm / -3 cm), per deck region
# B) the deck ends at the open waist: vertical opening between a deck end and what is under it (bulkhead / gangway),
#    horizontal rays toward the deck end in 1 cm slices. Back faces count as holes (Unity culls them).
import bpy, bmesh, sys, math
from mathutils import Vector
from mathutils.bvhtree import BVHTree
ob = bpy.data.objects["Hull"]
bm = bmesh.new(); bm.from_mesh(ob.data); bm.faces.ensure_lookup_table()
mats = [m.name.split(".")[0] if m else "" for m in ob.data.materials]
deck = set(f for f in bm.faces if mats[f.material_index] == "Deck" and f.normal.z > 0.7)
verts = [v.co.copy() for v in bm.verts]
bvh_all = BVHTree.FromPolygons(verts, [[v.index for v in f.verts] for f in bm.faces])
bvh_o = BVHTree.FromPolygons(verts, [[v.index for v in f.verts] for f in bm.faces if f not in deck])
def first_front(bvh, o, d, maxd):
    t0 = 0.0; o = o.copy()
    while True:
        h = bvh.ray_cast(o, d, maxd - t0)
        if h[0] is None: return None
        t0 += h[3]
        if h[1].dot(d) < 0: return t0
        o = h[0] + d * 1e-4; t0 += 1e-4
bulk = [f for f in bm.faces if mats[f.material_index] == "PortLidRed" and abs(f.normal.y) > 0.9 and f.calc_area() > 1.0]
ends = sorted({(round(f.calc_center_median().y, 2), 1 if f.normal.y > 0 else -1) for f in bulk})
TOPZ = max((v.co.z for f in bulk for v in f.verts), default=0.0)
we = [e for e in ends]
W0 = min(e[0] for e in we[:2]) if len(we) >= 2 else None; W1 = max(e[0] for e in we[:2]) if len(we) >= 2 else None
def region(y, z):
    if W0 is None: return "deck"
    if y < W0 - 0.05: return "1 forecastle"
    if y > W1 + 0.05: return "3 quarterdeck/aft"
    return "2 waist gangway" if z > TOPZ - 0.6 else "2 waist floor"
A = {}; B = {}
for e in bm.edges:
    lf = [f for f in e.link_faces if f in deck]
    if len(lf) != 1: continue
    a, b = e.verts[0].co, e.verts[1].co; d = b - a
    if d.length < 1e-4: continue
    fc = lf[0].calc_center_median(); m = (a + b) / 2
    if abs(d.y) >= abs(d.x):
        if abs(m.x) < 1.0 or abs(fc.x) > abs(m.x) - 1e-4: continue
        s = 1 if m.x > 0 else -1
        for p in (a, m, b):
            g = -1
            for dz in (0.02, -0.03):
                t = first_front(bvh_o, Vector((0, p.y, p.z + dz)), Vector((s, 0, 0)), 40)
                g = max(g, (t - abs(p.x)) if t is not None else 99)
            A.setdefault((region(p.y, p.z), "port" if s > 0 else "stbd"), []).append((round(g, 3), round(p.y, 1), round(p.z, 2)))
    else:
        en = [en for en in ends if abs(en[0] - m.y) < 0.08]
        if not en: continue
        s = 1 if m.y > fc.y else -1
        if s != en[0][1]: continue
        for p in (a, m, b):
            op = 0
            for k_ in range(1, 41):
                o = Vector((p.x, p.y + s * 0.4, p.z - 0.01 * k_ + 0.005))
                if first_front(bvh_all, o, Vector((0, -s, 0)), 0.8) is None: op += 1
            B.setdefault((en[0][0], "port" if p.x > 0 else "stbd"), []).append((round(op * 0.01, 2), round(p.x, 2)))
print(f"GAP well ends y {W0} / {W1}, bulkhead top z {TOPZ:.2f}")
smax = 0
for k in sorted(A):
    ok = [t for t in A[k] if t[0] < 0.5]; bad = [t for t in A[k] if t[0] >= 0.5]
    mx = max(ok) if ok else (0, 0, 0); smax = max(smax, mx[0])
    print(f"GAP A {k[0]:18s} {k[1]}: max {mx[0] * 100:5.1f} cm (y {mx[1]}, z {mx[2]}), n {len(A[k])}" + (f", no wall/not outer: {len(bad)} e.g. {bad[:3]}" if bad else ""))
emax = 0
for k in sorted(B):
    mx = max(B[k]); emax = max(emax, mx[0])
    print(f"GAP B well end y {k[0]} {k[1]}: max opening {mx[0] * 100:4.0f} cm at x {mx[1]}, >2 cm at {sum(1 for g, _ in B[k] if g > 0.02)}/{len(B[k])} points")
print(f"GAP SUM side edges max {smax * 100:.1f} cm, well-end openings max {emax * 100:.0f} cm")
