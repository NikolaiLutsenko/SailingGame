"""HMS Victory V2 (#268): a finished model (one node per material, no names) -> the node layout VictoryRigBuilder reads.

blender -b --factory-startup -P import_victory_v2.py -- <source.glb> <our HMSVictory.gltf> <out dir> [render dir]

Source frame: metres, bow -Y, up Z, centre line x = CX. Ours: origin on the waterline amidships, bow -Y, up Z.
Every mesh is split into loose parts; a part goes to a node by where it is (the numbers below are in the SOURCE frame).
"""
import bpy, bmesh, sys, os, json, math, hashlib, shutil
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree
from collections import defaultdict

SAIL_SRC = {5, 6, 67, 68, 69, 72, 75, 78, 79, 80, 81, 82, 83, 88, 89, 92, 94, 96}
args = sys.argv[sys.argv.index("--") + 1:]
SRC, OURS, OUT = args[:3]
REND = args[3] if len(args) > 3 else None
CX, OY, WL = 17.2905, 59.5, 7.02          # WL: the keel 7.02 m under it, as our Victory (her historical draught)
OFF = Vector((-CX, -OY, -WL))
NAME = "HMSVictoryV2"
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
# source picture -> material (several different pictures share a name: numbered by content)
MAT_NAMES = {"z_bort_1": "Side", "masts_constructor_d": "Spar", "rail_wood_001_s": "Rail", "board_wood_s": "Board",
             "deck_wood_gray": "Deck", "vct_custom": "Fittings", "vct_decor_back": "Carving", "vct_figure": "FigureHead",
             "painted_wood": "Painted", "lamp_d": "Lantern", "z_glass_dirt_01": "SternGlass", "rope_black": "RopeBlack",
             "cannons_d": "CannonMetal", "cannon_9pl_in": "CannonMetalLow"}
mats, by_hash, count = {}, {}, defaultdict(int)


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
    if im is None:
        if "PortBlack" not in mats:
            mats["PortBlack"] = m = new_mat("V2_PortBlack", None)
            m.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = m.diffuse_color = (.01, .01, .01, 1)
        return mats["PortBlack"]
    base = im.name.split(".")[0]
    if base not in MAT_NAMES:
        return None
    h = hashlib.md5(im.packed_file.data).hexdigest()
    if h not in by_hash:
        count[base] += 1
        n = "V2_" + MAT_NAMES[base] + (str(count[base]) if count[base] > 1 else "")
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
SEE_THROUGH = SAIL_SRC | {48, 49, 62}
bv, bf = [], []
for p in parts:
    if p.src not in SEE_THROUGH and p.src != 44:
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
    if p.src in SAIL_SRC or p.src in (44, 48, 49):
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

# ---------------------------------------------------------------- the decks: our Victory's planks (the user, 2026-12-19)
# her material and her scale: 4 m a tile, U along the ship
DECK = our_mat("Deck")
for p in parts:
    if p.mat == mats["V2_Deck"]:
        p.mat = DECK
        for k, f in enumerate(p.faces):
            n = (f[1][0] - f[0][0]).cross(f[2][0] - f[0][0])
            flat, side = abs(n.z) > max(abs(n.x), abs(n.y)), abs(n.x) > abs(n.y)
            p.faces[k] = [(v, Vector(((v.y + OFF.y) / 4, (v.x + OFF.x) / 4) if flat else ((v.y if side else v.x) / 4, v.z / 4))) for v, _ in f]
os.remove(os.path.join(TEX, "V2_Deck_baseColor.png"))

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


ROPE = mats["V2_RopeBlack"]     # the model's ropes are black: ours too (the user, 2026-12-20, #271)
sail_parts = {p.src: verts_of(p) for p in parts if p.src in SAIL_SRC}
for p in parts:
    if p.src in SAIL_SRC:
        p.done = True

# ---------------------------------------------------------------- guns
# One mesh of each kind, along +X out of the port, the origin on the bore's axis at the breech. "Cannon" = the full gun
# of the open decks (ShipGunCrews gives it its men), "Lite" = the barrel alone (closed decks)
HIGH = [p for p in parts if 9 <= p.src <= 42 and p.n == 558]
LOW = [p for p in parts if p.src == 43 and p.n == 266]


# The user, 2026-12-20: the meshes are our old Victory's, in her sizes (2.381 long at scale 1), in the places of the model's own
FULL, LITE = ours["Cannon_L_Quarter_01"].data, ours["Cannon_L_Lower_01"].data
assert [sum(len(f.vertices) - 2 for f in m.polygons) for m in (FULL, LITE)] == [1608, 370]
FULL.name, LITE.name = "AleksandrCannon", "AleksandrCannonLite"      # (their own names again: the game knows a closed deck's gun by "Lite")
assert (FULL.name, LITE.name) == ("AleksandrCannon", "AleksandrCannonLite")
GUN_L, TRUCKS = 2.381, .926
FOOT_V2 = .832            # the model's own carriage: the trucks under the bore
port_row = sorted([p for p in LOW if p.c.x > CX], key=lambda p: p.c.y)
high_row = sorted([p for p in HIGH if p.c.x > CX], key=lambda p: p.c.y)
# All 106 guns of the model (our Victory has 100); the first of the "Quarter" row stands on the forecastle
rows = (("Lower", [p for p in port_row if p.c.z < 10.2], 1.26, .2), ("Middle", [p for p in port_row if p.c.z >= 10.2], 1.218, .19),
        ("Upper", [p for p in high_row if p.c.z < 14.6], 1.134, .17), ("Quarter", [p for p in high_row if p.c.z >= 14.6], .84, .15))
print("[guns] per side", [(n, len(r)) for n, r, _, _ in rows])
CANNONS, GUNS = [], []
for nm, row, sc, rad in rows:
    L = GUN_L * sc
    for i, p in enumerate(row, 1):
        openair = nm == "Quarter" or (nm == "Upper" and 48.5 < p.c.y < 62)
        me = FULL if openair else LITE
        # (a bigger gun than the model's on the same deck: its carriage a little lower, the bore at most 8 cm higher in the port)
        sz = min(sc, (FOOT_V2 + .08) / TRUCKS) if openair else sc
        dz = TRUCKS * sz - FOOT_V2 if openair else 0
        vs = verts_of(p)
        tip = mean(v for v in vs if v.x > p.b.x - .2)
        back = mean(v for v in vs if v.x < p.a.x + .5)
        for sd, sg in (("L", 1), ("R", -1)):
            # abeam, through the same place in the side, as every gun of ours
            pos = Vector((sg * (p.b.x - CX - L), back.y * .25 + tip.y * .75 - OY, (tip.z + back.z) / 2 + dz - WL))
            n = f"Cannon_{sd}_{nm}_{i:02d}"
            GUNS.append((n, me, pos, sg, (sc, sc, sz)))
            CANNONS.append({"node": n, "side": "Port" if sg > 0 else "Starboard", "breech": v3(pos),
                            "muzzle": v3(pos + Vector((sg * L, 0, 0))), "radius": rad})
for p in parts:       # node 44 is node 43 once more
    if 9 <= p.src <= 42 or p.src == 44 or (p.src == 43 and p.n == 266):
        p.done = True
for n, me, pos, sg, sc in GUNS:
    add(n, me, None, Matrix.Translation(pos) @ (Matrix.Rotation(math.pi, 4, "Z") if sg < 0 else Matrix()) @ Matrix.Diagonal((*sc, 1)))

# ---------------------------------------------------------------- masts
MASTS = {   # the lower mast's own part, the belt of y on deck, the top and the crosstrees (z), the deck
    "Fore": dict(y=(34.4, 40.2), lower=(60, 35.5, 37.5, 10, 40), top=(30.3, 36.4), cross=(46.3, 49.7), deck=15.0),
    "Main": dict(y=(60.0, 66.8), lower=(60, 62, 65, 8, 40), top=(32.4, 38.6), cross=(52.8, 55.95), deck=15.0),
    "Mizzen": dict(y=(76.8, 82.4), lower=(60, 78, 81, 8, 40), top=(30.3, 34.9), cross=(46.4, 48.4), deck=17.28),
}
RIG = {"masts": [], "sails": [], "ropes": [], "cannons": CANNONS, "deck_z": round(15.0 - WL, 3), "rudder": "Rudder"}

YARDS = [("Yard_Fore_Course", {73, 74}, 0, 99), ("Yard_Fore_Topsail", {76, 77}, 0, 99), ("Yard_Fore_Topgallant", {93}, 0, 99),
         ("Yard_Main_Course", {86, 87}, 0, 99), ("Yard_Main_Topsail", {84, 85}, 0, 99), ("Yard_Main_Topgallant", {95}, 0, 99),
         ("Yard_Mizzen_Crossjack", {90}, 0, 38), ("Yard_Mizzen_Topsail", {90}, 38, 60), ("Yard_Mizzen_Topgallant", {91}, 0, 99)]
yard_info, booms = {}, {}
for n, ss, z0, z1 in YARDS:
    ps = [p for p in parts if p.src in ss and z0 <= p.c.z <= z1]
    spar = max((p for p in ps if p.a.x < CX < p.b.x), key=lambda p: p.b.x - p.a.x)
    half = (spar.b.x - spar.a.x) / 2
    booms[n] = {id(p) for p in ps if p.src in (74, 77, 85, 87)}
    # footropes, stirrups and blocks under the yard
    ps += [p for p in parts if p.src == 7 and abs(p.c.y - spar.c.y) < 1.3 and spar.c.z - 2.6 < p.c.z < spar.c.z + 1.2 and p.b.z - p.a.z < 3]
    yard_info[n] = (Vector((CX, spar.c.y, spar.c.z)), half, {id(p) for p in ps})

mast_ob, mast_M = {}, {}
for mn, M in MASTS.items():
    lp = part({47}, *M["lower"])
    vs = verts_of(lp)
    a, b = mean(v for v in vs if v.z < lp.a.z + .5), mean(v for v in vs if v.z > lp.b.z - .5)
    a.x = b.x = CX
    up = (b - a).normalized()
    base = a + up * ((M["deck"] - a.z) / up.z)
    mast_M[mn] = (Matrix.Translation(base + OFF) @ rot_frame(up), base, up)
    tp = max((p for p in parts if p.src == 47 and M["y"][0] - 1 < p.c.y < M["y"][1] + 1), key=lambda p: p.b.z)
    top_pt = mean(v for v in verts_of(tp) if v.z > tp.b.z - .3)
    mast_ob[mn] = node(f"Mast_{mn}", take(lambda p: p is lp), None, mast_M[mn][0])
    RIG["masts"].append({"name": mn, "node": f"Mast_{mn}", "base": v3(base + OFF),
                         "break_z": round(M["deck"] - WL + 2.4, 3), "top": v3(top_pt + OFF)})
    print("[mast]", mn, "base", v3(base + OFF), "rake", round(math.degrees(math.atan2(up.y, up.z)), 2), "top", v3(top_pt + OFF))


def mast_rot(mn):
    return mast_M[mn][0].to_3x3().to_4x4()


def copy_sail(our_yard, yard_ob, half, up=.3):
    """Our furled canvas, as long as this yard."""
    s = ours[our_yard.replace("Yard_", "Sail_")]
    me = s.data.copy()
    n = yard_ob.name.replace("Yard_", "Sail_")
    me.name = n
    me.transform(Matrix.Diagonal((half * .82 / max(abs(v.co.x) for v in s.data.vertices), 1, 1, 1)))
    add(n, me, yard_ob, WORLD[yard_ob.name] @ Matrix.Translation((0, .34, up)))


YARD_OB = []
for n, _, _, _ in YARDS:
    mn = n.split("_")[1]
    c, half, ids = yard_info[n]
    ob = node(n, take(lambda p: id(p) in ids - booms[n]), mast_ob[mn], Matrix.Translation(c + OFF) @ mast_rot(mn))
    if booms[n]:      # (the sail is as wide as the yard's own mesh)
        node(n.replace("Yard_", "StunsailBooms_"), take(lambda p: id(p) in booms[n]), ob, WORLD[n])
    copy_sail(n, ob, half)
    YARD_OB.append((ob, half, mn))
# Royals: the model stops at the topgallants. A smaller copy of the topgallant yard on the pole: as many square sails as Victory
for mn, z in (("Fore", 61.0), ("Main", 66.9)):
    tg = made[f"Yard_{mn}_Topgallant"]
    up, c0 = mast_M[mn][2], WORLD[tg.name].translation
    me = tg.data.copy()
    me.name = f"Yard_{mn}_Royal"
    me.transform(Matrix.Diagonal((.74, .8, .8, 1)))
    ob = add(f"Yard_{mn}_Royal", me, mast_ob[mn], Matrix.Translation(c0 + up * ((z - WL - c0.z) / up.z)) @ mast_rot(mn))
    half = yard_info[tg.name][1] * .74
    copy_sail(ob.name, ob, half)
    YARD_OB.append((ob, half, mn))

spars = {}
for n, sel in (("Boom_Mizzen", part({70}, 70, 85, 99, 19, 22)), ("Gaff_Mizzen", part({70}, 70, 85, 99, 28, 42))):
    vs = verts_of(sel)
    a, b = mean(v for v in vs if v.y < sel.a.y + .4), mean(v for v in vs if v.y > sel.b.y - .4)
    a.x = b.x = CX
    x = (b - a).normalized()
    y = Vector((0, 0, 1)).cross(x).normalized()
    W = Matrix.Translation(a + OFF) @ Matrix((x, y, x.cross(y))).transposed().to_4x4()
    node(n, take(lambda p: p.src in (70, 71) and abs(p.c.z - (a.z + (b.z - a.z) * (p.c.y - a.y) / (b.y - a.y))) < .6), mast_ob["Mizzen"], W)
    spars[n] = (a + OFF, b + OFF)
ga, gb = spars["Gaff_Mizzen"]
ba, bb = spars["Boom_Mizzen"]
me = ours["Sail_Mizzen_Spanker"].data.copy()
me.name = "Sail_Mizzen_Spanker"
me.transform(Matrix.Diagonal(((gb - ga).length * .9 / max(v.co.x for v in me.vertices), 1, 1, 1)))
add("Sail_Mizzen_Spanker", me, made["Gaff_Mizzen"], WORLD["Gaff_Mizzen"] @ Matrix.Translation((0, 0, -.35)))

# ---------------------------------------------------------------- shrouds
# The source's are flat pictures of ropes whose transparency is lost (and the ship's shader has none): real ropes instead
for mn, M in MASTS.items():
    faces = []
    groups = defaultdict(list)
    for p in parts:
        if p.src == 48 and M["y"][0] - .5 < p.c.y < M["y"][1] + 5 and p.b.z - p.a.z > 8:
            groups[(p.c.x > CX, 0 if p.a.z < 22 else 1 if p.a.z < 43 else 2)].append(p)
    for (side, tier), ps in sorted(groups.items()):
        lines = []
        for p in ps:
            vs = verts_of(p)
            lo, hi = [v for v in vs if v.z < p.a.z + .25], [v for v in vs if v.z > p.b.z - .6]
            for e in (min, max):
                lines.append((e(lo, key=lambda v: v.y), e(hi, key=lambda v: v.y)))
        lines.sort(key=lambda l: l[0].y)
        uniq = []
        for l in lines:
            if not uniq or (l[0] - uniq[-1][0]).length > .22:
                uniq.append(l)
        for a, b in uniq:
            faces += rope(a + OFF, b + OFF, (.04, .03, .024)[tier], ROPE, 4)
        if tier < 2 and len(uniq) > 1:
            z0, z1 = max(a.z for a, _ in uniq) + .5, min(b.z for _, b in uniq) - .9
            k = int((z1 - z0) / .42)
            for i in range(k + 1):
                z = z0 + (z1 - z0) * i / k
                at = [a.lerp(b, (z - a.z) / (b.z - a.z)) + OFF for a, b in uniq]
                for q, r in zip(at, at[1:]):
                    faces += rope(q, r, .014, ROPE)
        print("[shrouds]", mn, "port" if side else "starboard", "tier", tier, "panels", len(ps), "ropes", len(uniq))
    for p in parts:      # futtock shrouds
        if p.src == 48 and p.n == 8 and M["y"][0] - .5 < p.c.y < M["y"][1] + 1.5:
            vs = verts_of(p)
            faces += rope(min(vs, key=lambda v: v.z) + OFF, max(vs, key=lambda v: v.z) + OFF, .03, ROPE)
    node(f"Shrouds_{mn}", faces, mast_ob[mn], mast_M[mn][0])
for p in parts:
    if p.src in (48, 49):
        p.done = True

# ---------------------------------------------------------------- bowsprit
bsp, jib = part({46}, 84, 22, 30, 12, 20), part({47}, 48, 5, 12, 25, 29)


def ends_y(p):
    vs = verts_of(p)
    a, b = mean(v for v in vs if v.y > p.b.y - .6), mean(v for v in vs if v.y < p.a.y + .6)
    a.x = b.x = CX
    return a, b


ha, hb = ends_y(bsp)
ja, jb = ends_y(jib)
BW = Matrix.Translation(ha + OFF) @ rot_frame(hb - ha)
bow_ob = node("Bowsprit", take(lambda p: p is bsp), None, BW)
node("Bowsprit_Jibboom", take(lambda p: p is jib or (p.src == 47 and p.c.y < 20)), bow_ob, Matrix.Translation(ja + OFF) @ rot_frame(jb - ja))


def bow_dist(c):
    d = jb - ha
    return (c - ha - d * max(0, min(1, (c - ha).dot(d) / d.length_squared))).length


for n, spar in (("Yard_Bowsprit_Spritsail", part({46}, 112, 18, 21, 18, 20)), ("Yard_Bowsprit_SpritTopsail", part({46}, 80, 10, 11, 25, 26))):
    c = Vector((CX, spar.c.y, spar.c.z))
    ob = node(n, take(lambda p: p is spar or (p.src in (7, 46) and abs(p.c.x - CX) > 1 and abs(p.c.y - c.y) < .9 and abs(p.c.z - c.z) < 1.2)),
              bow_ob, Matrix.Translation(c + OFF))
    copy_sail("Yard_Bowsprit_Spritsail", ob, (spar.b.x - spar.a.x) / 2)
node("Bowsprit_Fittings", take(lambda p: p.src in (46, 47) and (p.c.y < 22.5 or (p.c.y < 33 and bow_dist(p.c) < 1 and p.c.z > 14.6))), bow_ob, BW)

# ---------------------------------------------------------------- the rest of the spars, by mast and height
for mn, M in MASTS.items():
    W, base, up = mast_M[mn]

    def near(p, r=4.6):
        y = (base + up * ((p.c.z - base.z) / up.z)).y
        return p.src in (46, 47) and abs(p.c.y - y) < r and p.a.z > M["deck"] + .6
    (t0, t1), (z0, z1) = M["top"], M["cross"]
    # Top_* is the platform alone, its origin on the planks: ShipLanterns stands a lantern by its after edge
    flat = [p for p in parts if not p.done and near(p) and t0 - .1 <= p.a.z and p.b.z <= t1 + .1 and
            p.b.z - p.a.z < 1 and p.b.x - p.a.x > 3 and p.b.y - p.a.y > 2.5]
    ids, floor = {id(p) for p in flat}, max(p.b.z for p in flat)
    c = base + up * ((floor - base.z) / up.z) + OFF
    print("[top]", mn, "parts", len(flat), "planks", round(c.z, 2), "aft edge", round(max(p.b.y for p in flat) - OY, 2))
    node(f"Top_{mn}", take(lambda p: id(p) in ids), mast_ob[mn], Matrix.Translation(c) @ mast_rot(mn))
    if mn == "Main":               # our lantern: the game cuts the pattern of all her others out of it
        me = ours["TopLantern_Main"].data.copy()
        me.name = "TopLantern_Main"
        b = made["Top_Main"].data.vertices
        me.transform(Matrix.Translation((0, max(v.co.y for v in b) - .5 - 2.78, -1.21)))
        add("TopLantern_Main", me, mast_ob[mn], WORLD["Top_Main"].copy())
    gear = take(lambda p: near(p) and t0 - .1 <= p.a.z and p.b.z <= t1 + .1)
    node(f"Crosstrees_{mn}", take(lambda p: near(p) and z0 - .1 <= p.a.z and p.b.z <= z1 + .1), mast_ob[mn], W)
    zt, zc = t0, z0
    node(f"Cap_{mn}", gear + take(lambda p: near(p, 3.2) and p.c.z < zt and p.b.z > M["deck"] + 5), mast_ob[mn], W)
    node(f"Mast_{mn}_Top", take(lambda p: near(p) and zt <= p.c.z < zc), mast_ob[mn], W)
    node(f"Mast_{mn}_TopGallant", take(lambda p: near(p) and p.c.z >= zc), mast_ob[mn], W)

# ---------------------------------------------------------------- standing ropes: to the mast (or the bowsprit) that holds their upper end
stay, lost = defaultdict(set), []


def mast_at(v, r=1.6):
    for mn, M in MASTS.items():
        base, up = mast_M[mn][1:]
        if v.z > M["deck"] + 5 and abs(v.y - (base + up * ((v.z - base.z) / up.z)).y) < r and abs(v.x - CX) < 2.4:
            return mn


for p in parts:
    if p.done or p.src not in (45, 7, 63) or (p.src == 63 and p.b.z < 20.5):
        continue
    vs = verts_of(p)
    hi, lo = max(vs, key=lambda v: v.z), min(vs, key=lambda v: v.z)
    m = mast_at(hi)
    if (p.b - p.a).length < 2.2:
        if p.b.z < 19 and p.c.y > 33:
            continue                                        # lashings on the channels, things on deck: the hull's
        m = mast_at(p.c, 3) or ("Bow" if p.c.y < 33 and p.c.z > 12 else None)
    elif m and lo.z > 27 and mast_at(lo) is None:
        m = None                                            # a sheet or a brace that ended at an old sail
    elif m is None and p.c.y < 33:
        m = "Bow"
    if m:
        stay[m].add(id(p))
    elif p.b.z > 19:
        lost.append(p)
for p in parts:       # the blocks on those ropes go with them
    if not p.done and p.src == 46 and p.a.z > 20.5:
        for m, ids in stay.items():
            if any(id(q) in ids and any((v - p.c).length < .8 for v in verts_of(q)) for q in parts if q.src == 45):
                ids.add(id(p))
                break
for p in lost:
    p.done = True


# ---------------------------------------------------------------- running rigging (lifts and braces follow the yards)
def mast_pt(mn, z, side):
    base, up = mast_M[mn][1:]
    return Vector((CX + side * .4, (base + up * ((z - base.z) / up.z)).y, z)) + OFF


for ob, half, mn in YARD_OB:
    W = WORLD[ob.name]
    faces, ends, mb = [], [], None
    for s in (-1, 1):
        arm, lift = W @ Vector((s * (half - .35), 0, .1)), W @ Vector((s * .35, .2, max(1.2, .34 * half)))
        zs = arm.z + WL
        if mn == "Fore":
            tgt, mb = mast_pt("Main", max(zs - 3, 20), s), "Main"
        elif mn == "Main" and "Course" in ob.name:
            tgt = Vector((s * 5.5, 87.5 - OY, 18.7 - WL))
        elif mn == "Main":
            tgt, mb = mast_pt("Mizzen", min(max(zs - 2.5, 21), 55), s), "Mizzen"
        else:
            tgt, mb = mast_pt("Main", zs - 1.5, s), "Main"
        for a, b in ((arm, lift), (arm, tgt)):
            faces += rope(a, b, .03, ROPE)
            ends += v3(a) + v3(b)
    node("Running_" + ob.name, faces)
    RIG["ropes"].append({"object": "Running_" + ob.name, "yard": ob.name, "mast": mn, "mast_b": mb or "", "ends": ends})


# ---------------------------------------------------------------- our fore-and-aft sails, on the corners of the model's own
def corners(k):
    vs = [v + OFF for v in sail_parts[k]]
    fy = min(v.y for v in vs)
    tack = max((v for v in vs if v.y < fy + .6), key=lambda v: v.z) if k >= 79 else min(vs, key=lambda v: v.y)
    return [Vector((0, v.y, v.z)) for v in (tack, max(vs, key=lambda v: v.z), max(vs, key=lambda v: v.y * .5 - v.z))]


# The user's layout (#271, 2026-12-20; MECHANICS.md M2.12): three of them on every stay run, numbered from the top. Heights are
# of our ship (up from the waterline), "a little over yard k" counted from the mast's lowest yard
def segments(mn):
    """The mast's spars bottom up (lower mast, topmast, topgallant): (z0, z1, heel, head, radius), source space."""
    M, out = MASTS[mn], []
    for p in parts:
        if p.src == 47 and M["y"][0] - 1 < p.c.y < M["y"][1] + 1 and p.b.z - p.a.z > 3 and p.b.y - p.a.y < 2.5:
            vs = verts_of(p)
            a, b = mean(v for v in vs if v.z < p.a.z + .5), mean(v for v in vs if v.z > p.b.z - .5)
            mid = [v for v in vs if abs(v.z - p.c.z) < .5] or vs
            out.append((p.a.z, p.b.z, a, b, (max(v.x for v in mid) - min(v.x for v in mid)) / 2))
    return sorted(out, key=lambda q: q[0])


SEG = {mn: segments(mn) for mn in MASTS}
for mn, ss in SEG.items():
    print("[segments]", mn, [(round(z0 - WL, 2), round(z1 - WL, 2), round(a.y - OY, 2), round(b.y - OY, 2), round(r, 2)) for z0, z1, a, b, r in ss])


def seg_at(mn, h):
    """The lowest spar of the mast that reaches height h (ours): at a doubling, the lower one's head."""
    z = h + WL
    low = SEG[mn][0][1]       # the lower mast's head: thin things alongside it are fishes and hoops, not spars
    main = [q for q in SEG[mn] if q[4] > .2 or q[1] > low + .1]
    return next((q for q in main if q[0] - .1 <= z <= q[1] - .2), None) or \
        min(main, key=lambda q: max(q[0] - z, z - q[1]), default=None)     # above a spar's head: the nearest one


def on_mast(mn, h):
    """The axis of the mast's own spar at height h (ours): topmasts stand off the lower mast's line (the user, #271)."""
    q = seg_at(mn, h)
    if q is None:
        base, up = mast_M[mn][1:]
        p = base + up * ((h + WL - base.z) / up.z)
    else:
        z0, z1, a, b, _ = q
        p = a.lerp(b, (h + WL - a.z) / (b.z - a.z))
    return Vector((0, p.y - OY, h))


def mast_r(mn, h):
    q = seg_at(mn, h)
    return q[4] if q else .4


def yard_h(mn, k):
    """The height of the mast's k-th yard from the bottom (ours)."""
    return WORLD[f"Yard_{mn}_" + (("Crossjack" if mn == "Mizzen" else "Course"), "Topsail", "Topgallant")[k - 1]].translation.z


STAYS = defaultdict(list)       # the stay of every new sail, by the mast at its upper end


MOVED = []      # our stays that take the place of a model's one from the same upper end, its lower end moved


def add_stay(mn, a, b, moved=False):
    STAYS[mn] += rope(a, b, .05, ROPE)
    PLOT["stays"].append([v3(a), v3(b)])
    if moved:
        MOVED.append([v3(a), v3(b)])


PLOT = {"stays": [], "sails": []}
jib_tack = {k: corners(k)[0] for k in (67, 68, 69)}      # the model's: the boom's end, by the boom's yard, the cap
cap = jib_tack[69]
# 1. Fore mast to the bowsprit, triangles: the head a fifth to a quarter of the way down the stay, the tack on the bowsprit,
# the clew free (each overlaps the one below a little: the user's drawing)
for i, (h, down, tack, clew, sheet) in enumerate((
        (yard_h("Fore", 3) + 1.4, .22, jib_tack[68], (-44.5, 21.5), None),
        (yard_h("Fore", 2) + 1.5, .20, jib_tack[67], (-34.0, 16.5), None),
        (yard_h("Fore", 1) + 1.4, .25, cap, (-31.6, 13.2), -36.5)), 1):
    top = on_mast("Fore", h)
    add_stay("Fore", top, tack + (tack - top).normalized() * .3)
    head = top.lerp(tack, down)
    c = Vector((0, *clew))
    e = {"name": f"Jib_{i}", "kind": "Staysail", "mast": "Fore", "tier": i, "p": sum(map(v3, (tack, head, c)), [])}
    if sheet:
        e["sheet_at"] = [0, sheet, c.z]
    RIG["sails"].append(e)
QUAD_FORE = [29.4, 14.8]       # where the stays of the quads below meet the fore mast (h1 of the next one down)
# 2. Middle mast to the fore one, four-sided: on the stay from 22% to 78% of the way, straight-sided down to the foot; the tack
# made fast to the fore mast below the stay, the clew on its sheets just ahead of the middle mast
for i, (h0, h1, hc, ht) in enumerate((
        (yard_h("Main", 3) + 1.5, 43.0, 40.5, 39.5),
        (yard_h("Main", 2) + 1.5, 29.4, 22.5, 21.5),
        (yard_h("Main", 1) + 1.4, 14.8, 13.0, 12.4)), 1):
    s0, s1 = on_mast("Main", h0), on_mast("Fore", h1)
    add_stay("Main", s0, s1)
    # the after edge 10% of the width forward (fifth look, the user: the square sails' bellies met them in a hard wind)
    head, throat = s0.lerp(s1, .22 + .1 * (.78 - .22)), s0.lerp(s1, .78)
    clew, tack = Vector((0, head.y, hc)), Vector((0, throat.y + .3, ht))
    # made fast lower down the fore mast, the rope well aslant (the user in the game, #271): just above where the next
    # staysail's stay meets it, the lowest one's a little above the deck
    low = (QUAD_FORE[i - 1] + .5) if i <= len(QUAD_FORE) else MASTS["Fore"]["deck"] - WL + 1.2
    fast = on_mast("Fore", low) + Vector((0, mast_r("Fore", low) + .03, 0))
    RIG["sails"].append({"name": f"Staysail_Main_{i}", "kind": "Staysail", "mast": "Main", "tier": i, "quad": True,
                         "tack_lead": v3(fast), "p": sum(map(v3, (tack, head, clew, throat)), [])})
# 3. Back mast to the middle one, triangles with a right angle at the clew: the leech straight down from the head, the foot
# level aft from the tack just abaft the middle mast. The user in the game (2026-12-20): the upper one higher, on the
# model's stay from the head of the mizzen topmast, to halfway between the middle mast's 1st and 2nd yards; the middle one
# to where the upper one was; the lower one on the model's lowest stay, its lower end moved up the middle mast
for i, (h0, h1) in enumerate((
        (48.0, (yard_h("Main", 1) + yard_h("Main", 2)) / 2),
        (yard_h("Mizzen", 2) + 1.4, 31.0),
        (23.7, (MASTS["Main"]["deck"] - WL + yard_h("Main", 1)) / 2)), 1):
    s0, s1 = on_mast("Mizzen", h0), on_mast("Main", h1)
    if i == 1:
        s0 = Vector((0, 20.379, 48.025))     # the model's own stay's upper end (see [stay-double]; it drops as ours twice)
    if i == 3:
        # Third look (the user): the lowest one back, on the model's stay from the lower mizzen's head, made fast higher on
        # the middle mast (halfway from the deck to its 1st yard, not 10.5 m): that rope is ours now
        s0 = Vector((0, 19.869, 23.736))
    add_stay("Mizzen", s0, s1, moved=i == 3)
    tack = s1.lerp(s0, .6 / (s0 - s1).length)
    k = .6 / (s0 - s1).length
    head = s0.lerp(s1, .2 + .1 * (1 - k - .2))     # the after edge 10% of the width forward (fifth look, the user)
    clew = Vector((0, head.y, tack.z))
    RIG["sails"].append({"name": f"Staysail_Mizzen_{i}", "kind": "Staysail", "mast": "Mizzen", "tier": i,
                         "p": sum(map(v3, (tack, head, clew)), [])})
for mn, faces in STAYS.items():
    node(f"Stays_{mn}_Sails", faces, mast_ob[mn], mast_M[mn][0])


def doubles(p):
    """A rope of the model that runs along one of our stays within 10°, nearer than 2 m or from the same upper end: it is ours
    twice (the user in the game, #271)."""
    vs = [v + OFF for v in verts_of(p)]
    lo, hi = min(vs, key=lambda v: v.z), max(vs, key=lambda v: v.z)
    if (hi - lo).length < 3:
        return False
    d = (hi - lo).normalized()
    for a, b in PLOT["stays"]:
        a, b = Vector(a), Vector(b)
        u = (b - a).normalized()
        near = lambda v: (v - a - u * max(0, min((b - a).length, (v - a).dot(u)))).length
        if [v3(a), v3(b)] in MOVED and near(hi) < .6 and abs(d.dot(u)) > math.cos(math.radians(20)):
            return True      # ours from its very upper end, its lower end moved (Staysail_Mizzen_3: the user, #271)
        if abs(d.dot(u)) < math.cos(math.radians(10)):
            continue
        if near(lo) < 2 and near(hi) < 2 and near((lo + hi) / 2) < 2:
            return True
        if near(hi) < 1 and (hi - lo).length > 8:
            return True      # from the same place on the upper mast, fanning out a little below ours (the user: it doubles it)
    return False


for m, ids in stay.items():
    for p in parts:
        if id(p) in ids and p.src != 46 and doubles(p):
            ids.discard(id(p))
            p.done = True
            print("[stay-double]", m, v3(min(verts_of(p), key=lambda v: v.z) + OFF), v3(max(verts_of(p), key=lambda v: v.z) + OFF))
            for q in parts:         # its blocks go with it
                if id(q) in ids and q.src == 46 and any((v - q.c).length < .8 for v in verts_of(p)):
                    ids.discard(id(q))
                    q.done = True
for mn in MASTS:
    node(f"Stays_{mn}", take(lambda p: id(p) in stay[mn]), mast_ob[mn], mast_M[mn][0])
node("Bowsprit_Rigging", take(lambda p: id(p) in stay["Bow"]), bow_ob, BW)
print("[ropes]", {k: len(v) for k, v in stay.items()}, "left out (they held the old sails):", len(lost))
for e in RIG["sails"]:
    PLOT["sails"].append(e["p"])
    print("[sail]", e["name"], e["p"])

sp = [ba.lerp(bb, .03) + Vector((0, 0, .35)), ga.lerp(gb, .03) - Vector((0, 0, .25)),
      ga.lerp(gb, .95) - Vector((0, 0, .2)), ba.lerp(bb, .93) + Vector((0, 0, .3))]
RIG["sails"].append({"name": "Spanker", "kind": "Gaff", "mast": "Mizzen", "furled": "Sail_Mizzen_Spanker", "p": sum(map(v3, sp), [])})
PLOT["sails"].append(RIG["sails"][-1]["p"])

# ---------------------------------------------------------------- rudder: the origin on the hinge at its head, local Z up the hinge
vs = [v for p in parts if p.src == 1 for v in verts_of(p)]
zl, zh = min(v.z for v in vs), max(v.z for v in vs)
h0, h1 = (min((v for v in vs if abs(v.z - z) < .8), key=lambda v: v.y) for z in (zl, zh))
ax = Vector((0, h1.y - h0.y, h1.z - h0.z)).normalized()
top = Vector((CX, h1.y, h1.z)) + ax * ((10.8 - h1.z) / ax.z)
node("Rudder", take(lambda p: p.src in (1, 2, 3)), None, Matrix.Translation(top + OFF) @ rot_frame(ax))

# ---------------------------------------------------------------- wheel
# In the model it stands under the poop (1.9 m of headroom, the mizzen right behind it). Our helmsmen need 2.34 m over it and
# a metre of free deck on both sides: out onto the open quarterdeck with its binnacle. The wheel itself is our Victory's: the
# helmsmen's hands are made for its 10 spokes, rim of 0.80 m and axle 1.35 m over the deck (#229); the model's has 8 spokes
WY, WDECK, C0, FOOT = 74.0, 15.13, Vector((CX, 77.94, 16.14)), 15.16
K = .80 / .685      # (the stand's width to our rim)
C1 = Vector((CX, WY, WDECK + 1.35))
wheel = take(lambda p: p.src in (50, 61) and p.n not in (30, 35) and p.a.y > 77.5 and p.b.y < 78.36 and abs(p.c.x - CX) < 1 and p.a.z > 15.2)      # (not used)
hw = ours["HelmWheel"]
me = hw.data.copy()
me.name = "HelmWheel"
# turned as on our Victory: ShipHelmWheel turns it about its local Z, the axle
add("HelmWheel", me, None, Matrix.Translation(C1 + OFF) @ hw.matrix_world.to_quaternion().to_matrix().to_4x4())
xs = Matrix.Translation((CX, WY, WDECK)) @ Matrix.Diagonal((K, K, 1.35 / (C0.z - FOOT), 1)) @ Matrix.Translation((-CX, -C0.y, -FOOT))
stand = take(lambda p: p.src == 61 and p.a.y > 77.3 and p.b.y < 78.6 and abs(p.c.x - CX) < 1.1 and p.a.z < 15.4, xs)
binn = take(lambda p: p.src == 50 and p.a.y > 76.9 and p.b.y < 77.56 and abs(p.c.x - CX) < .8 and p.b.z < 16.4,
            Matrix.Translation((0, 71.4 - 77.2, 0)))
print("[wheel] the model's own, dropped:", len(wheel), "stand", len(stand), "binnacle", len(binn))

# ---------------------------------------------------------------- the hull and what stands on it
air = [p for p in parts if not p.done and p.src in (7, 45, 46, 47, 70, 71) and p.a.z > 20.5]
for p in air:         # blocks and hearts of the old sails' ropes, now in the air
    p.done = True
print("[air]", len(air), sum(p.n for p in air))


# The nettings along the rails: the source's picture has lost its transparency, so the cords are laid one by one on its own
# pattern (3 diamonds across and 2 up in one unit of UV). The sheets' walls only: their floor lies on the rail
def netting(cell, r):
    cords, seen = {}, set()      # cords by their two ends: a cord cut by the sheet's triangles is joined into one

    def q(v):
        return tuple(round(x, 2) for x in v)
    for p in parts:
        if p.src != 62:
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
    return [f for a, b in done.values() for f in rope(a + OFF, b + OFF, r, mats["V2_RopeBlack"])]


node("HammockNets", netting(1.25, .012))
NETS_FAR = netting(5, .03)
print("[nets] cords", len(made["HammockNets"].data.polygons) // 3, "far", len(NETS_FAR) // 3)
for p in parts:
    if p.src == 62:
        p.done = True
# The gun decks are empty inside: through a port one saw the sky in the port opposite. Dark screens along the middle and
# before the stern windows ("PortLining" + PortBlack: ShipLanterns lights the ports at night by these names)
faces = []
if "PortBlack" not in mats:
    raise RuntimeError("no PortBlack")


def screen(a, b, c, d):
    q = [(Vector(v) + OFF, Vector((0, 0))) for v in (a, b, c, d)]
    faces.append((mats["PortBlack"], q))
    faces.append((mats["PortBlack"], q[::-1]))


for y0, y1, z0, z1 in ((34, 86, .6, 7.6), (32.6, 89, 7.6, 12.5), (62.4, 89, 12.5, 14.85), (33, 45.5, 12.5, 14.55)):
    screen((CX, y0, z0), (CX, y1, z0), (CX, y1, z1), (CX, y0, z1))
screen((CX - 3.8, 88.2, 10.7), (CX + 3.8, 88.2, 10.7), (CX + 3.8, 88.2, 17.3), (CX - 3.8, 88.2, 17.3))
node("PortLining", faces)
node("Figurehead", take(lambda p: p.src == 4))
# ShipHitZonesBuilder knows the hull by a mesh's FIRST material: the planking goes first (with the dark inside first she was
# 2 m long for the cannonballs)
node("Hull", sorted(take(lambda p: p.src in (0, 53, 54, 55, 57, 58, 60, 65)), key=lambda f: not f[0].name.startswith("V2_Side")))
# ShipHitZonesBuilder measures her sections (2.9 m apart, 2 m high) by vertices: the bottom's large triangles left sections
# without any, as wide at the keel as at the waterline. No edge of the bottom longer than 1.8 m
bm = bmesh.new()
bm.from_mesh(made["Hull"].data)
side = {i for i, m in enumerate(made["Hull"].data.materials) if m.name == "V2_Side"}
n0 = sum(len(f.verts) - 2 for f in bm.faces)
for _ in range(5):
    long = [e for e in bm.edges if e.calc_length() > 1.8 and any(f.material_index in side for f in e.link_faces)]
    if not long:
        break
    bmesh.ops.subdivide_edges(bm, edges=long, cuts=1)
    bmesh.ops.triangulate(bm, faces=[f for f in bm.faces if len(f.verts) > 3])
print("[bottom] triangles", n0, "->", sum(len(f.verts) - 2 for f in bm.faces))
bm.to_mesh(made["Hull"].data)
bm.free()
node("HullDetails", take(lambda p: p.src in (8, 43, 51, 52, 56, 59)))


# ---------------------------------------------------------------- the boat over the stern
# Ours on the old Victory takes 1600 triangles with its davits; this one ~250, in materials the deck already has
def stern_boat(y, z, half=3.0, beam=.85, depth=.8, nx=6, ng=6):
    pale, dark, rope_m = DECK, mats["V2_Rail"], mats["V2_RopeBlack"]
    out = []

    def face(m, pts, uv, to):      # wound so that it looks the way `to` points
        n = (pts[1] - pts[0]).cross(pts[2] - pts[0])
        if n.length < 1e-9:
            n = (pts[2] - pts[0]).cross(pts[3] - pts[0])
        f = [(p, Vector(u)) for p, u in zip(pts, uv)]
        out.append((m, f if n.dot(to) > 0 else f[::-1]))

    def ring(i, k):                # k 1: the skin, under 1: the inside
        t = -1 + 2 * i / nx
        w = beam * (max(0, 1 - max(0, -t) ** 2.4) if t < 0 else 1 - .38 * t ** 2.4)
        top, d = .16 * t * t, depth * (1 - .25 * abs(t) ** 3)
        w = max(w, .05)
        return [Vector((half * t * (1 if k == 1 else .96), y - w * k * math.cos(a), z + top - d * k * math.sin(a) ** .8))
                for a in (math.pi * j / ng for j in range(ng + 1))]
    skin, inner = [ring(i, 1) for i in range(nx + 1)], [ring(i, .9) for i in range(nx + 1)]
    for rr, m, sg in ((skin, pale, 1), (inner, pale, -1)):
        for i in range(nx):
            for j in range(ng):
                q = [rr[i][j], rr[i + 1][j], rr[i + 1][j + 1], rr[i][j + 1]]
                c = sum(q, Vector()) / 4
                face(m, q, [(i / 4, j * .075), (i / 4 + .25, j * .075), (i / 4 + .25, j * .075 + .075), (i / 4, j * .075 + .075)],
                     sg * (c - Vector((c.x, y, z + .1))))
    for i in range(nx):            # the gunwale
        for j in (0, ng):
            face(dark, [skin[i][j], skin[i + 1][j], inner[i + 1][j], inner[i][j]], [(0, i), (0, i + 1), (.1, i + 1), (.1, i)], Vector((0, 0, 1)))
    for rr, sg in ((skin, 1), (inner, -1)):       # the transom
        c = (rr[nx][0] + rr[nx][ng]) / 2
        for j in range(ng):
            face(dark, [c, rr[nx][j], rr[nx][j + 1]], [(0, 0), (.3, j * .2), (.3, j * .2 + .2)], Vector((sg, 0, 0)))
    for x in (-1.3, 0, 1.3):       # thwarts
        a = [Vector((x + sx * .13, y + sy * beam * .82, z - .18)) for sx, sy in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
        face(pale, a, [(0, 0), (0, .065), (.35, .065), (.35, 0)], Vector((0, 0, 1)))
    for s in (-1, 1):              # davits out of the taffrail and the falls
        line = [Vector((s * 2, 34.2, 12.2)), Vector((s * 2, 34.7, 13.0)), Vector((s * 2, y, 13.25))]
        for a, b in zip(line, line[1:]):
            out.extend(rope(a, b, .075, dark, 4))
        out.extend(rope(line[2], Vector((s * 2, y, z - .5)), .025, rope_m))
    return out


boat = stern_boat(36.3, 12.35)
print("[boat] triangles", sum(len(f) - 2 for _, f in boat))
node("DeckFittings", stand + binn + boat + take(lambda p: p.src in (50, 61, 63, 66)))
node("DeckDressing", take(lambda p: p.src in (7, 45, 46, 47, 64, 70, 71)))
left = [p for p in parts if not p.done]
print("[left]", len(left), sorted({p.src for p in left}))

# ---------------------------------------------------------------- the bowsprit's square sails
# The spritsail's clews to the ends of the bumkins (thin spars out forward and down from the
# bow, in DeckDressing), the sprit topsail's to the spritsail yard
tips = [mean(v for v in (WORLD["DeckDressing"] @ w.co for w in made["DeckDressing"].data.vertices) if s * v.x > 4.6 and v.y < -33.5) for s in (-1, 1)]
print("[bumkins]", v3(tips[0]), v3(tips[1]))
spy = WORLD["Yard_Bowsprit_Spritsail"].translation
tsh = max(abs(w.co.x) for w in made["Yard_Bowsprit_SpritTopsail"].data.vertices) * .95
# In the game (the user, 2026-12-20): the spritsail's ropes were too short (it reached the bumkins), the sprit topsail had no
# ropes (its clews sat on the spritsail yard) and hung aslant. Now the spritsail goes 0.65 of the way to the bumkins, the sprit
# topsail hangs straight down 0.7 of the way to the spritsail yard's height; ropes from the clews to the leads
ssh = max(abs(w.co.x) for w in made["Yard_Bowsprit_Spritsail"].data.vertices) * .95
spt = WORLD["Yard_Bowsprit_SpritTopsail"].translation
mid = (tips[0] + tips[1]) / 2
# Second look: both 20% bigger (deeper and a wider foot); the sprit topsail's sheets to the spritsail yard as wide as its clews
big = 1.2
tlead = min(tsh * big, ssh)
RIG["sprits"] = [
    {"yard": "Yard_Bowsprit_Spritsail", "clews": v3(tips[0]) + v3(tips[1]), "foot": v3(spy.lerp(mid, .62)),   # (not deeper: its sheets to the bumkins too short again, the user)
     "width": round(ssh * .85 * big, 3), "tier": 3, "free_foot": True},
    {"yard": "Yard_Bowsprit_SpritTopsail", "clews": v3(spy + Vector((-tlead, 0, 0))) + v3(spy + Vector((tlead, 0, 0))),
     "foot": v3(spt - Vector((0, 0, .7 * big * (spt.z - spy.z)))), "width": round(tsh * big, 3), "tier": 3, "free_foot": False},
]
PLOT["sprits"] = [[v3(WORLD[e["yard"]].translation), e["foot"], e["clews"]] for e in RIG["sprits"]]
# What lies behind the bowsprit's square sails (the user, #271: a wind from ahead lays them back onto the bowsprit's ropes and
# its head; they go through nothing). For each, about its yard: every part of the ship behind it, as the angle the cloth there
# would swing back (foot aft and up) before it touched it. Kept as a grid over |x| / half width (BACK_X) and the distance from
# the yard / its length (BACK_R): the least angle over every part, plus BACK_SLOPE per metre away from it (the cloth bends
# round a rope), less BACK_ROOM of room. ShipSails.Sail.backLimit, MECHANICS.md M2.12
BACK_X, BACK_R, BACK_SLOPE, BACK_SLOPE_X, BACK_ROOM, BACK_MAX = 7, 6, 18.0, 25.0, .15, 90.0
for e in RIG["sprits"]:
    Y, F = Vector(WORLD[e["yard"]].translation), Vector(e["foot"])
    down = (F - Y).normalized()
    aft = Vector((0, 1, 0)) - down * down.y            # in the plane across the yard, toward the stern (+y)
    aft = (aft - Vector((aft.x, 0, 0))).normalized()
    L = (F - Y).length
    W = max(e["width"], max(abs(w.co.x) for w in made[e["yard"]].data.vertices) * .95)
    pts = []
    for n, ob in made.items():
        if n.startswith(("Sail_", "Yard_Bowsprit", "Cannon")) or ob.type != "MESH":
            continue
        M_ = WORLD[n]
        vw = [M_ @ w.co for w in ob.data.vertices]
        near_ = [v for v in vw if abs(v.x - Y.x) < W + 1 and (v - Y).length < L * 1.15 + 30]
        if not near_:
            continue
        samples = list(vw)
        for ed in ob.data.edges:     # a rope is a long tube with its vertices at the ends only: points along every edge too
            v0, v1 = vw[ed.vertices[0]], vw[ed.vertices[1]]
            k = int((v1 - v0).length / .3)
            samples += [v0.lerp(v1, (i + 1) / (k + 1)) for i in range(k)]
        for v in samples:
            d = v - Y
            x = abs(d.x)
            if x > W + 1:
                continue
            a_, b_ = d.dot(down), d.dot(aft)
            r = math.hypot(a_, b_)
            if r < .3 or r > L * 1.15 or b_ < -.05:
                continue
            phi = math.degrees(math.atan2(b_, a_))
            if -5 < phi < BACK_MAX:
                pts.append((x, r, max(phi - math.degrees(BACK_ROOM / r), 0)))
    grid = []
    for xi in range(BACK_X):
        gx = W * xi / (BACK_X - 1)
        for ri in range(BACK_R):
            gr = L * (ri + 1) / BACK_R
            lim = BACK_MAX
            for x, r, phi in pts:
                lim = min(lim, phi + BACK_SLOPE * abs(gr - r) + BACK_SLOPE_X * abs(gx - x))
            grid.append(round(lim, 1))
    e["back"] = grid
    e["back_w"] = round(W, 3)
    print("[sprit-back]", e["yard"], "length", round(L, 2), "half", round(W, 2), "parts", len(pts),
          [grid[k * BACK_R:(k + 1) * BACK_R] for k in range(BACK_X)])
# The tiers' shares of the canvas, for thrust and the sail orders: old Victory's (the user: her numbers; "[VictoryRig] HMSVictory:
# tier shares" in Logs/scene-rebuild.log, 2026-12-20; this layout alone gives 0.235 / 0.683). MECHANICS.md M2.12
RIG["tier_shares"] = [0.184, 0.698]
PLOT["masts"] = [[m["base"], m["top"]] for m in RIG["masts"]]
PLOT["yards"] = [v3(WORLD[n].translation) for n in WORLD if n.startswith("Yard_")]
with open(os.path.join(OUT, NAME + ".sails_plot.json"), "w") as f:
    json.dump(PLOT, f)


# ---------------------------------------------------------------- export
for o in list(src.values()) + list(ours.values()):
    bpy.data.objects.remove(o)
RIG["ref"] = {"node": CANNONS[0]["node"], "pos": CANNONS[0]["breech"]}
RIG["helm_wheel"] = {"node": "HelmWheel", "axis": "z", "pos": v3(C1 + OFF)}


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

if REND:
    sc = scene
    sc.render.engine = "BLENDER_WORKBENCH"
    sh = sc.display.shading
    sh.light, sh.color_type, sh.show_cavity, sh.show_backface_culling = "STUDIO", "TEXTURE", True, True   # one-sided, as in Unity
    sc.world = bpy.data.worlds.new("w")
    sc.world.color = (.5, .6, .7)
    sc.view_settings.view_transform = "Standard"
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
    sc.collection.objects.link(cam)
    sc.camera = cam
    cam.data.type, cam.data.clip_end = "ORTHO", 900
    sc.render.resolution_x, sc.render.resolution_y = 1600, 1100
    for n, d, t, s in (("side", (1, 0, .05), (0, -4, 26), 118), ("bow", (.9, -1, .3), (0, -27, 10), 44), ("stern", (.9, 1, .3), (0, 22, 8), 40),
                       ("deck", (.7, -.8, .9), (0, 12, 9), 24), ("wheel", (.8, -1, .55), (0, 14.5, 9.5), 12), ("whole", (.9, 1, .35), (0, -4, 26), 122)):
        d = Vector(d).normalized()
        cam.location = Vector(t) + d * 300
        cam.rotation_euler = (-d).to_track_quat("-Z", "Y").to_euler()
        cam.data.ortho_scale = s
        sc.render.filepath = os.path.join(REND, n + ".png")
        bpy.ops.render.render(write_still=True)
