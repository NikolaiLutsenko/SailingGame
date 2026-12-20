"""HMS Implacable (#273): a finished model (one node per material, no names) -> the node layout VictoryRigBuilder reads.

blender -b --factory-startup -P import_implacable.py -- <source.glb> <our HMSVictory.gltf> <out dir>

The same job as import_victory_v2.py (what can go wrong: ShipProjects/HMS_Victory_V2/NOTES.md), with this model's own numbers.
Source frame: metres, bow -Y, up Z, centre line x = CX. Ours: origin on the waterline amidships, bow -Y, up Z.
Every mesh is split into loose parts; a part goes to a node by where it is (the numbers below are in the SOURCE frame).
The guns are our old Victory's meshes (the user, 2026-12-20), one size for each calibre, in the places of the model's own.
"""
import bpy, bmesh, sys, os, json, math, hashlib, shutil
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree
from collections import defaultdict

SAIL_SRC = {1, 2, 3, 7, 127, 128, 131, 132, 133, 134, 135, 136, 138, 140, 141, 146, 147, 149, 152}
NET, SHROUD, GUN_SRC, ROPES = 122, {123, 124}, set(range(9, 99)), (8, 118)      # (8: running ropes, 118: standing)
args = sys.argv[sys.argv.index("--") + 1:]
SRC, OURS, OUT = args[:3]
CX, OY, WL = 15.535, 49.5, 7.0          # WL: the keel 7.0 m under it, half a metre under the edge of the copper
OFF = Vector((-CX, -OY, -WL))
NAME = "HMSImplacable"
TEX = os.path.join(OUT, "textures")
os.makedirs(TEX, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=SRC)
bpy.context.view_layer.update()
src = {o.name.split("_")[-1]: o for o in bpy.data.objects if o.type == "MESH"}
first = set(bpy.data.objects)
bpy.ops.import_scene.gltf(filepath=OURS)
bpy.context.view_layer.update()
ours = {o.name: o for o in bpy.data.objects if o not in first}
for n, o in ours.items():          # free their names for the new ship's nodes
    o.name = "ours_" + n
    if o.data:
        o.data.name = "ours_" + n
OURS_URI = {}
for im in json.load(open(OURS, encoding="utf-8"))["images"]:
    OURS_URI[os.path.basename(im["uri"])] = os.path.normpath(os.path.join(os.path.dirname(OURS), im["uri"]))

# ---------------------------------------------------------------- materials: one per picture
MAT_NAMES = {"bort_coper": "SideCopper", "board_wood_s": "SideOchre", "board_wood_s.001": "SideBlack", "bort_inner_sm": "InsideRed",
             "bort_inside": "Inside", "masts_constructor_d": "SparBlack", "masts_constructor_d.001": "SparOchre", "rail_wood_001_s": "RailBlack",
             "rail_wood_001_s.001": "RailOchre", "tmr_custom_color": "Fittings", "imp_decor_color": "Carving", "imp_figurehead_color": "FigureHead",
             "deck_02": "Deck", "lamp_d": "Lantern", "z_glass_dirt_01": "SternGlass", "rope_black_sm": "RopeBlack"}
mats, by_hash = {}, {}


def picture(o):
    for n in o.data.materials[0].node_tree.nodes:
        if n.type == "TEX_IMAGE" and n.image:
            return n.image
    return None


def new_mat(name, im):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    b = m.node_tree.nodes["Principled BSDF"]
    b.inputs["Roughness"].default_value = 0.8
    if im:
        t = m.node_tree.nodes.new("ShaderNodeTexImage")
        t.image = im
        m.node_tree.links.new(t.outputs["Color"], b.inputs["Base Color"])
    return m

def mat_of(o):
    im = picture(o)
    if im.name not in MAT_NAMES:      # sails, nets and shrouds: made anew
        return None
    h = hashlib.md5(im.packed_file.data).hexdigest()
    if h not in by_hash:
        n = "IM_" + MAT_NAMES[im.name]
        if n == "IM_Carving" and n in mats:      # (the same picture twice, as .png and as .jpeg)
            by_hash[h] = mats[n]
            return mats[n]
        f = os.path.join(TEX, n + "_baseColor.png")
        im.filepath_raw = f
        im.file_format = "PNG"
        im.save()
        by_hash[h] = mats[n] = new_mat(n, bpy.data.images.load(f))
        print("[mat]", n, im.name, tuple(im.size))
    return by_hash[h]


def our_mat(n):
    return bpy.data.materials[n]


# ---------------------------------------------------------------- loose parts
class Part:
    __slots__ = ("faces", "mat", "src", "a", "b", "c", "n", "done")


parts = []
for k in sorted(src, key=int):
    o = src[k]
    m = mat_of(o)
    bm = bmesh.new()
    bm.from_mesh(o.data)
    bm.transform(o.matrix_world)
    bm.verts.index_update()
    # islands by position (the mesh is split along its UV seams)
    key, root, ids = {}, [], []

    def find(i):
        while root[i] != i:
            root[i] = root[root[i]]
            i = root[i]
        return i
    for v in bm.verts:
        q = (round(v.co.x / .004), round(v.co.y / .004), round(v.co.z / .004))
        if q not in key:
            key[q] = len(root)
            root.append(len(root))
        ids.append(key[q])
    for f in bm.faces:
        r = [ids[v.index] for v in f.verts]
        for x in r[1:]:
            root[find(x)] = find(r[0])
    groups = defaultdict(list)
    for f in bm.faces:
        groups[find(ids[f.verts[0].index])].append(f)
    uv = bm.loops.layers.uv.active
    for fs in groups.values():
        p = Part()
        p.src, p.mat, p.n, p.done = int(k), m, len(fs), False
        vs = [v.co for f in fs for v in f.verts]
        p.a = Vector([min(v[i] for v in vs) for i in range(3)])
        p.b = Vector([max(v[i] for v in vs) for i in range(3)])
        p.c = (p.a + p.b) / 2
        p.faces = [[(l.vert.co.copy(), l[uv].uv.copy() if uv else Vector((0, 0))) for l in f.loops] for f in fs]
        parts.append(p)
    bm.free()
print("[parts]", len(parts))

# ---------------------------------------------------------------- which side is out
# The source was drawn two-sided: whole sheets face inwards, their normals too, and the ship's shader draws one side. Every
# loose part gets one winding, and rays tell which of its sides sees the sky; a thin sheet open on both sides is doubled.
DIRS = [Vector((math.sqrt(1 - z * z) * math.cos(i * 2.39996), math.sqrt(1 - z * z) * math.sin(i * 2.39996), z))
        for i, z in ((i, (i + .5) / 14) for i in range(14))]
SEE_THROUGH = SAIL_SRC | SHROUD | GUN_SRC | {NET}
bv, bf = [], []
for p in parts:
    if p.src not in SEE_THROUGH:
        for f in p.faces:
            bf.append(range(len(bv), len(bv) + len(f)))
            bv += [v for v, _ in f]
TREE = BVHTree.FromPolygons(bv, bf)


def openness(c, n):
    """(share of rays that reach the sky, mean free way up to 10 m) over the side n of a face"""
    q = n.to_track_quat("Z", "Y")
    sky = way = 0
    for d in DIRS:
        h = TREE.ray_cast(c + n * .004, q @ d, 70)
        sky += h[0] is None
        way += min(h[3], 10) if h[0] is not None else 10
    return sky / len(DIRS), way / len(DIRS)


turned = doubled = 0
for p in parts:
    if p.src in SEE_THROUGH:
        continue
    bm, vmap, fmap = bmesh.new(), {}, []
    for i, f in enumerate(p.faces):
        vs = []
        for v, _ in f:
            q = (round(v.x / .004), round(v.y / .004), round(v.z / .004))
            if q not in vmap:
                vmap[q] = bm.verts.new(v)
            vs.append(vmap[q])
        try:
            fmap.append((bm.faces.new(vs), vs))
        except ValueError:                     # no area, or its twin
            fmap.append(None)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.normal_update()
    live = [(i, m[0]) for i, m in enumerate(fmap) if m and m[0].calc_area() > 1e-7]
    sample = sorted(live, key=lambda x: -x[1].calc_area())[:24]
    vote = 0
    for _, f in sample:
        (s0, w0), (s1, w1) = openness(f.calc_center_median(), f.normal), openness(f.calc_center_median(), -f.normal)
        vote += f.calc_area() * ((s0 - s1) * 10 + (w0 - w1) * .1)
    sheet = any(len(e.link_faces) == 1 for e in bm.edges)
    out = []
    for i, f in live:
        src_f, (bf_, order) = p.faces[i], fmap[i]
        # bmesh may have turned the face: does its loop order still run as ours?
        lv = [l.vert for l in bf_.loops]
        k0 = lv.index(order[0])
        same = lv[(k0 + 1) % len(lv)] == order[1]
        face = src_f if same == (vote >= 0) else src_f[::-1]
        turned += face is not src_f
        out.append(face)
        if sheet and openness(f.calc_center_median(), f.normal if vote < 0 else -f.normal)[0] > .1:
            out.append(face[::-1])
            doubled += 1
    p.faces = out
    bm.free()
print("[sides] faces turned", turned, "doubled", doubled)

# ---------------------------------------------------------------- the decks: our Victory's planks, as on Victory V2
# her material and her scale: 4 m a tile, U along the ship
DECK = our_mat("Deck")
dv, df = [], []
for p in parts:
    if p.mat == mats["IM_Deck"]:
        p.mat = DECK
        for k, f in enumerate(p.faces):
            df.append(range(len(dv), len(dv) + len(f)))
            dv += [v for v, _ in f]
            n = (f[1][0] - f[0][0]).cross(f[2][0] - f[0][0])
            flat, side = abs(n.z) > max(abs(n.x), abs(n.y)), abs(n.x) > abs(n.y)
            p.faces[k] = [(v, Vector(((v.y + OFF.y) / 4, (v.x + OFF.x) / 4) if flat else ((v.y if side else v.x) / 4, v.z / 4))) for v, _ in f]
os.remove(os.path.join(TEX, "IM_Deck_baseColor.png"))
DECK_TREE = BVHTree.FromPolygons(dv, df)


def deck_z(y, x=CX + .01):
    hit = DECK_TREE.ray_cast(Vector((x, y, 22)), Vector((0, 0, -1)))[0]
    return hit.z if hit else 0          # (0: through the hatches of every deck)


# ---------------------------------------------------------------- building nodes
scene = bpy.context.scene
root_ob = bpy.data.objects.new(NAME, None)
scene.collection.objects.link(root_ob)
made = {}
WORLD = {NAME: Matrix()}


def place(ob, parent, world):
    ob.parent = parent or root_ob
    ob.matrix_parent_inverse = Matrix()
    ob.matrix_basis = WORLD.get(ob.parent.name, Matrix()).inverted() @ world
    WORLD[ob.name] = world


def rot_frame(up):
    """Local Z along a spar, local X athwartships."""
    z = Vector(up).normalized()
    y = z.cross(Vector((1, 0, 0))).normalized()
    return Matrix((y.cross(z), y, z)).transposed().to_4x4()


def build_mesh(name, faces, inv=Matrix(), smooth=40):
    """faces: [(material, [(co, uv)])]; inv takes them to the mesh's own frame."""
    names, verts, vl, fl, uvs, mi, seen = [], {}, [], [], [], [], set()
    for m, f in faces:
        idx = []
        c = [tuple(round(x, 4) for x in co) for co, _ in f]
        key = frozenset(c)
        back = key in seen
        seen.add(key)
        for co, _ in f:
            q = (round(co.x, 4), round(co.y, 4), round(co.z, 4), back)
            if q not in verts:
                verts[q] = len(vl)
                vl.append(inv @ co)
            idx.append(verts[q])
        if len(set(idx)) < len(idx):
            continue
        if m not in names:
            names.append(m)
        fl.append(idx)
        uvs.extend([u for _, u in f])
        mi.append(names.index(m))
    me = bpy.data.meshes.new(name)
    me.from_pydata(vl, [], fl)
    for m in names:
        me.materials.append(m)
    me.polygons.foreach_set("material_index", mi)
    layer = me.uv_layers.new(name="UVMap")
    layer.data.foreach_set("uv", [c for u in uvs for c in u])
    me.polygons.foreach_set("use_smooth", [True] * len(fl))
    me.set_sharp_from_angle(angle=math.radians(smooth))
    return me


def add(name, me, parent, world):
    ob = bpy.data.objects.new(name, me)
    scene.collection.objects.link(ob)
    if ob.name != name:
        raise RuntimeError(f"name taken: {name}")
    place(ob, parent, world)
    made[name] = ob
    return ob


def node(name, faces, parent=None, world=Matrix()):
    if not faces:
        print("[empty]", name)
        return None
    return add(name, build_mesh(name, faces, world.inverted()), parent, world)


def take(sel, xf=None):
    """The faces of every free part that sel() picks, moved to our ship space; the parts are used up."""
    out = []
    for p in parts:
        if p.done or not sel(p):
            continue
        p.done = True
        for f in p.faces:
            out.append((p.mat, [((xf @ v if xf else v) + OFF, u) for v, u in f]))
    return out


def rope(a, b, r, mat, segs=3, uvs=2.0):
    a, b = Vector(a), Vector(b)
    L = (b - a).length
    if L < 1e-3:
        return []
    z = (b - a) / L
    x = z.orthogonal().normalized()
    y = z.cross(x)
    ring = [(x * math.cos(t) + y * math.sin(t)) * r for t in (2 * math.pi * i / segs for i in range(segs))]
    out = []
    for i in range(segs):
        j = (i + 1) % segs
        out.append((mat, [(a + ring[i], Vector((i / segs, 0))), (a + ring[j], Vector(((i + 1) / segs, 0))),
                          (b + ring[j], Vector(((i + 1) / segs, L / uvs))), (b + ring[i], Vector((i / segs, L / uvs)))]))
    return out


def v3(v):
    return [round(v.x, 4), round(v.y, 4), round(v.z, 4)]


def verts_of(p):
    return [v for f in p.faces for v, _ in f]


def mean(vs):
    vs = list(vs)
    return sum(vs, Vector()) / len(vs)


def part(srcs, n, y0, y1, z0, z1):
    r = [p for p in parts if p.src in srcs and p.n == n and y0 <= p.c.y <= y1 and z0 <= p.c.z <= z1]
    if not r:
        raise RuntimeError(f"part not found {srcs} {n} {y0} {y1} {z0} {z1}")
    return max(r, key=lambda p: (p.b - p.a).length)


ROPE = our_mat("Rope")
# the canvas alone (#280): the sheets lie in the sails' own meshes, a rope's faces are narrow (80 faces: the stay a jib hangs on)
sail_cloth = {}
for p in parts:
    if p.src in SAIL_SRC and p.n != 80:
        sail_cloth.setdefault(p.src, []).extend(v for f in p.faces if min((a[0] - b[0]).length for a, b in zip(f, f[1:] + f[:1])) > .16 for v, _ in f)
for p in parts:
    if p.src in SAIL_SRC:
        p.done = True

# ---------------------------------------------------------------- guns: the model's 90 places, our old Victory's meshes
# Both meshes lie along +X out of the port, the origin on the bore's axis at the breech, 2.381 long at scale 1. "Cannon" = the full
# gun of the open decks (ShipGunCrews gives it its men), "Lite" = the barrel alone (closed decks)
FULL, LITE = ours["Cannon_L_Quarter_01"].data, ours["Cannon_L_Lower_01"].data
assert [sum(len(f.vertices) - 2 for f in m.polygons) for m in (FULL, LITE)] == [1608, 370]
FULL.name, LITE.name = "AleksandrCannon", "AleksandrCannonLite"      # (their own names again: the game knows a closed deck's gun by "Lite")
assert (FULL.name, LITE.name) == ("AleksandrCannon", "AleksandrCannonLite")
GUN_L, TRUCKS = 2.381, .926
ROOF_Y = 65.7            # the poop's fore edge: abaft it the quarterdeck's guns stand under a roof
# the waist is open: the upper deck and its guns are seen through a well in the deck above
low = [y / 10 for y in range(330, 535, 5) if max(deck_z(y / 10, CX + x) for x in (-2.0, 2.0)) < 11.3]
WELL = (min(low), max(low))
print("[well]", WELL, "half width", max(x / 10 for x in range(10, 70) if deck_z(sum(WELL) / 2, CX + x / 10) < 11.3), "deck in it", round(deck_z(sum(WELL) / 2, CX + 2) - WL, 2))
places = defaultdict(list)
for k in sorted(GUN_SRC):
    ps = [p for p in parts if p.src == k]
    barrel = max(ps, key=lambda p: (p.b.x - p.a.x, p.n))
    for p in ps:
        p.done = True
    if barrel.c.x > CX:
        vs = verts_of(barrel)
        tip, back = mean(v for v in vs if v.x > barrel.b.x - .2), mean(v for v in vs if v.x < barrel.a.x + .4)
        z = (tip.z + back.z) / 2
        row = "Lower" if z < 9.6 and min(p.a.z for p in ps) < 9 else "Upper" if min(p.a.z for p in ps) < 11.5 else "Quarter" if min(p.a.z for p in ps) < 14 else "Poop"
        places[row].append((back.y * .25 + tip.y * .75, barrel.b.x, z, min(p.a.z for p in ps)))
CANNONS, GUNS = [], []
# scale: 32-pounders as Victory's lower deck, 18-pounders as her upper one (12), the light ones as her quarterdeck's
for nm, sc, rad in (("Lower", 1.26, .2), ("Upper", 1.134, .17), ("Quarter", .84, .15), ("Poop", .76, .14)):
    L = GUN_L * sc
    for i, (y, tipx, z, foot) in enumerate(sorted(places[nm]), 1):
        waist = nm == "Upper" and WELL[0] - .5 < y < WELL[1] + .5
        full, sz = waist or nm == "Poop" or (nm == "Quarter" and y < ROOF_Y), sc
        if waist:            # a lower carriage, as on HMS Ajax: the bore rises by 15 cm at most, or it would leave the port
            sz = min(sc, (z - foot + .15) / TRUCKS)
            print("[gun] waist", i, "bore over the trucks", round(z - foot, 2), "->", round(TRUCKS * sz, 2), "height scale", round(sz / sc, 2))
            z = foot + TRUCKS * sz
        elif full:
            dz = deck_z(y, tipx - L * .75) + TRUCKS * sc - z
            if i == 1 or abs(dz) > .12:
                print("[gun]", nm, i, "the bore moves by", round(dz, 2), "to stand on the deck")
            z += dz
        for sd, sg in (("L", 1), ("R", -1)):
            pos = Vector((sg * (tipx - CX - L), y - OY, z - WL))
            n = f"Cannon_{sd}_{nm}_{i:02d}"
            GUNS.append((n, FULL if full else LITE, pos, sg, (sc, sc, sz)))
            CANNONS.append({"node": n, "side": "Port" if sg > 0 else "Starboard", "breech": v3(pos),
                            "muzzle": v3(pos + Vector((sg * L, 0, 0))), "radius": rad})
print("[guns] per side", {k: len(v) for k, v in places.items()}, "all", len(CANNONS))
for n, me, pos, sg, sc in GUNS:
    add(n, me, None, Matrix.Translation(pos) @ (Matrix.Rotation(math.pi, 4, "Z") if sg < 0 else Matrix()) @ Matrix.Diagonal((*sc, 1)))

# ---------------------------------------------------------------- masts
MASTS = {   # the lower mast's own part, the belt of y on deck, the top and the crosstrees (z)
    "Fore": dict(y=(27, 30), lower=(121, 84, 28, 29.5, 15, 25), top=(26.8, 33.5), cross=(44.1, 46.8)),
    "Main": dict(y=(51.5, 54.5), lower=(121, 72, 52, 54, 15, 25), top=(28.8, 34.7), cross=(47.4, 50.4)),
    "Mizzen": dict(y=(67, 69.5), lower=(119, 72, 67.5, 69.5, 15, 25), top=(25.1, 30.9), cross=(39.1, 41.95)),
}
SPAR = {119, 120, 121, 125, 126, 129, 130, 137, 139, 142, 143, 144, 145, 148, 150, 151}
for M in MASTS.values():
    M["deck"] = max(deck_z(M["y"][1] + d, CX + x) for d in (0, .6) for x in (-1.3, 1.3))      # (beside the mast: a hatch lies right abaft the main)
RIG = {"masts": [], "sails": [], "ropes": [], "cannons": CANNONS, "deck_z": round(deck_z(58.7) - WL, 3), "rudder": "Rudder"}
print("[decks] at the masts", {k: round(M["deck"], 2) for k, M in MASTS.items()}, "deck_z", RIG["deck_z"])

YARDS = [("Yard_Fore_Course", (125, 126), 0, 99), ("Yard_Fore_Topsail", (129, 130), 0, 99), ("Yard_Fore_Topgallant", (137,), 0, 99),
         ("Yard_Main_Course", (144, 145), 0, 99), ("Yard_Main_Topsail", (142, 143), 0, 99), ("Yard_Main_Topgallant", (148,), 0, 99),
         ("Yard_Mizzen_Crossjack", (150,), 0, 32), ("Yard_Mizzen_Topsail", (150,), 32, 99), ("Yard_Mizzen_Topgallant", (151,), 0, 99)]
yard_info, booms = {}, {}
for n, s, z0, z1 in YARDS:
    ps = [p for p in parts if p.src in s and z0 <= p.c.z <= z1]
    spar = max((p for p in ps if p.a.x < CX < p.b.x), key=lambda p: p.b.x - p.a.x)
    half = max(p.b.x for p in ps if p.src in SPAR - {125, 130, 143, 144}) - CX       # (the yardarms are parts of their own)
    ps = [p for p in ps if abs(p.c.z - spar.c.z) < 1.3]       # (the lifts' upper blocks are the mast's)
    booms[n] = {id(p) for p in ps if p.src in (125, 130, 143, 144)}
    # the footropes under the yard (the lifts, 16 triangles each, are made anew: they follow the yard)
    ps += [p for p in parts if p.src in ROPES and not (p.n == 8 and (p.b - p.a).length > 3) and (p.b - p.a).length < 16 and abs(p.c.y - spar.c.y) < 1.2 and spar.c.z - 2.8 < p.c.z < spar.c.z + .8]
    yard_info[n] = (Vector((CX, spar.c.y, spar.c.z)), half, {id(p) for p in ps})
    print("[yard]", n, "half", round(half, 2), "z", round(spar.c.z - WL, 2), "parts", len(ps), "booms", len(booms[n]))
for p in parts:          # what hung on the yardarms (lifts, braces, the old sails' ropes) is made anew: it follows the yards
    if p.src == 8 and not any(id(p) in i for _, _, i in yard_info.values()) and any(v.z > 20 and abs(v.x - CX) > 3 for v in verts_of(p)):
        p.done = True

mast_M = {}
mast_ob, TOP_PT = {}, {}
for mn, M in MASTS.items():
    lp = part({M["lower"][0]}, *M["lower"][1:])
    vs = verts_of(lp)
    a, b = mean(v for v in vs if v.z < lp.a.z + .5), mean(v for v in vs if v.z > lp.b.z - .5)
    a.x = b.x = CX
    up = (b - a).normalized()
    base = a + up * ((M["deck"] - a.z) / up.z)
    mast_M[mn] = (Matrix.Translation(base + OFF) @ rot_frame(up), base, up)
    tp = max((p for p in parts if p.src == 119 and M["y"][0] - 1 < p.c.y < M["y"][1] + 1), key=lambda p: p.b.z)
    top_pt = mean(v for v in verts_of(tp) if v.z > tp.b.z - .1)
    TOP_PT[mn] = top_pt
    mast_ob[mn] = node(f"Mast_{mn}", take(lambda p: p is lp), None, mast_M[mn][0])
    RIG["masts"].append({"name": mn, "node": f"Mast_{mn}", "base": v3(base + OFF),
                         "break_z": round(M["deck"] - WL + 2.1, 3), "top": v3(top_pt + OFF)})
    print("[mast]", mn, "base", v3(base + OFF), "rake", round(math.degrees(math.atan2(up.y, up.z)), 2), "top", v3(top_pt + OFF))


def mast_y(mn, z):
    """The mast with its topmasts (they stand before the lower mast): its y at a height."""
    a, b = mast_M[mn][1], TOP_PT[mn]
    return a.y + (b.y - a.y) * (z - a.z) / (b.z - a.z)


def mast_rot(mn):
    return mast_M[mn][0].to_3x3().to_4x4()


def copy_sail(our_yard, yard_ob, half):
    """Our furled canvas, as long as this yard, lying on it as on ours."""
    s, y = ours[our_yard.replace("Yard_", "Sail_")], ours[our_yard]
    me = s.data.copy()
    n = yard_ob.name.replace("Yard_", "Sail_")
    me.name = n
    me.transform(Matrix.Diagonal((half * .82 / max(abs(v.co.x) for v in s.data.vertices), 1, 1, 1)))
    add(n, me, yard_ob, WORLD[yard_ob.name] @ (y.matrix_world.inverted() @ s.matrix_world))


YARD_OB = []
for n, *_ in YARDS:
    mn = n.split("_")[1]
    c, half, ids = yard_info[n]
    ob = node(n, take(lambda p: id(p) in ids - booms[n]), mast_ob[mn], Matrix.Translation(c + OFF) @ mast_rot(mn))
    if booms[n]:      # (the sail is as wide as the yard's own mesh)
        node(n.replace("Yard_", "StunsailBooms_"), take(lambda p: id(p) in booms[n]), ob, WORLD[n])
    copy_sail(n, ob, half)
    YARD_OB.append((ob, half, mn))

spars = {}
for n, sel in (("Boom_Mizzen", part({139}, 70, 70, 85, 16, 18)), ("Gaff_Mizzen", part({139}, 70, 70, 85, 24, 37))):
    vs = verts_of(sel)
    a, b = mean(v for v in vs if v.y < sel.a.y + .4), mean(v for v in vs if v.y > sel.b.y - .4)
    a.x = b.x = CX
    x = (b - a).normalized()
    y = Vector((0, 0, 1)).cross(x).normalized()
    W = Matrix.Translation(a + OFF) @ Matrix((x, y, x.cross(y))).transposed().to_4x4()
    z0, z1 = (16, 18.6) if n[0] == "B" else (23.4, 37.5)
    node(n, take(lambda p: p.src == 139 and z0 < p.c.z < z1), mast_ob["Mizzen"], W)
    spars[n] = (a + OFF, b + OFF)
ga, gb = spars["Gaff_Mizzen"]
ba, bb = spars["Boom_Mizzen"]
s = ours["Sail_Mizzen_Spanker"]
me = s.data.copy()
me.name = "Sail_Mizzen_Spanker"
me.transform(Matrix.Diagonal(((gb - ga).length * .9 / max(v.co.x for v in me.vertices), 1, 1, 1)))
add("Sail_Mizzen_Spanker", me, made["Gaff_Mizzen"], WORLD["Gaff_Mizzen"] @ (ours["Gaff_Mizzen"].matrix_world.inverted() @ s.matrix_world))

# ---------------------------------------------------------------- shrouds
# The source's are flat pictures of ropes whose transparency is lost (and the ship's shader has none): real ropes instead.
# Every strip of a sheet lies between two ropes: the edges that run along V are the ropes
lines_of = defaultdict(list)
for p in parts:
    if p.src not in SHROUD:
        continue
    p.done = True
    link, at = defaultdict(set), {}
    for f in p.faces:
        for (v, u), (w, t) in zip(f, f[1:] + f[:1]):
            if abs(u.x - t.x) < .02 and abs(u.y - t.y) > .05:
                i, j = tuple(round(c, 2) for c in v), tuple(round(c, 2) for c in w)
                at[i], at[j] = v, w
                link[i].add(j)
                link[j].add(i)
    seen = set()
    for i in link:
        if i in seen:
            continue
        chain, todo = [], [i]
        seen.add(i)
        while todo:
            c = todo.pop()
            chain.append(at[c])
            for w in link[c] - seen:
                seen.add(w)
                todo.append(w)
        lo, hi = min(chain, key=lambda v: v.z), max(chain, key=lambda v: v.z)
        mn = min(MASTS, key=lambda m: abs(mast_y(m, hi.z) - hi.y))
        # (tier: the lower shrouds, the topmast's, the topgallant's, the futtocks under a top)
        zt, zc = MASTS[mn]["top"], MASTS[mn]["cross"]
        tier = 0 if lo.z < 18 else 3 if hi.z < zt[1] - .4 and lo.z < zt[0] else 1 if lo.z < zc[0] - 4 else 2
        lines_of[mn, lo.x > CX, tier].append((lo, hi))
rope_count = 0
shroud_faces = defaultdict(list)
for (mn, side, tier), lines in sorted(lines_of.items()):
    lines.sort(key=lambda l: l[0].y)
    uniq, gap = [], (.22, .16, .12, .12)[tier]
    for l in lines:
        if not uniq or (l[0] - uniq[-1][0]).length > gap:
            uniq.append(l)
    faces = shroud_faces[mn]
    for a, b in uniq:
        faces += rope(a + OFF, b + OFF, (.04, .03, .024, .03)[tier], ROPE, 4)
    if tier < 2 and len(uniq) > 1:
        z0, z1 = max(a.z for a, _ in uniq) + .5, min(b.z for _, b in uniq) - .9
        k = int((z1 - z0) / .42)
        for i in range(k + 1):
            z = z0 + (z1 - z0) * i / k
            at = [a.lerp(b, (z - a.z) / (b.z - a.z)) + OFF for a, b in uniq]
            for q, r in zip(at, at[1:]):
                faces += rope(q, r, .014, ROPE)
    print("[shrouds]", mn, "port" if side else "starboard", "tier", tier, "lines", len(lines), "ropes", len(uniq), "z", round(uniq[0][0].z, 1), round(uniq[0][1].z, 1))
for mn in MASTS:
    node(f"Shrouds_{mn}", shroud_faces[mn], mast_ob[mn], mast_M[mn][0])

# ---------------------------------------------------------------- bowsprit
bsp, jib = part({121}, 60, 20, 22, 11, 14), part({119}, 58, 5, 9, 20, 24)


def ends_y(p):
    vs = verts_of(p)
    a, b = mean(v for v in vs if v.y > p.b.y - .6), mean(v for v in vs if v.y < p.a.y + .6)
    a.x = b.x = CX
    return a, b


ha, hb = ends_y(bsp)
ja, jb = ends_y(jib)
BW = Matrix.Translation(ha + OFF) @ rot_frame(hb - ha)
bow_ob = node("Bowsprit", take(lambda p: p is bsp), None, BW)
heel = part({120}, 24, 12, 14, 16, 19)          # the jib boom's after half is painted black: another part
node("Bowsprit_Jibboom", take(lambda p: p is jib or p is heel), bow_ob, Matrix.Translation(ja + OFF) @ rot_frame(jb - ja))


def bow_dist(c):
    d = jb - ha
    return (c - ha - d * max(0, min(1, (c - ha).dot(d) / d.length_squared))).length


for n, spar in (("Yard_Bowsprit_Spritsail", part({120}, 112, 11, 13, 17, 18)),):
    c = Vector((CX, spar.c.y, spar.c.z))
    ob = node(n, take(lambda p: p is spar or (p.src in (118, 120) and (p.b - p.a).length < 12 and abs(p.c.x - CX) > 1 and abs(p.c.y - c.y) < .9 and abs(p.c.z - c.z) < 1.2)),
              bow_ob, Matrix.Translation(c + OFF))
    copy_sail("Yard_Bowsprit_Spritsail", ob, (spar.b.x - spar.a.x) / 2)
node("Bowsprit_Fittings", take(lambda p: p.src in (119, 120, 121) and (p.c.y < 17.2 or (p.c.y < 23.5 and bow_dist(p.c) < 1.1 and p.c.z > 11))), bow_ob, BW)

# ---------------------------------------------------------------- the rest of the spars, by mast and height
for mn, M in MASTS.items():
    W, base, up = mast_M[mn]

    def near(p, r=4.6):
        y = (base + up * ((p.c.z - base.z) / up.z)).y
        return p.src in SPAR and abs(p.c.y - y) < r and p.a.z > M["deck"] + .6
    (t0, t1), (z0, z1) = M["top"], M["cross"]
    # Top_* is the platform alone, its origin on the planks: ShipLanterns stands a lantern by its after edge
    rim = max((p for p in parts if p.src == 120 and p.n == 164 and near(p)), key=lambda p: p.n)
    floor = rim.b.z
    ids = {id(p) for p in parts if not p.done and near(p) and floor - .8 <= p.a.z and p.b.z <= floor + .12 and
           rim.a.y - .1 <= p.a.y and p.b.y <= rim.b.y + .1 and (p is rim or p.n == 8 or max(p.b.x - p.a.x, p.b.y - p.a.y) > 3)}
    c = base + up * ((floor - base.z) / up.z) + OFF
    print("[top]", mn, "parts", len(ids), "planks", round(c.z, 2), "aft edge", round(rim.b.y - OY, 2), "mast y", round(c.y, 2))
    node(f"Top_{mn}", take(lambda p: id(p) in ids), mast_ob[mn], Matrix.Translation(c) @ mast_rot(mn))
    if mn == "Main":               # our lantern: the game cuts the pattern of all her others out of it
        s = ours["TopLantern_Main"]
        me = s.data.copy()
        me.name = "TopLantern_Main"
        me.transform(s.matrix_world)
        lo = Vector([min(v.co[i] for v in me.vertices) for i in range(3)])
        hi = Vector([max(v.co[i] for v in me.vertices) for i in range(3)])
        me.transform(Matrix.Translation((0, max(v.co.y for v in made["Top_Main"].data.vertices) - .5 - (lo.y + hi.y) / 2, -lo.z)))
        add("TopLantern_Main", me, mast_ob[mn], WORLD["Top_Main"].copy())
    gear = take(lambda p: near(p) and t0 - .1 <= p.a.z and p.b.z <= t1 + .1)
    node(f"Crosstrees_{mn}", take(lambda p: near(p) and z0 - .1 <= p.a.z and p.b.z <= z1 + .1), mast_ob[mn], W)
    zt, zc = t0, z0
    node(f"Cap_{mn}", gear + take(lambda p: near(p, 3.2) and p.c.z < zt and p.b.z > M["deck"] + 3), mast_ob[mn], W)
    node(f"Mast_{mn}_Top", take(lambda p: near(p) and zt <= p.c.z < zc), mast_ob[mn], W)
    node(f"Mast_{mn}_TopGallant", take(lambda p: near(p) and p.c.z >= zc), mast_ob[mn], W)

# ---------------------------------------------------------------- standing ropes: to the mast (or the bowsprit) that holds their upper end
stay, lost, kept = defaultdict(set), [], []


def mast_at(v, r=2.2):
    for mn, M in MASTS.items():
        if v.z > M["deck"] + 5 and abs(v.y - mast_y(mn, v.z)) < r and abs(v.x - CX) < 2.4:
            return mn


for p in parts:
    if p.done or p.src not in ROPES:
        continue
    vs = verts_of(p)
    hi, lo = max(vs, key=lambda v: v.z), min(vs, key=lambda v: v.z)
    m = mast_at(hi)
    if (p.b - p.a).length < 2.2:
        if p.b.z < 17.5 and p.c.y > 24:
            continue                                        # lashings on the channels, things on deck: the hull's
        m = mast_at(p.c, 4) or ("Bow" if p.c.y < 24 and p.c.z > 10 else None)
    elif m is None and p.c.y < 24.5 and p.b.z < 24:
        m = "Bow"
    if m:
        stay[m].add(id(p))
        kept.append((m, lo, hi))
    elif p.b.z > 17.5:
        lost.append((p, lo, hi))
more = True
while more:           # a stay below its collar: it ends at another rope's lower end
    more = False
    for e in list(lost):
        m = next((m for m, lo, _ in kept if (lo - e[2]).length < 2.6), None)
        if m:
            lost.remove(e)
            stay[m].add(id(e[0]))
            kept.append((m, e[1], e[2]))
            more = True
for e in [e for e in lost if e[0].c.y < 24 and e[0].b.z < 30]:
    lost.remove(e)
    stay["Bow"].add(id(e[0]))
    kept.append(("Bow", e[1], e[2]))
lost = [e[0] for e in lost]


def off_rope(v, lo, hi):
    d = hi - lo
    return (v - lo - d * max(0, min(1, (v - lo).dot(d) / max(d.length_squared, 1e-6)))).length


for p in parts:       # the hearts and blocks on those ropes go with them
    if not p.done and p.src == 120 and p.a.z > 14 and p.n > 40:
        vs = verts_of(p)
        ends = (p.c, min(vs, key=lambda v: v.z), max(vs, key=lambda v: v.z))
        best = min(((min(off_rope(v, lo, hi) for v in ends), m) for m, lo, hi in kept), default=(9, None))
        if best[0] < 1.3:
            stay[best[1]].add(id(p))
for mn in MASTS:
    node(f"Stays_{mn}", take(lambda p: id(p) in stay[mn]), mast_ob[mn], mast_M[mn][0])
node("Bowsprit_Rigging", take(lambda p: id(p) in stay["Bow"]), bow_ob, BW)
print("[ropes]", {k: len(v) for k, v in stay.items()}, "left out (they held the old sails):", len(lost),
      [([round(x, 1) for x in p.a], [round(x, 1) for x in p.b]) for p in lost[:12]])
for p in lost:
    p.done = True


# ---------------------------------------------------------------- running rigging (lifts and braces follow the yards)
def mast_pt(mn, z, side):
    return Vector((CX + side * .4, mast_y(mn, z), z)) + OFF


for ob, half, mn in YARD_OB:
    W = WORLD[ob.name]
    faces, ends, mb = [], [], None
    for s in (-1, 1):
        arm, lift = W @ Vector((s * (half - .35), 0, .1)), W @ Vector((s * .35, .2, max(1.2, .34 * half)))
        zs = arm.z + WL
        if mn == "Fore":
            tgt, mb = mast_pt("Main", max(zs - 3, 19), s), "Main"
        elif mn == "Main" and "Course" in ob.name:
            tgt = Vector((s * 4.9, 79.5 - OY, 15.9 - WL))
        elif mn == "Main":
            tgt, mb = mast_pt("Mizzen", min(max(zs - 2.5, 20), 46), s), "Mizzen"
        else:
            tgt, mb = mast_pt("Main", zs - 1.5, s), "Main"
        for a, b in ((arm, lift), (arm, tgt)):
            faces += rope(a, b, .03, ROPE)
            ends += v3(a) + v3(b)
    node("Running_" + ob.name, faces)
    RIG["ropes"].append({"object": "Running_" + ob.name, "yard": ob.name, "mast": mn, "mast_b": mb or "", "ends": ends})


# ---------------------------------------------------------------- our fore-and-aft sails, on the corners of the model's own
def stay_corner(vs):
    """The fore corner on the stay: of a four-cornered staysail the upper one (the farthest over the line from the lower one to the head)"""
    low, head = max(vs, key=lambda v: -v.y - v.z), max(vs, key=lambda v: v.z)
    d = (head - low).normalized()
    over = lambda v: (v.z - low.z) * d.y - (v.y - low.y) * d.z
    top = max(vs, key=over)
    return top if over(top) > .5 else low


def corners(k):
    vs = [v + OFF for v in sail_cloth[k]]
    tack = stay_corner(vs) if k >= 131 else min(vs, key=lambda v: v.y)
    return [Vector((0, v.y, v.z)) for v in (tack, max(vs, key=lambda v: v.z), max(vs, key=lambda v: v.y * .5 - v.z))]


for n, k, mn in (("ForeStaysail", 2, "Fore"), ("Jib", 1, "Fore"), ("FlyingJib", 3, "Fore"),
                 ("MainStaysail", 132, "Main"), ("MainTopmastStaysail", 134, "Main"), ("MainTopgallantStaysail", 131, "Main"),
                 ("MizzenStaysail", 135, "Mizzen"), ("MizzenTopmastStaysail", 136, "Mizzen"), ("MizzenTopgallantStaysail", 133, "Mizzen")):
    c = corners(k)
    RIG["sails"].append({"name": n, "kind": "Staysail", "mast": mn, "p": sum(map(v3, c), [])})
    print("[sail]", n, *map(v3, c))
sp = [ba.lerp(bb, .03) + Vector((0, 0, .35)), ga.lerp(gb, .03) - Vector((0, 0, .25)),
      ga.lerp(gb, .95) - Vector((0, 0, .2)), ba.lerp(bb, .93) + Vector((0, 0, .3))]
RIG["sails"].append({"name": "Spanker", "kind": "Gaff", "mast": "Mizzen", "furled": "Sail_Mizzen_Spanker", "p": sum(map(v3, sp), [])})

# ---------------------------------------------------------------- rudder: the origin on the hinge at its head, local Z up the hinge
RUD = {4, 5, 6}
vs = [v for p in parts if p.src in RUD - {6} for v in verts_of(p)]
zl, zh = min(v.z for v in vs), max(v.z for v in vs)
h0, h1 = (min((v for v in vs if abs(v.z - z) < .8), key=lambda v: v.y) for z in (zl, zh))
ax = Vector((0, h1.y - h0.y, h1.z - h0.z)).normalized()
top = Vector((CX, h1.y, h1.z)) + ax * ((10.2 - h1.z) / ax.z)
print("[rudder] hinge leans", round(math.degrees(math.atan2(ax.y, ax.z)), 1), "deg")
node("Rudder", take(lambda p: p.src in RUD), None, Matrix.Translation(top + OFF) @ rot_frame(ax))

# ---------------------------------------------------------------- wheel
# In the model it stands under the poop's fore edge, the binnacle before it. Our helmsmen need 2.34 m over them and a metre of free
# deck on both sides: our Victory's wheel and posts go 2.4 m forward (#229: every wheel is hers), the binnacle between the gratings
WY = 64.0
old = [p for p in parts if p.src == 109 and abs(p.c.x - CX) < .7 and 66.1 < p.a.y and p.b.y < 67.75 and 12.5 < p.a.z and p.b.z < 14.4]
for p in old:
    p.done = True
binn = take(lambda p: p.src in (99, 108, 109) and 14.8 < p.a.x and p.b.x < 16.25 and 65.6 < p.a.y and p.b.y < 66.25 and 12.5 < p.a.z and p.b.z < 13.9,
            Matrix.Translation((0, 58.7 - 65.93, deck_z(58.7) - deck_z(65.0))))
ow = ours["HelmWheel"]
c0 = ow.matrix_world.translation
shift = Vector((0, WY - OY - c0.y, deck_z(WY) - WL - (c0.z - 1.35)))       # (the axle 1.35 m over the deck, as hers)
me = ow.data.copy()
me.name = "HelmWheel"
add("HelmWheel", me, None, Matrix.Translation(shift) @ ow.matrix_world)
WHEEL_AT = c0 + shift
df_ob, stand = ours["DeckFittings"], []
M0 = df_ob.matrix_world
uvl = df_ob.data.uv_layers.active.data
for f in df_ob.data.polygons:
    q = [M0 @ df_ob.data.vertices[i].co for i in f.vertices]
    if all(abs(v.x) < .31 and abs(v.y - c0.y) < .8 and c0.z - 1.5 < v.z < c0.z + .3 for v in q):
        stand.append((df_ob.data.materials[f.material_index], [(v + shift, uvl[l].uv.copy()) for v, l in zip(q, f.loop_indices)]))
print("[wheel] axle", v3(WHEEL_AT), "deck", round(deck_z(WY) - WL, 2), "faces of the posts", len(stand), "binnacle", len(binn), "the old wheel", len(old))

# ---------------------------------------------------------------- the hull and what stands on it
air = [p for p in parts if not p.done and p.src in SPAR | set(ROPES) and p.a.z > 18]
for p in air:         # blocks and hearts of the old sails' ropes, now in the air
    p.done = True
print("[air]", len(air), sum(p.n for p in air), [([round(x, 1) for x in p.a], p.n) for p in sorted(air, key=lambda p: -p.n)[:8]])


# The nettings along the rails: the source's picture has lost its transparency, so the cords are laid one by one on its own
# pattern (3 diamonds across and 2 up in one unit of UV). The sheets' walls only: their floor lies on the rail
def netting(cell, r):
    cords, seen = {}, set()      # cords by their two ends: a cord cut by the sheet's triangles is joined into one

    def q(v):
        return tuple(round(x, 2) for x in v)
    for p in parts:
        if p.src != NET or p.a.z > 25:       # (the tops' own would hang in the air when a mast falls)
            continue
        for f in p.faces:
            key = frozenset(tuple(round(x, 3) for x in v) for v, _ in f)
            if key in seen:      # (a sheet's other side)
                continue
            seen.add(key)
            n = (f[1][0] - f[0][0]).cross(f[2][0] - f[0][0])
            if n.length < 1e-6 or abs(n.normalized().z) > .6:
                continue
            for sg in (1, -1):
                g = [(3 * u.x + sg * 2 * u.y) / cell for _, u in f]
                for k in range(math.ceil(min(g)), math.floor(max(g)) + 1):
                    cut = []
                    for i in range(len(f)):
                        j = (i + 1) % len(f)
                        if (g[i] <= k) != (g[j] <= k):
                            cut.append(f[i][0].lerp(f[j][0], (k - g[i]) / (g[j] - g[i])))
                    if len(cut) == 2 and (cut[0] - cut[1]).length > .03:
                        a, b = cut
                        for e in (0, 1):
                            v = (a, b)[e]
                            o = cords.get(q(v))
                            if o:
                                w = o[1] if q(o[0]) == q(v) else o[0]
                                if (w - v).normalized().dot((v - (b, a)[e]).normalized()) > .998:
                                    cords.pop(q(o[0]), None)
                                    cords.pop(q(o[1]), None)
                                    a, b = (w, b) if e == 0 else (a, w)
                        c = (a, b)
                        for v in c:
                            if q(v) in cords:      # two cords may end in one point: keep both
                                cords[q(v) + (len(cords),)] = c
                            else:
                                cords[q(v)] = c
    done = {id(c): c for c in cords.values()}
    return [f for a, b in done.values() for f in rope(a + OFF, b + OFF, r, mats["IM_RopeBlack"])]


node("HammockNets", netting(1.25, .012))
NETS_FAR = netting(5, .03)
print("[nets] cords", len(made["HammockNets"].data.polygons) // 3, "far", len(NETS_FAR) // 3)
for p in parts:
    if p.src == NET:
        p.done = True
# The gun decks are empty inside: through a port one saw the sky in the port opposite. Dark screens along the middle and
# before the stern windows ("PortLining" + PortBlack: ShipLanterns lights the ports at night by these names)
mats["PortBlack"] = m = new_mat("IM_PortBlack", None)
m.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = m.diffuse_color = (.01, .01, .01, 1)
faces = []


def screen(a, b, c, d):
    q = [(Vector(v) + OFF, Vector((0, 0))) for v in (a, b, c, d)]
    faces.append((mats["PortBlack"], q))
    faces.append((mats["PortBlack"], q[::-1]))


for y0, y1, z0, z1 in ((27, 76, .8, 7.6), (25.2, 78.6, 7.6, 9.9), (25.2, WELL[0], 9.9, 11.7), (WELL[1], 79.6, 9.9, 11.7), (70.5, 80.6, 12.6, 14.3)):
    screen((CX, y0, z0), (CX, y1, z0), (CX, y1, z1), (CX, y0, z1))
screen((CX - 4.2, 79.6, 10.5), (CX + 4.2, 79.6, 10.5), (CX + 4.2, 79.6, 12.4), (CX - 4.2, 79.6, 12.4))
screen((CX - 4.0, 80.6, 12.8), (CX + 4.0, 80.6, 12.8), (CX + 4.0, 80.6, 15.0), (CX - 4.0, 80.6, 15.0))
for y0, y1, z in ((25.2, WELL[0], 11.6), (WELL[1], 79.6, 11.6), (WELL[0], WELL[1], 9.9)):
    screen((CX - 4.5, y0, z), (CX + 4.5, y0, z), (CX + 4.5, y1, z), (CX - 4.5, y1, z))      # under the gratings one saw the sea
node("PortLining", faces)
node("Figurehead", take(lambda p: p.src == 0))
# ShipHitZonesBuilder knows the hull by a mesh's FIRST material: the planking goes first
node("Hull", sorted(take(lambda p: p.src in (103, 104, 105, 106, 107, 112, 114, 115, 117)),
                    key=lambda f: f[0].name != "IM_SideCopper"))
# ...and measures her sections (2.9 m apart, 2 m high) by vertices: no edge of the bottom longer than 1.8 m
bm = bmesh.new()
bm.from_mesh(made["Hull"].data)
side = {i for i, m in enumerate(made["Hull"].data.materials) if m.name == "IM_SideCopper"}
n0 = sum(len(f.verts) - 2 for f in bm.faces)
for _ in range(5):
    long = [e for e in bm.edges if e.calc_length() > 1.8 and any(f.material_index in side for f in e.link_faces)]
    if not long:
        break
    bmesh.ops.subdivide_edges(bm, edges=long, cuts=1)
    bmesh.ops.triangulate(bm, faces=[f for f in bm.faces if len(f.verts) > 3])
print("[bottom] triangles", n0, "->", sum(len(f.verts) - 2 for f in bm.faces))
bm.to_mesh(made["Hull"].data)
made["Hull"].data.validate()
bm.free()
node("HullDetails", take(lambda p: p.src in (99, 100, 101, 102, 110, 113, 116)))
node("DeckFittings", stand + binn + take(lambda p: p.src in (108, 109, 111)))
node("DeckDressing", take(lambda p: p.src in SPAR | set(ROPES)))
left = [p for p in parts if not p.done]
print("[left]", len(left), sorted({p.src for p in left}))

# ---------------------------------------------------------------- export
for o in list(src.values()) + list(ours.values()):
    bpy.data.objects.remove(o)
RIG["ref"] = {"node": CANNONS[0]["node"], "pos": CANNONS[0]["breech"]}
RIG["helm_wheel"] = {"node": "HelmWheel", "axis": "z", "pos": v3(WHEEL_AT)}


def tris(o):
    return sum(len(f.vertices) - 2 for f in o.data.polygons)


tot = {n: tris(o) for n, o in made.items()}
g = sum(v for n, v in tot.items() if n.startswith("Cannon_"))
print("[stats] triangles", sum(tot.values()), "guns", g, "without guns", sum(tot.values()) - g, "nodes", len(made))
print("[stats]", sorted(((v, n) for n, v in tot.items() if not n.startswith("Cannon_")), reverse=True)[:30])


def export(path, objs):
    bpy.ops.object.select_all(action="DESELECT")
    for o in objs:
        o.select_set(True)
    bpy.ops.export_scene.gltf(filepath=path, export_format="GLTF_SEPARATE", export_texture_dir="_tex_tmp", export_yup=True, use_selection=True)
    with open(path, encoding="utf-8") as f:
        j = json.load(f)
    for im in j.get("images", []):
        fn = os.path.basename(im["uri"])
        if os.path.exists(os.path.join(TEX, fn)):
            im["uri"] = "textures/" + fn
        elif fn in OURS_URI:      # our own canvas and rope: the pictures stay where they are
            im["uri"] = os.path.relpath(OURS_URI[fn], os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "../../../SailingGame/Assets/_Project/Art/Ships", NAME))).replace("\\", "/")
        else:
            raise RuntimeError("a picture without a home: " + fn)
    with open(path, "w", encoding="utf-8") as f:
        json.dump(j, f)
    shutil.rmtree(os.path.join(OUT, "_tex_tmp"), ignore_errors=True)


export(os.path.join(OUT, NAME + ".gltf"), [root_ob] + list(made.values()))
with open(os.path.join(OUT, NAME + ".rig.json"), "w") as f:
    json.dump(RIG, f, indent=1)
lods = []
for li, ratio in ((1, .45), (2, .18)):
    for n in ["Hull", "HullDetails", "DeckFittings", "DeckDressing", "Figurehead", "HelmWheel", "Shrouds_Fore", "Shrouds_Main", "Shrouds_Mizzen"]:
        if n == "DeckDressing" and li == 2:
            continue
        me = made[n].data.copy()
        me.transform(WORLD[n])
        ob = bpy.data.objects.new(f"{n}_LOD{li}", me)
        scene.collection.objects.link(ob)
        ob.modifiers.new("d", "DECIMATE").ratio = ratio
        lods.append(ob)
lods.append(bpy.data.objects.new("HammockNets_LOD1", build_mesh("HammockNets_LOD1", NETS_FAR)))      # (none at LOD2: under a pixel)
scene.collection.objects.link(lods[-1])
bpy.context.view_layer.update()
dg = bpy.context.evaluated_depsgraph_get()
done = [bpy.data.meshes.new_from_object(o.evaluated_get(dg)) for o in lods]
for o, me in zip(lods, done):
    me.validate()
    o.modifiers.clear()
    o.data = me
print("[lod] triangles", [sum(tris(o) for o in lods if o.name.endswith(str(i))) for i in (1, 2)])
export(os.path.join(OUT, NAME + "_LOD.gltf"), lods)
used = {os.path.basename(i["uri"]) for s in ("", "_LOD") for i in json.load(open(os.path.join(OUT, NAME + s + ".gltf"), encoding="utf-8"))["images"]}
for fn in os.listdir(TEX):          # (the model's own guns' pictures)
    if fn not in used:
        os.remove(os.path.join(TEX, fn))
for o in lods:
    bpy.data.objects.remove(o)
