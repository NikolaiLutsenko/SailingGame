"""What every converter of a finished model shares (#276): the model's loose parts -> the node layout VictoryRigBuilder reads.

A ship's own script (import_<ship>.py) gives the numbers and calls these in order; import_agamemnon.py is the sample. The first three
converters (import_victory_v2 / santisima_2 / implacable) were written before this module and keep their own copies.
What can go wrong with such models: ShipProjects/HMS_Victory_V2/NOTES.md.

Frames: the SOURCE frame is metres, bow -Y, up Z, centre line x = cx; ours has its origin on the waterline amidships.
Every number a ship's script gives is in the SOURCE frame unless it says otherwise.
"""
import bpy, bmesh, os, json, math, hashlib, shutil
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree
from collections import defaultdict

SHIPS = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "../../../SailingGame/Assets/_Project/Art/Ships"))
GUN_L, TRUCKS = 2.381, .926            # our Victory's gun at scale 1: its length, the bore over the trucks' feet
WAIST_RISE = .08                       # a full gun in a low port may lift its bore by this much, or the barrel leaves the port


class Part:
    __slots__ = ("faces", "mat", "src", "a", "b", "c", "n", "done")


def v3(v):
    return [round(v.x, 4), round(v.y, 4), round(v.z, 4)]


def verts_of(p):
    return [v for f in p.faces for v, _ in f]


def mean(vs):
    vs = list(vs)
    return sum(vs, Vector()) / len(vs)


def off_rope(v, lo, hi):
    """How far a point is from the stretch between two others."""
    d = hi - lo
    return (v - lo - d * max(0, min(1, (v - lo).dot(d) / max(d.length_squared, 1e-6)))).length


def tris(o):
    return sum(len(f.vertices) - 2 for f in o.data.polygons)


def rot_frame(up):
    """Local Z along a spar, local X athwartships."""
    z = Vector(up).normalized()
    y = z.cross(Vector((1, 0, 0))).normalized()
    return Matrix((y.cross(z), y, z)).transposed().to_4x4()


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


def build_mesh(name, faces, inv=Matrix(), smooth=40):
    """faces: [(material, [(co, uv)])]; inv takes them to the mesh's own frame."""
    names, verts, vl, fl, uvs, mi, seen = [], {}, [], [], [], [], set()
    for m, f in faces:
        idx = []
        key = frozenset(tuple(round(x, 4) for x in co) for co, _ in f)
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


def stay_corner(vs):
    """The fore corner on the stay: of a four-cornered staysail the upper one (the farthest over the line from the lower one to the head)"""
    low, head = max(vs, key=lambda v: -v.y - v.z), max(vs, key=lambda v: v.z)
    d = (head - low).normalized()
    over = lambda v: (v.z - low.z) * d.y - (v.y - low.y) * d.z
    top = max(vs, key=over)
    return top if over(top) > .5 else low


class Ship:
    """One model on its way. sails, shrouds, nets, guns, standing / running (ropes), spars: sets of source numbers; the rest is the hull's.
    scale: the model is made this much larger first, every other number is in the enlarged frame."""

    def __init__(s, src, ours, out, name, prefix, cx, oy, wl, mat_names, sails, shrouds, nets, guns, standing, running, spars, skip=(), number=None, scale=1, grow=1):
        """grow: the finished ship is made this much larger (finish); our guns, wheel and lantern keep their own size on her."""
        s.grow = grow
        s.ours_path, s.out, s.name, s.prefix, s.cx = ours, out, name, prefix, cx
        s.off = Vector((-cx, -oy, -wl))
        s.tex = os.path.join(out, "textures")
        s.mat_names, s.mats, s.by_hash = mat_names, {}, {}
        s.SAILS, s.SHROUDS, s.NETS, s.GUNS, s.RUNNING, s.SPARS = map(set, (sails, shrouds, nets, guns, running, spars))
        s.ROPES = s.RUNNING | set(standing)
        shutil.rmtree(s.tex, ignore_errors=True)
        os.makedirs(s.tex)
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.ops.import_scene.gltf(filepath=src)
        bpy.context.view_layer.update()
        number = number or (lambda o: int(o.name.split("_")[-1]))
        s.src = {number(o): o for o in bpy.data.objects if o.type == "MESH"}
        if scale != 1:
            for o in s.src.values():
                w = Matrix.Scale(scale, 4) @ o.matrix_world
                o.parent = None
                o.matrix_world = w
            bpy.context.view_layer.update()
        first = set(bpy.data.objects)
        bpy.ops.import_scene.gltf(filepath=ours)
        bpy.context.view_layer.update()
        s.ours = {o.name: o for o in bpy.data.objects if o not in first}
        for n, o in s.ours.items():          # free their names for the new ship's nodes
            o.name = "ours_" + n
            if o.data:
                o.data.name = "ours_" + n
        s.ours_uri = {}
        for im in json.load(open(ours, encoding="utf-8"))["images"]:
            s.ours_uri[os.path.basename(im["uri"])] = os.path.normpath(os.path.join(os.path.dirname(ours), im["uri"]))
        s.rope_mat = bpy.data.materials["Rope"]
        s.root = bpy.data.objects.new(name, None)
        bpy.context.scene.collection.objects.link(s.root)
        s.made, s.world = {}, {name: Matrix()}
        s.rig = {"masts": [], "sails": [], "ropes": [], "cannons": [], "rudder": "Rudder"}
        s._split(set(skip))
        s._sides()
        s.sail_parts, s.sail_cloth = defaultdict(list), defaultdict(list)
        for p in s.parts:
            if p.src in s.SAILS:
                p.done = True
                s.sail_parts[p.src] += verts_of(p)
                s.sail_cloth[p.src] += [v for f in p.faces if min((a[0] - b[0]).length for a, b in zip(f, f[1:] + f[:1])) > .16 for v, _ in f]

    # ------------------------------------------------------------ materials: one per picture
    def _mat_of(s, o):
        ims = [n.image for n in o.data.materials[0].node_tree.nodes if n.type == "TEX_IMAGE" and n.image]
        im = next((i for i in ims if i.name in s.mat_names), None)      # (the others: normals, roughness)
        if im is None:      # sails, nets and shrouds: made anew
            return None
        h = hashlib.md5(im.packed_file.data).hexdigest()
        if h not in s.by_hash:
            n = s.prefix + s.mat_names[im.name]
            if n not in s.mats:      # (the same picture twice, as .png and as .jpeg)
                f = os.path.join(s.tex, n + "_baseColor.png")
                im.filepath_raw = f
                im.file_format = "PNG"
                im.save()
                s.mats[n] = new_mat(n, bpy.data.images.load(f))
                print("[mat]", n, im.name, tuple(im.size))
            s.by_hash[h] = s.mats[n]
        return s.by_hash[h]

    def mat(s, n):
        return s.mats[s.prefix + n]

    # ------------------------------------------------------------ loose parts
    def _split(s, skip):
        s.parts = []
        for k in sorted(s.src):
            if k in skip:
                continue
            o = s.src[k]
            m = s._mat_of(o)
            bm = bmesh.new()
            bm.from_mesh(o.data)
            bm.transform(o.matrix_world)
            bm.verts.index_update()
            key, root, ids = {}, [], []      # islands by position (the mesh is split along its UV seams)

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
                p.src, p.mat, p.n, p.done = k, m, len(fs), False
                vs = [v.co for f in fs for v in f.verts]
                p.a = Vector([min(v[i] for v in vs) for i in range(3)])
                p.b = Vector([max(v[i] for v in vs) for i in range(3)])
                p.c = (p.a + p.b) / 2
                p.faces = [[(l.vert.co.copy(), l[uv].uv.copy() if uv else Vector((0, 0))) for l in f.loops] for f in fs]
                s.parts.append(p)
            bm.free()
        print("[parts]", len(s.parts))

    def _sides(s):
        """Which side is out. The sources were drawn two-sided: whole sheets face inwards, their normals too, and the ship's shader
        draws one side. Every loose part gets one winding, and rays tell which of its sides sees the sky; a thin sheet open on both
        sides is doubled."""
        dirs = [Vector((math.sqrt(1 - z * z) * math.cos(i * 2.39996), math.sqrt(1 - z * z) * math.sin(i * 2.39996), z))
                for i, z in ((i, (i + .5) / 14) for i in range(14))]
        see_through = s.SAILS | s.SHROUDS | s.GUNS | s.NETS
        bv, bf = [], []
        for p in s.parts:
            if p.src not in see_through:
                for f in p.faces:
                    bf.append(range(len(bv), len(bv) + len(f)))
                    bv += [v for v, _ in f]
        tree = BVHTree.FromPolygons(bv, bf)

        def openness(c, n):
            """(share of rays that reach the sky, mean free way up to 10 m) over the side n of a face"""
            q = n.to_track_quat("Z", "Y")
            sky = way = 0
            for d in dirs:
                h = tree.ray_cast(c + n * .004, q @ d, 70)
                sky += h[0] is None
                way += min(h[3], 10) if h[0] is not None else 10
            return sky / len(dirs), way / len(dirs)

        turned = doubled = 0
        for p in s.parts:
            if p.src in see_through:
                continue
            bm, vmap, fmap = bmesh.new(), {}, []
            for f in p.faces:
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
            vote = 0
            for _, f in sorted(live, key=lambda x: -x[1].calc_area())[:24]:
                (s0, w0), (s1, w1) = openness(f.calc_center_median(), f.normal), openness(f.calc_center_median(), -f.normal)
                vote += f.calc_area() * ((s0 - s1) * 10 + (w0 - w1) * .1)
            sheet = any(len(e.link_faces) == 1 for e in bm.edges)
            out = []
            for i, f in live:
                src_f, (bf_, order) = p.faces[i], fmap[i]
                lv = [l.vert for l in bf_.loops]      # bmesh may have turned the face: does its loop order still run as ours?
                same = lv[(lv.index(order[0]) + 1) % len(lv)] == order[1]
                face = src_f if same == (vote >= 0) else src_f[::-1]
                turned += face is not src_f
                out.append(face)
                if sheet and openness(f.calc_center_median(), f.normal if vote < 0 else -f.normal)[0] > .1:
                    out.append(face[::-1])
                    doubled += 1
            p.faces = out
            bm.free()
        print("[sides] faces turned", turned, "doubled", doubled)

    # ------------------------------------------------------------ the decks: our Victory's planks, 4 m a tile, U along the ship
    def deck(s, name="Deck"):
        old, new = s.mat(name), bpy.data.materials["Deck"]
        dv, df = [], []
        for p in s.parts:
            if p.mat == old:
                p.mat = new
                for k, f in enumerate(p.faces):
                    df.append(range(len(dv), len(dv) + len(f)))
                    dv += [v for v, _ in f]
                    n = (f[1][0] - f[0][0]).cross(f[2][0] - f[0][0])
                    flat, side = abs(n.z) > max(abs(n.x), abs(n.y)), abs(n.x) > abs(n.y)
                    p.faces[k] = [(v, Vector(((v.y + s.off.y) / 4, (v.x + s.off.x) / 4) if flat else ((v.y if side else v.x) / 4, v.z / 4))) for v, _ in f]
        s.deck_tree = BVHTree.FromPolygons(dv, df)

    def deck_z(s, y, x=None, under=60):
        """The highest deck under a height."""
        hit = s.deck_tree.ray_cast(Vector((s.cx + .01 if x is None else x, y, under)), Vector((0, 0, -1)))[0]
        return hit.z if hit else 0          # (0: through the hatches of every deck)

    def well(s, y0, y1, below):
        """The open waist: where the planks 2 m off the centre line lie lower than `below`."""
        low = [y / 10 for y in range(int(y0 * 10), int(y1 * 10), 5) if max(s.deck_z(y / 10, s.cx + x) for x in (-2.0, 2.0)) < below]
        print("[well]", min(low), max(low))
        return min(low), max(low)

    def planks(s, srcs, inside):
        """Decks that are one sheet with the sides: the level faces inside() picks (by their middle) become parts of "Deck"."""
        n = s.prefix + "Deck"
        m = s.mats.setdefault(n, bpy.data.materials.get(n) or new_mat(n, None))
        new, area = [], 0
        for p in s.parts:
            if p.src not in srcs:
                continue
            keep, flat = [], []
            for f in p.faces:
                c, k = mean(v for v, _ in f), (f[1][0] - f[0][0]).cross(f[2][0] - f[0][0])
                up = k.length > 1e-9 and k.z / k.length > .93
                (flat if up and inside(c) else keep).append(f)
                area += k.length / 2 if up and inside(c) else 0
            if flat:
                q = Part()
                q.faces, q.mat, q.src, q.n, q.done = flat, m, p.src, len(flat), False
                vs = verts_of(q)
                q.a, q.b = (Vector([g(v[i] for v in vs) for i in range(3)]) for g in (min, max))
                q.c = (q.a + q.b) / 2
                p.faces = keep
                new.append(q)
        s.parts = [p for p in s.parts if p.faces] + new
        print("[planks]", sum(q.n for q in new), "faces", round(area), "m2")

    def open_ports(s, ports, lids, w=.72, h=.68, up=100):
        """A model with its ports shut: every port gets a dark opening over the lid and the lid itself, raised. ports: (y, z) of the
        middles; lids: the parts of those lids that are parts of their own - they swing up, the others' are their copies. Gives
        the raised lids' faces; the openings are "PortLining" (ShipLanterns lights them at night)."""
        m = new_mat(s.prefix + "PortBlack", None)
        m.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = m.diffuse_color = (.01, .01, .01, 1)
        bv, bf = [], []
        for p in s.parts:
            if not p.done and p.src not in s.SPARS | s.ROPES | s.SAILS | s.SHROUDS:
                for f in p.faces:
                    bf.append(range(len(bv), len(bv) + len(f)))
                    bv += [v for v, _ in f]
        tree = BVHTree.FromPolygons(bv, bf)
        dark, raised, places = [], [], []
        for y, z in ports:
            for sd in (1, -1):
                hit = lambda y, z: tree.ray_cast(Vector((s.cx + sd * 30, y, z)), Vector((-sd, 0, 0)))[0]
                mid = hit(y, z).x

                def x(y, z):          # (a corner over the rail has no side behind it: the middle's)
                    h = hit(y, z)
                    return h.x if h and abs(h.x - mid) < .5 else mid
                out = Vector((sd * .02, 0, 0))
                q = [Vector((x(y + a * (w / 2 - .06), z + b * (h / 2 - .06)), y + a * w / 2, z + b * h / 2)) + out for a, b in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
                dark.append((m, [(v + s.off, Vector((0, 0))) for v in (q if sd > 0 else q[::-1])]))
                lid = min((p for p in lids if (p.c.x - s.cx) * sd > 0), key=lambda p: (p.c - Vector((p.c.x, y, z))).length)
                hinge = Vector(((q[2].x + q[3].x) / 2, y, z + h / 2))
                turn = Matrix.Rotation(math.radians(-sd * up), 3, "Y")
                old = Vector((max(v.x * sd for v in verts_of(lid) if v.z > lid.b.z - .1) * sd, lid.c.y, lid.b.z))
                raised += [(lid.mat, [(hinge + turn @ (v - old) + s.off, u) for v, u in f]) for f in lid.faces]
                if sd > 0:
                    places.append((y, x(y, z), z))
        for p in lids:
            if any(abs(p.c.y - y) < .3 and abs(p.c.z - z) < .3 for y, z in ports):
                p.done = True
        s.node("PortLining", dark)
        print("[ports]", len(places), "a side, side x", [round(x, 2) for _, x, _ in places])
        return raised, places

    # ------------------------------------------------------------ building nodes
    def add(s, name, me, parent, world):
        ob = bpy.data.objects.new(name, me)
        bpy.context.scene.collection.objects.link(ob)
        if ob.name != name:
            raise RuntimeError(f"name taken: {name}")
        ob.parent = parent or s.root
        ob.matrix_parent_inverse = Matrix()
        ob.matrix_basis = s.world[ob.parent.name].inverted() @ world
        s.world[name], s.made[name] = world, ob
        return ob

    def node(s, name, faces, parent=None, world=Matrix()):
        if not faces:
            print("[empty]", name)
            return None
        return s.add(name, build_mesh(name, faces, world.inverted()), parent, world)

    def take(s, sel, xf=None):
        """The faces of every free part that sel() picks, moved to our ship space; the parts are used up."""
        out = []
        for p in s.parts:
            if not p.done and sel(p):
                p.done = True
                out += [(p.mat, [((xf @ v if xf else v) + s.off, u) for v, u in f]) for f in p.faces]
        return out

    def part(s, srcs, n, y0, y1, z0, z1):
        r = [p for p in s.parts if p.src in srcs and p.n == n and y0 <= p.c.y <= y1 and z0 <= p.c.z <= z1]
        if not r:
            raise RuntimeError(f"part not found {srcs} {n} {y0} {y1} {z0} {z1}")
        return max(r, key=lambda p: (p.b - p.a).length)

    # ------------------------------------------------------------ guns: the model's places, our old Victory's meshes
    # Both meshes lie along +X out of the port, the origin on the bore's axis at the breech. "Cannon" = the full gun of the open
    # decks (ShipGunCrews gives it its men), "Lite" = the barrel alone (closed decks)
    def gun_place(s, barrel, foot):
        """(y, the muzzle's x, the bore's z, the trucks' foot) of a port-side barrel part."""
        vs = verts_of(barrel)
        tip, back = mean(v for v in vs if v.x > barrel.b.x - .2), mean(v for v in vs if v.x < barrel.a.x + .4)
        return back.y * .25 + tip.y * .75, barrel.b.x, (tip.z + back.z) / 2, foot

    def guns(s, rows):
        """rows: (name, scale, radius, places, full) - full(y) is None for a barrel alone, "deck" for a gun standing on the deck under
        it, "waist" for one whose carriage is lowered to its port."""
        full, lite = s.ours["Cannon_L_Quarter_01"].data, s.ours["Cannon_L_Lower_01"].data
        assert [sum(len(f.vertices) - 2 for f in m.polygons) for m in (full, lite)] == [1608, 370]
        full.name, lite.name = "AleksandrCannon", "AleksandrCannonLite"      # (their own names again: the game knows a closed deck's gun by "Lite")
        assert (full.name, lite.name) == ("AleksandrCannon", "AleksandrCannonLite")
        crews = 0
        for nm, sc, rad, places, how in rows:
            sc, rad = sc / s.grow, rad / s.grow
            L = GUN_L * sc
            for i, (y, tipx, z, foot) in enumerate(sorted(places), 1):
                kind, sz = how(y), sc
                if kind == "waist":
                    sz = min(sc, (z - foot + WAIST_RISE) / TRUCKS)
                    print("[gun]", nm, i, "y", round(y, 1), "bore over the trucks", round(z - foot, 2), "->", round(TRUCKS * sz, 2), "height scale", round(sz / sc, 2))
                    z = foot + TRUCKS * sz
                elif kind == "deck":
                    dz = s.deck_z(y, tipx - L * .75, z + .5) + TRUCKS * sc - z
                    print("[gun]", nm, i, "y", round(y, 1), "the bore moves by", round(dz, 2), "to stand on the deck")
                    z += dz
                crews += 2 * bool(kind)
                for sd, sg in (("L", 1), ("R", -1)):
                    pos = Vector((sg * (tipx - s.cx - L), y + s.off.y, z + s.off.z))
                    n = f"Cannon_{sd}_{nm}_{i:02d}"
                    s.add(n, full if kind else lite, None, Matrix.Translation(pos) @ (Matrix.Rotation(math.pi, 4, "Z") if sg < 0 else Matrix()) @ Matrix.Diagonal((sc, sc, sz, 1)))
                    s.rig["cannons"].append({"node": n, "side": "Port" if sg > 0 else "Starboard", "breech": v3(pos),
                                             "muzzle": v3(pos + Vector((sg * L, 0, 0))), "radius": rad})
        for p in s.parts:
            if p.src in s.GUNS:
                p.done = True
        print("[guns] per side", {r[0]: len(r[3]) for r in rows}, "all", len(s.rig["cannons"]), "full, with men", crews)

    # ------------------------------------------------------------ masts and yards
    def masts(s, masts, yards, boom_srcs, deck_y, yardarm_z=20, boom_n=()):
        """masts: name -> y (the belt on deck), lower (the lower mast's part), top / cross (z of the top's gear, of the crosstrees'),
        pole (a source whose highest part near the mast is its truck). yards: (node, sources, z from, z to). yardarm_z: running ropes
        that reach over it away from the masts hung on the yards. boom_n: the studding-sail booms lie in the yards' own meshes - their
        parts by the number of faces."""
        s.MASTS, cx = masts, s.cx
        for M in masts.values():
            M["deck"] = max(s.deck_z(M["y"][1] + d, cx + x) for d in (0, .6) for x in (-1.3, 1.3))      # (beside the mast: a hatch may lie right abaft it)
        s.rig["deck_z"] = round(s.deck_z(deck_y) + s.off.z, 3)
        print("[decks] at the masts", {k: round(M["deck"], 2) for k, M in masts.items()}, "deck_z", s.rig["deck_z"])
        info, booms = {}, {}

        def is_boom(p):
            return p.src in boom_srcs or p.n in boom_n
        for n, srcs, z0, z1 in yards:
            ps = [p for p in s.parts if p.src in srcs and z0 <= p.c.z <= z1]
            spar = max((p for p in ps if p.a.x < cx < p.b.x), key=lambda p: p.b.x - p.a.x)
            ps = [p for p in ps if abs(p.c.z - spar.c.z) < 1.3]       # (the lifts' upper blocks are the mast's)
            half = max(p.b.x for p in ps if not is_boom(p)) - cx       # (the yardarms are parts of their own)
            booms[n] = {id(p) for p in ps if is_boom(p)}
            # the footropes under the yard (the lifts are made anew: they follow the yard)
            ps += [p for p in s.parts if p.src in s.ROPES and not (p.n == 8 and (p.b - p.a).length > 3) and (p.b - p.a).length < 16
                   and abs(p.c.y - spar.c.y) < 1.2 and spar.c.z - 2.8 < p.c.z < spar.c.z + .8]
            info[n] = (Vector((cx, spar.c.y, spar.c.z)), half, {id(p) for p in ps})
            print("[yard]", n, "half", round(half, 2), "z", round(spar.c.z + s.off.z, 2), "parts", len(ps), "booms", len(booms[n]))
        of_yards = set().union(*(i for _, _, i in info.values()))
        for p in s.parts:          # what hung on the yardarms (lifts, braces, the old sails' ropes) is made anew: it follows the yards
            if p.src in s.RUNNING and id(p) not in of_yards and any(v.z > yardarm_z and abs(v.x - cx) > 3 for v in verts_of(p)):
                p.done = True
        s.M, s.mast_ob, s.top_pt = {}, {}, {}
        for mn, M in masts.items():
            lp = s.part({M["lower"][0]}, *M["lower"][1:])
            vs = verts_of(lp)
            a, b = mean(v for v in vs if v.z < lp.a.z + .5), mean(v for v in vs if v.z > lp.b.z - .5)
            a.x = b.x = cx
            up = (b - a).normalized()
            base = a + up * ((M["deck"] - a.z) / up.z)
            s.M[mn] = (Matrix.Translation(base + s.off) @ rot_frame(up), base, up)
            tp = max((p for p in s.parts if p.src == M["pole"] and M["y"][0] - 1 < p.c.y < M["y"][1] + 1), key=lambda p: p.b.z)
            s.top_pt[mn] = top = mean(v for v in verts_of(tp) if v.z > tp.b.z - .1)
            s.mast_ob[mn] = s.node(f"Mast_{mn}", s.take(lambda p: p is lp), None, s.M[mn][0])
            s.rig["masts"].append({"name": mn, "node": f"Mast_{mn}", "base": v3(base + s.off),
                                   "break_z": round(M["deck"] + s.off.z + 2.1, 3), "top": v3(top + s.off)})
            print("[mast]", mn, "base", v3(base + s.off), "rake", round(math.degrees(math.atan2(up.y, up.z)), 2), "top", v3(top + s.off))
        s.yards = []
        for n, *_ in yards:
            mn = n.split("_")[1]
            c, half, ids = info[n]
            ob = s.node(n, s.take(lambda p: id(p) in ids - booms[n]), s.mast_ob[mn], Matrix.Translation(c + s.off) @ s.M[mn][0].to_3x3().to_4x4())
            if booms[n]:      # (the sail is as wide as the yard's own mesh)
                s.node(n.replace("Yard_", "StunsailBooms_"), s.take(lambda p: id(p) in booms[n]), ob, s.world[n])
            s.copy_sail(n, ob, half)
            s.yards.append((ob, half, mn))

    def mast_y(s, mn, z):
        """The mast with its topmasts (they stand before the lower mast): its y at a height."""
        a, b = s.M[mn][1], s.top_pt[mn]
        return a.y + (b.y - a.y) * (z - a.z) / (b.z - a.z)

    def copy_sail(s, our_yard, yard_ob, half):
        """Our furled canvas, as long as this yard, lying on it as on ours."""
        o, y = s.ours[our_yard.replace("Yard_", "Sail_")], s.ours[our_yard]
        me = o.data.copy()
        n = yard_ob.name.replace("Yard_", "Sail_")
        me.name = n
        me.transform(Matrix.Diagonal((half * .82 / max(abs(v.co.x) for v in o.data.vertices), 1, 1, 1)))
        s.add(n, me, yard_ob, s.world[yard_ob.name] @ (y.matrix_world.inverted() @ o.matrix_world))

    def spanker(s, srcs, boom, gaff, boom_z, gaff_z):
        """boom, gaff: the two spars' parts; *_z: the belts of z whose parts go with each."""
        ends = {}
        for n, sel, (z0, z1) in (("Boom_Mizzen", boom, boom_z), ("Gaff_Mizzen", gaff, gaff_z)):
            vs = verts_of(sel)
            a, b = mean(v for v in vs if v.y < sel.a.y + .4), mean(v for v in vs if v.y > sel.b.y - .4)
            a.x = b.x = s.cx
            x = (b - a).normalized()
            y = Vector((0, 0, 1)).cross(x).normalized()
            s.node(n, s.take(lambda p: p.src in srcs and z0 < p.c.z < z1), s.mast_ob["Mizzen"],
                   Matrix.Translation(a + s.off) @ Matrix((x, y, x.cross(y))).transposed().to_4x4())
            ends[n] = (a + s.off, b + s.off)
        (ba, bb), (ga, gb) = ends["Boom_Mizzen"], ends["Gaff_Mizzen"]
        o = s.ours["Sail_Mizzen_Spanker"]
        me = o.data.copy()
        me.name = "Sail_Mizzen_Spanker"
        me.transform(Matrix.Diagonal(((gb - ga).length * .9 / max(v.co.x for v in me.vertices), 1, 1, 1)))
        s.add("Sail_Mizzen_Spanker", me, s.made["Gaff_Mizzen"], s.world["Gaff_Mizzen"] @ (s.ours["Gaff_Mizzen"].matrix_world.inverted() @ o.matrix_world))
        up = Vector((0, 0, 1))
        s.spanker_p = [ba.lerp(bb, .03) + up * .35, ga.lerp(gb, .03) - up * .25, ga.lerp(gb, .95) - up * .2, ba.lerp(bb, .93) + up * .3]

    def lateen(s, srcs, yard, throat_y, sail):
        """A mizzen on a long slanting yard, without a boom: the sail hangs from the yard's part abaft the mast. throat_y: where the yard
        passes the mast; sail: the source's own sail, its lower corners are ours - or the corners themselves (tack, clew)."""
        vs = verts_of(yard)
        a, b = mean(v for v in vs if v.y < yard.a.y + .4), mean(v for v in vs if v.y > yard.b.y - .4)
        a.x = b.x = yard.c.x
        x = (b - a).normalized()
        y = Vector((0, 0, 1)).cross(x).normalized()
        ga, gb = a + x * ((throat_y - a.y) / x.y) + s.off, b + s.off
        s.node("Gaff_Mizzen", s.take(lambda p: p.src in srcs), s.mast_ob["Mizzen"], Matrix.Translation(ga) @ Matrix((x, y, x.cross(y))).transposed().to_4x4())
        o = s.ours["Sail_Mizzen_Spanker"]
        me = o.data.copy()
        me.name = "Sail_Mizzen_Spanker"
        me.transform(Matrix.Diagonal(((gb - ga).length * .9 / max(v.co.x for v in me.vertices), 1, 1, 1)))
        s.add("Sail_Mizzen_Spanker", me, s.made["Gaff_Mizzen"], s.world["Gaff_Mizzen"] @ (s.ours["Gaff_Mizzen"].matrix_world.inverted() @ o.matrix_world))
        if isinstance(sail, int):
            low = [v + s.off for v in s.sail_parts[sail]]
            y0, y1 = min(v.y for v in low), max(v.y for v in low)
            tack, clew = (min((v for v in low if abs(v.y - e) < 1.2), key=lambda v: v.z) for e in (y0, y1))
        else:
            tack, clew = (v + s.off for v in sail)
        s.spanker_p = [Vector((0, v.y, v.z)) for v in (tack, ga.lerp(gb, .03), ga.lerp(gb, .95), clew)]
        print("[lateen]", *map(v3, s.spanker_p))

    # ------------------------------------------------------------ shrouds
    def unknot(s, src, tubes):
        """Shrouds that are one net, knotted at every ratline, go into black wedges far off (ShipLodRemesh, #284). The net's upright ropes
        become parts of their own under the source `tubes`, for shrouds() to make ropes and ratlines of."""
        made = 0
        for p in [p for p in s.parts if p.src == src and not p.done]:
            p.done = True
            edges = [(a, c) for f in p.faces for (a, _), (c, _) in zip(f, f[1:] + f[:1])]

            def cut(z):
                """Where the ropes pass a height: the middles of the bunches of crossing points, along the ship."""
                at = sorted(((lambda q: (round(q.y, 3), round(q.x, 3)))(a.lerp(c, (z - a.z) / (c.z - a.z))) for a, c in edges if (a.z - z) * (c.z - z) < 0))
                out = []
                for y, x in at:
                    q = next((g for g in out if abs(g[-1][0] - y) < .05 and abs(g[-1][1] - x) < .09), None)
                    q.append((y, x)) if q else out.append([(y, x)])
                return [Vector((sum(x for _, x in g) / len(g), sum(y for y, _ in g) / len(g), z)) for g in out if max(y for y, _ in g) - min(y for y, _ in g) < .2]
            h = p.b.z - p.a.z
            cuts = {k: [cut(p.a.z + h * (k + i * .004)) for i in range(-8, 9)] for k in (.15, .6)}
            n = min(max(map(len, c)) for c in cuts.values())          # (a cut through a ratline sees one long bunch)
            lo, hi = (next(c for c in cs if len(c) == n) if any(len(c) == n for c in cs) else max(cs, key=len)[:n] for cs in cuts.values())
            for a, c in zip(sorted(lo, key=lambda v: v.y), sorted(hi, key=lambda v: v.y)):
                ends = []
                for at, other, step in ((a, c, -.12), (c, a, .12)):       # (the model's ropes sag: each is followed to its end)
                    d, last, z, gap = (at - other) / (at.z - other.z), at, at.z, 0
                    while gap < 4 and p.a.z < z + step < p.b.z:
                        z += step
                        want = last + d * (z - last.z)
                        near = min(cut(z), key=lambda v: (v - want).length, default=None)
                        if near is None or (near - want).length > .1:
                            gap += 1
                            continue
                        if abs(z - last.z) > .1:
                            d = d.lerp((near - last) / (near.z - last.z), .3)
                        last, gap = near, 0
                    ends.append(last)
                d = (c - a) / (c.z - a.z)
                zs = [v.z for v in verts_of(p) if (v - (a + d * (v.z - a.z))).length < .12]      # (a straight one is lost where others join it)
                if min(zs) < ends[0].z - .1:
                    ends[0] = a + d * (min(zs) - a.z)
                if max(zs) > ends[1].z + .1:
                    ends[1] = a + d * (max(zs) - a.z)
                q = Part()
                q.src, q.mat, q.done = tubes, p.mat, False
                q.faces = rope(*ends, .03, s.rope_mat)
                q.faces = [f for _, f in q.faces]
                vs = verts_of(q)
                q.n, q.a, q.b = len(q.faces), *(Vector([g(v[i] for v in vs) for i in range(3)]) for g in (min, max))
                q.c = (q.a + q.b) / 2
                s.parts.append(q)
                made += 1
        s.SHROUDS = {tubes}
        print("[unknot] ropes", made)

    def shrouds(s, deck_top=18, inner=False, tubes=()):
        """The source's are flat pictures of ropes whose transparency is lost (and the ship's shader has none): real ropes instead.
        Every strip of a sheet lies between two ropes: the edges that run along V are the ropes. deck_top: a rope from below it comes
        from the channels. inner: the model's lower shrouds fork under the top, to the masthead and out to its rim - the masthead's are
        the whole ropes, they come first. tubes: sources whose parts are whole ropes already, not pictures."""
        lines_of = defaultdict(list)
        for p in s.parts:
            if p.src not in s.SHROUDS:
                continue
            p.done = True
            link, at = defaultdict(set), {}
            if p.src in tubes:
                vs = verts_of(p)
                at = {0: mean(v for v in vs if v.z < p.a.z + .05), 1: mean(v for v in vs if v.z > p.b.z - .05)}
                link = {0: {1}, 1: {0}}
            for f in () if p.src in tubes else p.faces:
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
                mn = min(s.MASTS, key=lambda m: abs(s.mast_y(m, hi.z) - hi.y))
                # (tier: the lower shrouds, the topmast's, the topgallant's, the futtocks under a top)
                zt, zc = s.MASTS[mn]["top"], s.MASTS[mn]["cross"]
                tier = 0 if lo.z < deck_top else 3 if hi.z < zt[1] - .4 and lo.z < zt[0] else 1 if lo.z < zc[0] - 4 else 2
                lines_of[mn, lo.x > s.cx, tier].append((lo, hi))
        if inner:          # a lower shroud cut in two where the futtocks leave it
            for (mn, side, tier), up in list(lines_of.items()):
                heads = [l for l in up if tier == 3 and abs(l[1].x - s.cx) < 1]
                if heads:
                    lines_of[mn, side, 3] = [l for l in up if l not in heads]
                    lines_of[mn, side, 0] = [(a, min(heads, key=lambda h: (h[0] - b).length)[1]) if min((h[0] - b).length for h in heads) < .3 else (a, b)
                                             for a, b in lines_of[mn, side, 0]]
        faces_of = defaultdict(list)
        for (mn, side, tier), lines in sorted(lines_of.items()):
            uniq, gap = [], (.22, .16, .12, .12)[tier]
            for l in sorted(lines, key=(lambda l: abs(l[1].x - s.cx)) if inner and tier == 0 else lambda l: (round(l[0].z * 2), l[1].z)):      # (the lowest feet first: a piece of a rope starts on the whole one)
                if all(off_rope(l[0], *k) > gap for k in uniq):
                    uniq.append(l)
            foot = sorted(a.z for a, _ in uniq)[len(uniq) // 2]
            if tier == 0:      # a rope whose lower piece the picture cut off goes on to the deadeyes
                uniq = [(b + (a - b) * ((b.z - foot) / (b.z - a.z)), b) if a.z > foot + 1 else (a, b) for a, b in uniq]
            uniq.sort(key=lambda l: l[0].y)
            faces = faces_of[mn]
            for a, b in uniq:
                faces += rope(a + s.off, b + s.off, (.04, .03, .024, .03)[tier], s.rope_mat, 4)
            if tier < 2 and len(uniq) > 1:
                z0, z1 = max(a.z for a, _ in uniq) + .5, min(b.z for _, b in uniq) - .9
                k = int((z1 - z0) / .42)
                for i in range(k + 1 if k else 0):
                    z = z0 + (z1 - z0) * i / k
                    at = [a.lerp(b, (z - a.z) / (b.z - a.z)) + s.off for a, b in uniq]
                    for q, r in zip(at, at[1:]):
                        faces += rope(q, r, .014, s.rope_mat)
            print("[shrouds]", mn, "port" if side else "starboard", "tier", tier, "lines", len(lines), "ropes", len(uniq), "z", round(uniq[0][0].z, 1), round(uniq[0][1].z, 1))
        for mn in s.MASTS:
            s.node(f"Shrouds_{mn}", faces_of[mn], s.mast_ob[mn], s.M[mn][0])

    # ------------------------------------------------------------ bowsprit
    def bowsprit(s, sprit, jib, spritsail, heel_y):
        """sprit, jib: the parts of each spar; spritsail: its yard's part or None; heel_y: fittings close to the spar go with it up to here."""
        def ends(ps):
            vs = [v for p in ps for v in verts_of(p)]
            lo, hi = min(v.z for v in vs), max(v.z for v in vs)
            if hi - lo > 2 * (max(v.y for v in vs) - min(v.y for v in vs)):      # (a sprit topmast: it stands on the bowsprit's end)
                return tuple(Vector((s.cx, c.y, c.z)) for c in (mean(v for v in vs if abs(v.z - e) < .6) for e in (lo, hi)))
            y1, y0 = max(v.y for v in vs), min(v.y for v in vs)
            a, b = mean(v for v in vs if v.y > y1 - .6), mean(v for v in vs if v.y < y0 + .6)
            a.x = b.x = s.cx
            return a, b
        (ha, hb), (ja, jb) = ends(sprit), ends(jib)
        s.bow_w = Matrix.Translation(ha + s.off) @ rot_frame(hb - ha)
        s.bow_ob = s.node("Bowsprit", s.take(lambda p: any(p is q for q in sprit)), None, s.bow_w)
        s.node("Bowsprit_Jibboom", s.take(lambda p: any(p is q for q in jib)), s.bow_ob, Matrix.Translation(ja + s.off) @ rot_frame(jb - ja))
        fore = hb.y + (ha.y - hb.y) * .22

        def dist(c):
            d = jb - ha
            return (c - ha - d * max(0, min(1, (c - ha).dot(d) / d.length_squared))).length
        if spritsail:
            c = Vector((s.cx, spritsail.c.y, spritsail.c.z))
            ob = s.node("Yard_Bowsprit_Spritsail", s.take(lambda p: p is spritsail or (p.src in s.ROPES | s.SPARS and (p.b - p.a).length < 12 and abs(p.c.x - s.cx) > 1
                        and abs(p.c.y - c.y) < .9 and abs(p.c.z - c.z) < 1.2)), s.bow_ob, Matrix.Translation(c + s.off))
            s.copy_sail("Yard_Bowsprit_Spritsail", ob, (spritsail.b.x - spritsail.a.x) / 2)
        s.node("Bowsprit_Fittings", s.take(lambda p: p.src in s.SPARS and p.a.z < jb.z + 2 and (p.c.y < fore or (p.c.y < heel_y and dist(p.c) < 1.1 and p.c.z > ha.z))), s.bow_ob, s.bow_w)
        print("[bowsprit]", v3(ha + s.off), v3(hb + s.off), "jib boom", v3(ja + s.off), v3(jb + s.off))

    # ------------------------------------------------------------ the rest of the spars, by mast and height
    def tops(s, rim_n=164, lantern="Main"):
        """rim_n: the faces of the tops' rims, or each mast's own part."""
        for mn, M in s.MASTS.items():
            W, base, up = s.M[mn]

            def near(p, r=4.6):
                y = (base + up * ((p.c.z - base.z) / up.z)).y
                return p.src in s.SPARS and abs(p.c.y - y) < r and p.a.z > M["deck"] + .6
            (t0, t1), (z0, z1) = M["top"], M["cross"]
            # Top_* is the platform alone, its origin on the planks: ShipLanterns stands a lantern by its after edge
            rim = rim_n[mn] if isinstance(rim_n, dict) else next(p for p in s.parts if not p.done and p.n == rim_n and near(p))
            floor = rim.b.z
            ids = {id(p) for p in s.parts if not p.done and near(p) and floor - .8 <= p.a.z and p.b.z <= floor + .12 and
                   rim.a.y - .1 <= p.a.y and p.b.y <= rim.b.y + .1 and (p is rim or p.n == 8 or max(p.b.x - p.a.x, p.b.y - p.a.y) > 3)}
            c = base + up * ((floor - base.z) / up.z) + s.off
            print("[top]", mn, "parts", len(ids), "planks", round(c.z, 2), "aft edge", round(rim.b.y + s.off.y, 2), "mast y", round(c.y, 2))
            s.node(f"Top_{mn}", s.take(lambda p: id(p) in ids), s.mast_ob[mn], Matrix.Translation(c) @ W.to_3x3().to_4x4())
            if mn == lantern:               # our lantern: the game cuts the pattern of all her others out of it
                o = s.ours["TopLantern_Main"]
                me = o.data.copy()
                me.name = "TopLantern_Main"
                me.transform(Matrix.Scale(1 / s.grow, 4) @ o.matrix_world)
                lo = Vector([min(v.co[i] for v in me.vertices) for i in range(3)])
                hi = Vector([max(v.co[i] for v in me.vertices) for i in range(3)])
                me.transform(Matrix.Translation((0, max(v.co.y for v in s.made[f"Top_{mn}"].data.vertices) - .5 / s.grow - (lo.y + hi.y) / 2, -lo.z)))
                s.add("TopLantern_Main", me, s.mast_ob[mn], s.world[f"Top_{mn}"].copy())
            gear = s.take(lambda p: near(p) and t0 - .1 <= p.a.z and p.b.z <= t1 + .1)
            s.node(f"Crosstrees_{mn}", s.take(lambda p: near(p) and z0 - .1 <= p.a.z and p.b.z <= z1 + .1), s.mast_ob[mn], W)
            s.node(f"Cap_{mn}", gear + s.take(lambda p: near(p, 3.2) and p.c.z < t0 and p.b.z > M["deck"] + 3), s.mast_ob[mn], W)
            s.node(f"Mast_{mn}_Top", s.take(lambda p: near(p) and t0 <= p.c.z < z0), s.mast_ob[mn], W)
            s.node(f"Mast_{mn}_TopGallant", s.take(lambda p: near(p) and p.c.z >= z0), s.mast_ob[mn], W)

    # ------------------------------------------------------------ standing ropes: to the mast (or the bowsprit) that holds their upper end
    def stays(s, bow_y, rail_z, blocks=()):
        """bow_y: before it the ropes are the bowsprit's; rail_z: the short things under it are lashings, the hull's. blocks: the sizes
        (faces) of the model's blocks: those on no rope of ours are dropped."""
        stay, lost, kept = defaultdict(set), [], []

        def mast_at(v, r=2.2):
            for mn, M in s.MASTS.items():
                if v.z > M["deck"] + 5 and abs(v.y - s.mast_y(mn, v.z)) < r and abs(v.x - s.cx) < 2.4:
                    return mn

        def on_top(p):          # the topmast shrouds' lanyards on the edge of a top
            for mn, M in s.MASTS.items():
                if M["top"][0] < p.c.z < M["top"][1] and abs(p.c.y - s.mast_y(mn, p.c.z)) < 4 and abs(p.c.x - s.cx) < 4.5:
                    return mn
        for p in s.parts:
            if p.done or p.src not in s.ROPES:
                continue
            vs = verts_of(p)
            hi, lo = max(vs, key=lambda v: v.z), min(vs, key=lambda v: v.z)
            m = mast_at(hi)
            if (p.b - p.a).length < 2.2:
                if p.b.z < rail_z and p.c.y > bow_y:
                    continue                                        # lashings on the channels, things on deck: the hull's
                m = mast_at(p.c, 4) or on_top(p) or ("Bow" if p.c.y < bow_y and p.c.z > rail_z - 7.5 else None)
            elif m is None and p.c.y < bow_y + .5 and p.b.z < rail_z + 6.5:
                m = "Bow"
            if m:
                stay[m].add(id(p))
                kept.append((m, lo, hi))
            elif p.b.z > rail_z:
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
        for e in [e for e in lost if e[0].c.y < bow_y and e[0].b.z < rail_z + 12.5]:
            lost.remove(e)
            stay["Bow"].add(id(e[0]))
            kept.append(("Bow", e[1], e[2]))

        for p in s.parts:       # the hearts and blocks on those ropes go with them
            if not p.done and p.src in s.SPARS and p.a.z > rail_z - 3.5 and p.n > 30:
                vs = verts_of(p)
                ends = (p.c, min(vs, key=lambda v: v.z), max(vs, key=lambda v: v.z))
                best = min(((min(off_rope(v, lo, hi) for v in ends), m) for m, lo, hi in kept), default=(9, None))
                if best[0] < 1.3:
                    stay[best[1]].add(id(p))
                elif p.n in blocks:
                    p.done = True
        for mn in s.MASTS:
            s.node(f"Stays_{mn}", s.take(lambda p: id(p) in stay[mn]), s.mast_ob[mn], s.M[mn][0])
        s.node("Bowsprit_Rigging", s.take(lambda p: id(p) in stay["Bow"]), s.bow_ob, s.bow_w)
        print("[ropes]", {k: len(v) for k, v in stay.items()}, "left out (they held the old sails):", len(lost),
              [([round(x, 1) for x in e[0].a], [round(x, 1) for x in e[0].b]) for e in lost[:12]])
        for e in lost:
            e[0].done = True

    def running(s, quarter):
        """Lifts and braces. quarter: where the main course's braces come down, (half width, y, z)."""
        def mast_pt(mn, z, side):
            return Vector((s.cx + side * .4, s.mast_y(mn, z), z)) + s.off
        for ob, half, mn in s.yards:
            W = s.world[ob.name]
            faces, ends, mb = [], [], None
            for sd in (-1, 1):
                arm, lift = W @ Vector((sd * (half - .35), 0, .1)), W @ Vector((sd * .35, .2, max(1.2, .34 * half)))
                zs = arm.z - s.off.z
                if mn == "Fore":
                    mb = "Main"
                    tgt = mast_pt(mb, max(zs - 3, s.MASTS[mb]["deck"] + 6.6), sd)
                elif mn == "Main" and "Course" in ob.name:
                    tgt = Vector((sd * quarter[0], quarter[1] + s.off.y, quarter[2] + s.off.z))
                elif mn == "Main":
                    mb = "Mizzen"
                    tgt = mast_pt(mb, min(max(zs - 2.5, s.MASTS[mb]["deck"] + 5), s.top_pt[mb].z - 4), sd)
                else:
                    mb = "Main"
                    tgt = mast_pt(mb, zs - 1.5, sd)
                for a, b in ((arm, lift), (arm, tgt)):
                    faces += rope(a, b, .03, s.rope_mat)
                    ends += v3(a) + v3(b)
            s.node("Running_" + ob.name, faces)
            s.rig["ropes"].append({"object": "Running_" + ob.name, "yard": ob.name, "mast": mn, "mast_b": mb or "", "ends": ends})

    def fore_and_aft(s, sails, cloth=False):
        """Our own fore-and-aft sails on the corners of the model's: (name, source, mast, does it have four corners). cloth: the sheets
        lie in the sails' own meshes - the corners come from the canvas alone (a rope's faces are narrow), not from a sheet's end."""
        for n, k, mn, quad in sails:
            vs = [v + s.off for v in (s.sail_cloth[k] if cloth else s.sail_parts[k])]
            tack = (stay_corner(vs) if cloth else max((v for v in vs if v.y < min(w.y for w in vs) + .6), key=lambda v: v.z)) if quad else min(vs, key=lambda v: v.y)
            c = [Vector((0, v.y, v.z)) for v in (tack, max(vs, key=lambda v: v.z), max(vs, key=lambda v: v.y * .5 - v.z))]
            s.rig["sails"].append({"name": n, "kind": "Staysail", "mast": mn, "p": sum(map(v3, c), [])})
            print("[sail]", n, *map(v3, c))
        if hasattr(s, "spanker_p"):      # (a mizzen may carry square sails alone)
            s.rig["sails"].append({"name": "Spanker", "kind": "Gaff", "mast": "Mizzen", "furled": "Sail_Mizzen_Spanker", "p": sum(map(v3, s.spanker_p), [])})

    # ------------------------------------------------------------ rudder: the origin on the hinge at its head, local Z up the hinge
    def rudder(s, srcs, irons, head_z):
        vs = [v for p in s.parts if p.src in srcs - irons for v in verts_of(p)]
        zl, zh = min(v.z for v in vs), max(v.z for v in vs)
        h0, h1 = (min((v for v in vs if abs(v.z - z) < .8), key=lambda v: v.y) for z in (zl, zh))
        ax = Vector((0, h1.y - h0.y, h1.z - h0.z)).normalized()
        top = Vector((s.cx, h1.y, h1.z)) + ax * ((head_z - h1.z) / ax.z)
        print("[rudder] hinge leans", round(math.degrees(math.atan2(ax.y, ax.z)), 1), "deg, aft edge", round(max(v.y for v in vs) + s.off.y, 2))
        s.node("Rudder", s.take(lambda p: p.src in srcs), None, Matrix.Translation(top + s.off) @ rot_frame(ax))

    # ------------------------------------------------------------ wheel: our Victory's, with its posts (#229: every wheel is hers)
    def wheel(s, y, old, floor=None):
        """y: where it stands (the helmsmen need 2.34 m over them and a metre of free deck on both sides); old: picks the model's own;
        floor: what it stands on, if not the planks."""
        gone = [p for p in s.parts if not p.done and old(p)]
        for p in gone:
            p.done = True
        ow, dz = s.ours["HelmWheel"], floor or s.deck_z(y, s.cx + 1.0)
        c0 = ow.matrix_world.translation
        shift = Vector((0, y + s.off.y - c0.y, dz + s.off.z - (c0.z - 1.35 / s.grow)))       # (the axle 1.35 m over the deck, as hers)
        small = Matrix.Translation(c0) @ Matrix.Scale(1 / s.grow, 4) @ Matrix.Translation(-c0) if s.grow != 1 else Matrix()
        me = ow.data.copy()
        me.name = "HelmWheel"
        if s.grow != 1:
            me.transform(Matrix.Scale(1 / s.grow, 4))
        s.add("HelmWheel", me, None, Matrix.Translation(shift) @ ow.matrix_world)
        fit, posts = s.ours["DeckFittings"], []
        M0, uvl = fit.matrix_world, fit.data.uv_layers.active.data
        for f in fit.data.polygons:
            q = [M0 @ fit.data.vertices[i].co for i in f.vertices]
            if all(abs(v.x) < .31 and abs(v.y - c0.y) < .8 and c0.z - 1.5 < v.z < c0.z + .3 for v in q):
                posts.append((fit.data.materials[f.material_index], [(small @ v + shift, uvl[l].uv.copy()) for v, l in zip(q, f.loop_indices)]))
        s.rig["helm_wheel"] = {"node": "HelmWheel", "axis": "z", "pos": v3(c0 + shift)}
        print("[wheel] axle", v3(c0 + shift), "deck", round(dz + s.off.z, 2), "faces of the posts", len(posts), "the old wheel's parts", len(gone))
        return posts

    def drop_air(s, z):
        """Blocks and hearts of the old sails' ropes, now in the air."""
        air = [p for p in s.parts if not p.done and p.src in s.SPARS | s.ROPES and p.a.z > z]
        for p in air:
            p.done = True
        print("[air]", len(air), sum(p.n for p in air), [([round(x, 1) for x in p.a], p.n) for p in sorted(air, key=lambda p: -p.n)[:8]])

    # ------------------------------------------------------------ nettings along the rails
    def nettings(s, mat, top_z, near=(1.25, .012), far=(5, .03), metric=False, outboard=True):
        """The source's picture has lost its transparency, so the cords are laid one by one on its own pattern (3 diamonds across and 2
        up in one unit of UV). The sheets' walls only: their floor lies on the rail. Over top_z: the tops' own, they would hang in the
        air when a mast falls. near, far: (cell, the cord's radius). metric: the picture is pulled out of shape - the cell is in metres
        along the ship, and of a wall drawn from both sides only the face that looks outboard counts (outboard=False:
        the sheet is one wall, whichever way its first face looks)."""
        def q(v):
            return tuple(round(x, 2) for x in v)

        def lay(cell, r):
            cords, seen = {}, set()      # cords by their two ends: a cord cut by the sheet's triangles is joined into one
            for p in s.parts:
                if p.src not in s.NETS or p.a.z > top_z:
                    continue
                for f in p.faces:
                    key = frozenset(tuple(round(x, 3) for x in v) for v, _ in f)
                    if key in seen:      # (a sheet's other side)
                        continue
                    seen.add(key)
                    n = (f[1][0] - f[0][0]).cross(f[2][0] - f[0][0])
                    if n.length < 1e-6:
                        continue
                    if abs(n.normalized().z) > .6 or (metric and outboard and n.x * (f[0][0].x - s.cx) <= 0):
                        continue
                    for sg in (1, -1):
                        g = [((v.y + sg * v.z) if metric else (3 * u.x + sg * 2 * u.y)) / cell for v, u in f]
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
            return [f for a, b in done.values() for f in rope(a + s.off, b + s.off, r, mat)]
        s.node("HammockNets", lay(*near))
        s.nets_far = lay(*far)
        print("[nets] triangles", tris(s.made["HammockNets"]), "far", 2 * len(s.nets_far))
        for p in s.parts:
            if p.src in s.NETS:
                p.done = True

    # ------------------------------------------------------------ the hull
    def lining(s, along, across, under):
        """The gun decks are empty inside: through a port one saw the sky in the port opposite. Dark screens ("PortLining" + PortBlack:
        ShipLanterns lights the ports at night by these names): along the middle (y0, y1, z0, z1), before the stern windows
        (half width, y, z0, z1), under the gratings (half width, y0, y1, z)."""
        m = new_mat(s.prefix + "PortBlack", None)
        m.node_tree.nodes["Principled BSDF"].inputs["Base Color"].default_value = m.diffuse_color = (.01, .01, .01, 1)
        faces, cx = [], s.cx

        def screen(*c):
            q = [(Vector(v) + s.off, Vector((0, 0))) for v in c]
            faces.extend([(m, q), (m, q[::-1])])
        for y0, y1, z0, z1 in along:
            screen((cx, y0, z0), (cx, y1, z0), (cx, y1, z1), (cx, y0, z1))
        for h, y, z0, z1 in across:
            screen((cx - h, y, z0), (cx + h, y, z0), (cx + h, y, z1), (cx - h, y, z1))
        for h, y0, y1, z in under:
            screen((cx - h, y0, z), (cx + h, y0, z), (cx + h, y1, z), (cx - h, y1, z))
        s.node("PortLining", faces)

    def hull(s, srcs, first, bottom):
        """first: the material that must come first (ShipHitZonesBuilder knows the hull by a mesh's FIRST material); bottom: materials
        under water, whose edges are cut to 1.8 m (the game measures her sections, 2.9 m apart and 2 m high, by vertices)."""
        s.node("Hull", sorted(s.take(lambda p: p.src in srcs), key=lambda f: f[0].name != s.prefix + first))
        me = s.made["Hull"].data
        assert me.materials[0].name == s.prefix + first
        bm = bmesh.new()
        bm.from_mesh(me)
        side = {i for i, m in enumerate(me.materials) if m.name in {s.prefix + b for b in bottom}}
        n0 = sum(len(f.verts) - 2 for f in bm.faces)
        for _ in range(5):
            long = [e for e in bm.edges if e.calc_length() > 1.8 and any(f.material_index in side for f in e.link_faces)]
            if not long:
                break
            bmesh.ops.subdivide_edges(bm, edges=long, cuts=1)
            bmesh.ops.triangulate(bm, faces=[f for f in bm.faces if len(f.verts) > 3])
        bm.to_mesh(me)
        me.validate()
        bm.free()
        print("[bottom] triangles", n0, "->", tris(s.made["Hull"]))

    # ------------------------------------------------------------ export
    def _export(s, path, objs):
        bpy.ops.object.select_all(action="DESELECT")
        for o in objs:
            o.select_set(True)
        bpy.ops.export_scene.gltf(filepath=path, export_format="GLTF_SEPARATE", export_texture_dir="_tex_tmp", export_yup=True, use_selection=True)
        with open(path, encoding="utf-8") as f:
            j = json.load(f)
        used = set()
        for im in j.get("images", []):
            fn = os.path.basename(im["uri"])
            if os.path.exists(os.path.join(s.tex, fn)):
                im["uri"] = "textures/" + fn
                used.add(fn)
            elif fn in s.ours_uri:      # our own canvas and rope: the pictures stay where they are
                im["uri"] = os.path.relpath(s.ours_uri[fn], os.path.join(SHIPS, s.name)).replace("\\", "/")
            else:
                raise RuntimeError("a picture without a home: " + fn)
        with open(path, "w", encoding="utf-8") as f:
            json.dump(j, f)
        shutil.rmtree(os.path.join(s.out, "_tex_tmp"), ignore_errors=True)
        return used

    def _grow(s):
        """The whole ship about the waterline amidships: meshes and places; a gun's mesh is the game's own, so its node grows instead."""
        k, done = s.grow, set()
        for n, o in s.made.items():
            m = o.matrix_basis.copy()
            m.translation *= k
            if n.startswith("Cannon_"):
                m = m @ Matrix.Scale(k, 4)
            elif o.data and o.data.name not in done:
                done.add(o.data.name)
                o.data.transform(Matrix.Scale(k, 4))
            o.matrix_basis = m
            w = s.world[n].copy()
            w.translation *= k
            s.world[n] = w

        def far(x):
            return round(x * k, 4) if isinstance(x, (int, float)) else [far(v) for v in x] if isinstance(x, (list, tuple)) else {a: far(v) for a, v in x.items()} if isinstance(x, dict) else x
        s.rig = far(s.rig)
        bpy.context.view_layer.update()

    def finish(s):
        if s.grow != 1:
            s._grow()
        left = [p for p in s.parts if not p.done]
        print("[left]", len(left), sorted({p.src for p in left}))
        for o in list(s.src.values()) + list(s.ours.values()):
            bpy.data.objects.remove(o)
        c = s.rig["cannons"][0]
        s.rig["ref"] = {"node": c["node"], "pos": c["breech"]}
        tot = {n: tris(o) for n, o in s.made.items()}
        g = sum(v for n, v in tot.items() if n.startswith("Cannon_"))
        print("[stats] triangles", sum(tot.values()), "guns", g, "without guns", sum(tot.values()) - g, "nodes", len(s.made))
        print("[stats]", sorted(((v, n) for n, v in tot.items() if not n.startswith("Cannon_")), reverse=True)[:30])
        used = s._export(os.path.join(s.out, s.name + ".gltf"), [s.root] + list(s.made.values()))
        with open(os.path.join(s.out, s.name + ".rig.json"), "w") as f:
            json.dump(s.rig, f, indent=1)
        link = bpy.context.scene.collection.objects.link
        lods = []
        for li, ratio in ((1, .45), (2, .18)):      # (first copies: ShipLodRemesh makes them again in Unity)
            for n in ["Hull", "HullDetails", "DeckFittings", "DeckDressing", "Figurehead", "HelmWheel"] + [f"Shrouds_{m}" for m in s.MASTS]:
                if n not in s.made or (n == "DeckDressing" and li == 2):
                    continue
                me = s.made[n].data.copy()
                me.transform(s.world[n])
                ob = bpy.data.objects.new(f"{n}_LOD{li}", me)
                link(ob)
                ob.modifiers.new("d", "DECIMATE").ratio = ratio
                lods.append(ob)
        if "HammockNets" in s.made:      # (none at LOD2: under a pixel)
            lods.append(bpy.data.objects.new("HammockNets_LOD1", build_mesh("HammockNets_LOD1", s.nets_far)))
            link(lods[-1])
        bpy.context.view_layer.update()
        dg = bpy.context.evaluated_depsgraph_get()
        for o, me in [(o, bpy.data.meshes.new_from_object(o.evaluated_get(dg))) for o in lods]:
            me.validate()
            o.modifiers.clear()
            o.data = me
        print("[lod] triangles", [sum(tris(o) for o in lods if o.name.endswith(str(i))) for i in (1, 2)])
        used |= s._export(os.path.join(s.out, s.name + "_LOD.gltf"), lods)
        for fn in os.listdir(s.tex):          # (pictures nothing uses: the model's own deck and guns)
            if fn not in used:
                os.remove(os.path.join(s.tex, fn))
