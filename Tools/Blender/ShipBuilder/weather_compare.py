"""Ajax before/after: cut hidden triangles (B) and add shade and grime (A).

blender -b --factory-startup -P weather_compare.py -- <ship.gltf> <out dir>
Prototype only: reads the model, writes renders, a report and the baked picture to <out dir>, touches nothing else.

A = ambient occlusion baked into one 4096 picture on a second UV map "AO" (hull, details, deck items),
    times grime by height above the waterline and broad patches, computed in the material.
B = collapse triangles inside a few materials (under water, small gilt carving, rope coils, port lids);
    their borders with other materials stay as they were.
"""
import bpy, bmesh, sys, os, math, time
import numpy as np
from mathutils import Vector

A = sys.argv[sys.argv.index("--") + 1:]
SRC, OUT = A[0], A[1]
os.makedirs(OUT, exist_ok=True)
W, H = 1600, 1100
VIEWS = (("side", (1, 0, .05), (0, -4, 26), 118), ("bow", (.9, -1, .3), (0, -27, 10), 44), ("stern", (.9, 1, .3), (0, 22, 8), 40),
         ("deck", (.7, -.8, .9), (0, 12, 9), 24), ("wheel", (.8, -1, .55), None, 12), ("whole", (.9, 1, .35), (0, -4, 26), 122))
# B2: whole parts. Flat planking: merge coplanar faces (shape unchanged); dense parts: collapse inside one material
PLANAR = {"Hull": 1.0, "HullDetails": 1.0, "DeckProps": 1.0, "DeckDressing": 1.0, "DeckFittings": 1.0}                  # object -> max angle between merged faces, degrees
WHOLE = {"HullDetails": .6, "DeckProps": .85, "DeckDressing": .85, "DeckFittings": .75}   # object -> share of triangles kept
SMALL_SIZE, SMALL_MIN_VERTS = 0.0, 10     # off: collapsing small loose pieces crushes buckets and casks     # loose pieces under 0.6 m with 10+ vertices
WELD = 0.0005                          # m
GUN_KEEP = 0.5                          # shared gun mesh (1,608 tris): share of triangles kept
CUTS = {"BottomWood": .15, "Gilt": .35, "Rope": .3, "PortLidRed": .4}     # material -> share of its triangles kept
KEEP_EDGES = {"BottomWood", "PortLidRed"}       # closed shells: their open edges are seams, never collapse them
CUT_OBJECTS = ("Hull", "HullDetails", "DeckDressing")
WEATHER_OBJECTS = ("Hull", "HullDetails", "DeckFittings", "DeckProps", "DeckDressing", "HelmWheel")
ATLAS_OBJECTS = ("Hull",)        # big flat planking: AO into a picture; the dense rest: AO into vertex colours
AO_SIZE, AO_SAMPLES, AO_DISTANCE = 4096, 64, 1.0
# grime by height above the waterline (world z, m) -> colour multiplier
Z_LO, Z_HI = -1.5, 3.0
RAMP = ((-1.5, (.42, .46, .38)), (-.1, (.55, .58, .48)), (.05, (.50, .46, .38)), (.8, (.82, .80, .74)), (2.0, (.95, .94, .92)), (3.0, (1, 1, 1)))
log = open(os.path.join(OUT, "report.txt"), "w", encoding="utf8")


def say(*a):
    s = " ".join(str(x) for x in a)
    print(s)
    log.write(s + "\n")
    log.flush()


def tris_by_material(objs):
    res = {}
    for o in objs:
        o.data.calc_loop_triangles()
        for t in o.data.loop_triangles:
            m = o.material_slots[t.material_index].name if o.material_slots else "-"
            res[(o.name, m)] = res.get((o.name, m), 0) + 1
    return res


def socket(node, name, kind, out=False):
    return next(s for s in (node.outputs if out else node.inputs) if s.name == name and s.type == kind)


# ---------- scene ----------
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=SRC)
sc = bpy.context.scene
for o in [o for o in sc.objects if o.type == "MESH" and "_LOD" in o.name]:
    bpy.data.objects.remove(o)
meshes = [o for o in sc.objects if o.type == "MESH"]
targets = [bpy.data.objects[n] for n in WEATHER_OBJECTS if n in bpy.data.objects]
before = tris_by_material(meshes)
say("[src]", SRC, "| objects", len(meshes), "| tris", sum(before.values()))

# every mesh: mask (1 = weathered part) and a second UV map for the baked shade
seen = set()
for o in meshes:
    if o.data.name in seen:         # many objects share one mesh (guns, barrels)
        continue
    seen.add(o.data.name)
    on = o in targets
    ca = o.data.color_attributes.new("WMask", "BYTE_COLOR", "CORNER")
    ca.data.foreach_set("color", np.full(len(ca.data) * 4, 1.0 if on else 0.0, np.float32))
    vao = o.data.color_attributes.new("VAO", "BYTE_COLOR", "CORNER")
    vao.data.foreach_set("color", np.ones(len(vao.data) * 4, np.float32))
    render_uv = o.data.uv_layers.active_index
    uv = o.data.uv_layers.new(name="AO")
    if o.name not in ATLAS_OBJECTS:
        uv.data.foreach_set("uv", np.full(len(uv.data) * 2, 0.004, np.float32))     # the white corner
    o.data.uv_layers.active_index = render_uv
ao_img = bpy.data.images.new("WeatherAO", AO_SIZE, AO_SIZE, alpha=False, float_buffer=False)
ao_img.generated_color = (1, 1, 1, 1)
ao_img.colorspace_settings.name = "Non-Color"

SWITCHES, AO_NODES, done = [], [], set()
for o in meshes:
    for s in o.material_slots:
        m = s.material
        if not m or m.name in done or not m.use_nodes:
            continue
        done.add(m.name)
        nt = m.node_tree
        bsdf = next((n for n in nt.nodes if n.type == "BSDF_PRINCIPLED"), None)
        if not bsdf:
            continue
        inp = bsdf.inputs["Base Color"]
        mask = nt.nodes.new("ShaderNodeVertexColor")
        mask.layer_name = "WMask"
        uvn = nt.nodes.new("ShaderNodeUVMap")
        uvn.uv_map = "AO"
        ao = nt.nodes.new("ShaderNodeTexImage")
        ao.image, ao.interpolation = ao_img, "Linear"
        nt.links.new(uvn.outputs["UV"], ao.inputs["Vector"])
        AO_NODES.append((nt, ao))
        geo = nt.nodes.new("ShaderNodeNewGeometry")
        xyz = nt.nodes.new("ShaderNodeSeparateXYZ")
        nt.links.new(geo.outputs["Position"], xyz.inputs[0])
        mr = nt.nodes.new("ShaderNodeMapRange")
        mr.inputs["From Min"].default_value, mr.inputs["From Max"].default_value = Z_LO, Z_HI
        nt.links.new(xyz.outputs["Z"], mr.inputs["Value"])
        ramp = nt.nodes.new("ShaderNodeValToRGB")
        els = ramp.color_ramp.elements
        for i, (z, c) in enumerate(RAMP):
            e = els[i] if i < len(els) else els.new(0)
            e.position, e.color = (z - Z_LO) / (Z_HI - Z_LO), (*c, 1)
        nt.links.new(mr.outputs["Result"], ramp.inputs["Fac"])

        def noise(scale, lo, hi):
            nz = nt.nodes.new("ShaderNodeTexNoise")
            nz.inputs["Scale"].default_value, nz.inputs["Detail"].default_value = scale, 3.0
            nt.links.new(geo.outputs["Position"], nz.inputs["Vector"])
            r = nt.nodes.new("ShaderNodeMapRange")
            r.inputs["From Min"].default_value, r.inputs["From Max"].default_value = .3, .7
            r.inputs["To Min"].default_value, r.inputs["To Max"].default_value = lo, hi
            nt.links.new(nz.outputs["Fac"], r.inputs["Value"])
            return r.outputs["Result"]

        def mix(x, y, blend="MULTIPLY", fac=None):
            m_ = nt.nodes.new("ShaderNodeMix")
            m_.data_type, m_.blend_type = "RGBA", blend
            m_.inputs["Factor"].default_value = 1.0
            if fac is not None:
                nt.links.new(fac, m_.inputs["Factor"])
            if isinstance(x, tuple):
                socket(m_, "A", "RGBA").default_value = x
            else:
                nt.links.new(x, socket(m_, "A", "RGBA"))
            nt.links.new(y, socket(m_, "B", "RGBA"))
            return m_, socket(m_, "Result", "RGBA", True)

        vcol = nt.nodes.new("ShaderNodeVertexColor")
        vcol.layer_name = "VAO"
        _, raw = mix(ao.outputs["Color"], vcol.outputs["Color"])
        _, raw = mix(raw, ramp.outputs["Color"])
        _, raw = mix(raw, noise(.18, .62, 1.18))
        _, raw = mix(raw, noise(2.5, .9, 1.06))
        _, weather = mix((1, 1, 1, 1), raw, "MIX", mask.outputs["Color"])     # only on the masked parts
        sw, out = mix(None if inp.links else tuple(inp.default_value), weather) if not inp.links else (None, None)
        if inp.links:
            sw = nt.nodes.new("ShaderNodeMix")
            sw.data_type, sw.blend_type = "RGBA", "MULTIPLY"
            nt.links.new(inp.links[0].from_socket, socket(sw, "A", "RGBA"))
            nt.links.new(weather, socket(sw, "B", "RGBA"))
            out = socket(sw, "Result", "RGBA", True)
        sw.inputs["Factor"].default_value = 0.0
        SWITCHES.append(sw)
        nt.links.new(out, inp)

# lights: sun + soft sky, the same for before and after
sc.world = bpy.data.worlds.new("w")
sc.world.use_nodes = True
bg = sc.world.node_tree.nodes["Background"]
bg.inputs[0].default_value, bg.inputs[1].default_value = (.55, .65, .78, 1), 1.0
sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
sun.data.energy, sun.data.angle = 3.2, math.radians(2)
sun.rotation_euler = (math.radians(50), math.radians(10), math.radians(-35))
sc.collection.objects.link(sun)
sc.view_settings.view_transform = "AgX"
sc.render.resolution_x, sc.render.resolution_y = W, H
try:
    sc.eevee.taa_render_samples = 32
except Exception:
    pass
for a in dir(sc.render):
    if a.startswith("use_stamp_"):
        setattr(sc.render, a, False)
sc.render.use_stamp, sc.render.use_stamp_note, sc.render.stamp_font_size = True, True, 34
cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
sc.collection.objects.link(cam)
sc.camera = cam
cam.data.type, cam.data.clip_end = "ORTHO", 900


def render(k, label):
    sc.render.engine = "BLENDER_EEVEE"
    sc.render.stamp_note_text = label
    wheel = bpy.data.objects.get("HelmWheel")
    for n, d, t, s in VIEWS:
        t = Vector(t) if t else wheel.matrix_world.translation + Vector((0, 0, .5))
        d = Vector(d).normalized()
        cam.location = t + d * 300
        cam.rotation_euler = (-d).to_track_quat("-Z", "Y").to_euler()
        cam.data.ortho_scale = s
        sc.render.filepath = os.path.join(OUT, f"_{n}_{k}.png")
        bpy.ops.render.render(write_still=True)


t0 = time.time()
render(0, f"BEFORE  {sum(before.values()):,} tris")
say(f"[render] before {time.time() - t0:.0f} s")

# ---------- B: fewer triangles where they are not seen ----------
for name in CUT_OBJECTS:
    o = bpy.data.objects.get(name)
    if not o:
        continue
    idx = {i: s.name for i, s in enumerate(o.material_slots)}
    for mat, ratio in CUTS.items():
        mi = [i for i, n in idx.items() if n == mat]
        if not mi:
            continue
        bm = bmesh.new()
        bm.from_mesh(o.data)
        inside = []
        for v in bm.verts:
            if mat in KEEP_EDGES and v.is_boundary:
                continue
            if v.link_faces and all(f.material_index in mi for e in v.link_edges for f in e.link_faces):
                inside.append(v.index)
        bm.free()
        if not inside:
            say(f"[cut] {name}/{mat}: nothing to cut")
            continue
        vg = o.vertex_groups.new(name="cut_" + mat)
        vg.add(inside, 1.0, "REPLACE")
        o.data.calc_loop_triangles()
        all_t = len(o.data.loop_triangles)
        part_t = sum(1 for tr in o.data.loop_triangles if tr.material_index in mi)
        mod = o.modifiers.new("cut_" + mat, "DECIMATE")
        # the modifier's ratio is for the whole object; only the grouped vertices may collapse
        mod.decimate_type, mod.vertex_group, mod.vertex_group_factor = "COLLAPSE", vg.name, 1.0
        mod.ratio = 1.0 - part_t * (1.0 - ratio) / all_t
        bpy.ops.object.select_all(action="DESELECT")
        o.select_set(True)
        bpy.context.view_layer.objects.active = o
        bpy.ops.object.modifier_apply(modifier=mod.name)
        say(f"[cut] {name}/{mat}: keep {ratio:.0%}, {len(inside):,} inner verts")

for name, ang in PLANAR.items():
    o = bpy.data.objects[name]
    n0 = len(o.data.polygons)
    mod = o.modifiers.new("planar", "DECIMATE")
    mod.decimate_type, mod.angle_limit = "DISSOLVE", math.radians(ang)
    mod.delimit = {"MATERIAL", "SEAM", "SHARP", "UV"}
    bpy.context.view_layer.objects.active = o
    bpy.ops.object.modifier_apply(modifier=mod.name)
    tri = o.modifiers.new("tri", "TRIANGULATE")
    bpy.ops.object.modifier_apply(modifier=tri.name)
    say(f"[planar] {name}: {ang} deg, faces {n0:,} -> {len(o.data.polygons):,}")
for name, ratio in WHOLE.items():
    o = bpy.data.objects[name]
    # the glTF import splits every UV seam: weld it back so the cut can work across seams (UVs stay per corner)
    bm = bmesh.new()
    bm.from_mesh(o.data)
    nv = len(bm.verts)
    bmesh.ops.remove_doubles(bm, verts=bm.verts, dist=WELD)
    say(f"[weld] {name}: verts {nv:,} -> {len(bm.verts):,}")
    bm.to_mesh(o.data)
    bm.free()
    for pg in o.data.polygons:
        pg.use_smooth = False           # keep the flat look of the source
    bm = bmesh.new()
    bm.from_mesh(o.data)
    inside = {v.index for v in bm.verts if v.link_faces and not v.is_boundary
              and len({f.material_index for f in v.link_faces}) == 1}
    # small loose pieces (bolts, rings, blocks, cleats) may lose sides too, their open edges included
    seen, small = set(), 0
    for v0 in bm.verts:
        if v0.index in seen:
            continue
        part, stack = [], [v0]
        seen.add(v0.index)
        while stack:
            v = stack.pop()
            part.append(v)
            for e in v.link_edges:
                w = e.other_vert(v)
                if w.index not in seen:
                    seen.add(w.index)
                    stack.append(w)
        if len(part) < SMALL_MIN_VERTS:
            continue
        lo = [min(v.co[i] for v in part) for i in range(3)]
        hi = [max(v.co[i] for v in part) for i in range(3)]
        if max(h - l for h, l in zip(hi, lo)) < SMALL_SIZE:
            inside.update(v.index for v in part)
            small += 1
    inside = list(inside)
    bm.free()
    o.data.calc_loop_triangles()
    n0 = len(o.data.loop_triangles)
    vg = o.vertex_groups.new(name="whole_cut")
    vg.add(inside, 1.0, "REPLACE")
    mod = o.modifiers.new("whole", "DECIMATE")
    mod.decimate_type, mod.ratio, mod.vertex_group, mod.vertex_group_factor = "COLLAPSE", ratio, vg.name, 1.0
    bpy.context.view_layer.objects.active = o
    bpy.ops.object.modifier_apply(modifier=mod.name)
    o.data.calc_loop_triangles()
    say(f"[whole] {name}: aim {ratio:.0%}, {small:,} small pieces, {n0:,} -> {len(o.data.loop_triangles):,} tris")

done_guns = set()
for o in meshes:
    if not o.name.startswith("Cannon") or o.data.name in done_guns or len(o.data.polygons) < 600:
        continue
    done_guns.add(o.data.name)
    o.data.calc_loop_triangles()
    n0 = len(o.data.loop_triangles)
    mod = o.modifiers.new("gun", "DECIMATE")
    mod.decimate_type, mod.ratio = "COLLAPSE", GUN_KEEP
    me = bpy.data.meshes.new_from_object(o.evaluated_get(bpy.context.evaluated_depsgraph_get()))
    o.modifiers.remove(mod)
    old = o.data
    for g in meshes:
        if g.data == old:
            g.data = me
    done_guns.add(me.name)
    me.calc_loop_triangles()
    say(f"[guns] {old.name}: {n0:,} -> {len(me.loop_triangles):,} tris, {sum(g.data == me for g in meshes)} guns")

# ---------- A: ambient occlusion: hull planking into a picture, everything else into vertex colours ----------
atlas = [o for o in targets if o.name in ATLAS_OBJECTS]
t0 = time.time()
bpy.ops.object.select_all(action="DESELECT")
for o in atlas:
    o.data.uv_layers.active = o.data.uv_layers["AO"]
    o.select_set(True)
bpy.context.view_layer.objects.active = atlas[0]
bpy.ops.object.mode_set(mode="EDIT")
bpy.ops.mesh.select_all(action="SELECT")
bpy.ops.uv.smart_project(angle_limit=math.radians(50), island_margin=0.0008, area_weight=0.0, scale_to_bounds=False)
bpy.ops.object.mode_set(mode="OBJECT")
for o in atlas:                      # keep the corner 0..0.01 free: other parts read white there
    uv = o.data.uv_layers["AO"]
    c = np.empty(len(uv.data) * 2, np.float32)
    uv.data.foreach_get("uv", c)
    uv.data.foreach_set("uv", (0.012 + c * 0.985).astype(np.float32))
    o.data.uv_layers.active_index = 0
say(f"[unwrap] {[o.name for o in atlas]} into one {AO_SIZE} picture, {time.time() - t0:.0f} s")

prefs = bpy.context.preferences.addons["cycles"].preferences
prefs.compute_device_type = "OPTIX"
prefs.get_devices()
for d in prefs.devices:
    d.use = d.type == "OPTIX"
sc.render.engine = "CYCLES"
sc.cycles.device, sc.cycles.samples = "GPU", AO_SAMPLES
sc.world.light_settings.distance = AO_DISTANCE
for nt, node in AO_NODES:
    nt.nodes.active = node


def bake_one(o, target):
    bpy.ops.object.select_all(action="DESELECT")
    o.select_set(True)
    bpy.context.view_layer.objects.active = o
    sc.render.bake.target = target
    if target == "IMAGE_TEXTURES":
        o.data.uv_layers.active = o.data.uv_layers["AO"]
    else:
        o.data.color_attributes.active_color = o.data.color_attributes["VAO"]
    bpy.ops.object.bake(type="AO", margin=8, use_clear=False)
    o.data.uv_layers.active_index = 0


ao_img.pixels.foreach_set(np.ones(AO_SIZE * AO_SIZE * 4, np.float32))
for o in targets:
    t0 = time.time()
    bake_one(o, "IMAGE_TEXTURES" if o in atlas else "VERTEX_COLORS")
    say(f"[ao] {o.name}: {'picture' if o in atlas else 'vertex colours'}, {time.time() - t0:.0f} s")
    if o not in atlas:
        ca = o.data.color_attributes["VAO"]
        c = np.empty(len(ca.data) * 4, np.float32)
        ca.data.foreach_get("color", c)
        c = c.reshape(-1, 4)
        c[:, :3] = 0.3 + 0.7 * c[:, :3] ** 1.6
        ca.data.foreach_set("color", c.ravel())
px = np.empty(AO_SIZE * AO_SIZE * 4, np.float32)
ao_img.pixels.foreach_get(px)
px = px.reshape(-1, 4)
px[:, :3] = 0.3 + 0.7 * px[:, :3] ** 1.6           # deeper corners, never fully black
px = px.reshape(AO_SIZE, AO_SIZE, 4)
px[:40, :40] = 1.0                                   # the white corner
ao_img.pixels.foreach_set(px.ravel())
ao_img.filepath_raw, ao_img.file_format = os.path.join(OUT, "WeatherAO.png"), "PNG"
ao_img.save()
say(f"[ao] picture mean {px[..., 0].mean():.2f}")

after = tris_by_material(meshes)
for sw in SWITCHES:
    sw.inputs["Factor"].default_value = 1.0
t0 = time.time()
render(1, f"AFTER  {sum(after.values()):,} tris")
say(f"[render] after {time.time() - t0:.0f} s")
say(f"[tris] {sum(before.values()):,} -> {sum(after.values()):,}")
for key in sorted(before, key=lambda k: -before[k]):
    if before[key] != after.get(key, 0):
        say(f"   {key[0]}/{key[1]}: {before[key]:,} -> {after.get(key, 0):,}")

for n, *_ in VIEWS:
    px = []
    for k in (1, 0):                    # pictures start at the bottom row: after below, before on top
        f = os.path.join(OUT, f"_{n}_{k}.png")
        im = bpy.data.images.load(f)
        a = np.empty(W * H * 4, np.float32)
        im.pixels.foreach_get(a)
        px.append(a.reshape(H, W, 4))
        bpy.data.images.remove(im)
        os.remove(f)
    im = bpy.data.images.new(n, W, H * 2 + 6)
    im.pixels.foreach_set(np.concatenate([px[0], np.ones((6, W, 4), np.float32), px[1]]).ravel())
    im.filepath_raw, im.file_format = os.path.join(OUT, f"compare_{n}.png"), "PNG"
    im.save()
    say("[compare]", im.filepath_raw)
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT, "ajax_after.blend"))
log.close()
