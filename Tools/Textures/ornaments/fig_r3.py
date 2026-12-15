# Round 3 figurehead: fig_paint_s66 TRELLIS seed 1234, heraldry A baked INTO the colour texture with a hand-set mask.
# blender -b <r2 blend> -P fig_r3.py -- <proto_dir> <mode: preview|final> <x0> <x1> <z0> <z1> <ztop_field>
import bpy, sys, os, math, json
import numpy as np
from mathutils import Vector, Matrix
argv = sys.argv[sys.argv.index("--") + 1:]
P, MODE = argv[0], argv[1]
X0, X1, Z0, Z1, ZTOP = map(float, argv[2:7])
sys.path.insert(0, os.path.dirname(__file__))
exec(open(os.path.join(os.path.dirname(__file__), "lib_r3.py"), encoding="utf-8").read())
OUT = os.path.join(P, "round3"); os.makedirs(OUT, exist_ok=True)
for o in ("Proto_Figurehead", "Proto_Figurehead_LOD1"):
    if o in bpy.data.objects: bpy.data.objects.remove(bpy.data.objects[o])
ob, imgs = import_bake(os.path.join(MM, "fig66_t1234.glb"), "Fig66_t1234", height=3.1)
FIG_M = Matrix.Translation((0, -33.55, 7.55)) @ Matrix.Rotation(math.radians(-17), 4, "X")
ob.matrix_world = FIG_M; bpy.data.objects[ob.name + "_LOD1"].matrix_world = FIG_M
me = ob.data
# shield face depth: mode of the front depth in the centre column (as round 2), then hand-set box
from mathutils.bvhtree import BVHTree
bvh = BVHTree.FromPolygons([v.co for v in me.vertices], [p.vertices for p in me.polygons])
ys = [h[0].y for z in np.linspace(1.3, 2.0, 30) for x in np.linspace(-0.08, 0.08, 5) if (h := bvh.ray_cast(Vector((x, -5, z)), Vector((0, 1, 0))))[0]]
hist, e = np.histogram(ys, 40); Y0 = float(e[np.argmax(hist)] + (e[1] - e[0]) / 2)
log("shield plane y", round(Y0, 3))
# the TRELLIS boss in the middle of the shield (a lump over the arms): pressed back into the shield face
nflat = 0; FLAT = set()
for v in me.vertices:
    if abs(v.co.x) < 0.13 and 1.10 < v.co.z < 1.62 and v.co.y < Y0 - 0.03: v.co.y = Y0 - 0.005; nflat += 1; FLAT.add(v.index)
me.update(); log("boss vertices flattened", nflat)
uvd = me.uv_layers.new(name="Decal")
for poly in me.polygons:
    for li in poly.loop_indices:
        co = me.vertices[me.loops[li].vertex_index].co
        uvd.data[li].uv = ((co.x - X0) / (X1 - X0), (co.z - Z0) / (Z1 - Z0))
me.uv_layers.active_index = 0
vn = np.zeros((len(me.vertices), 3))
for p in me.polygons:
    for vi in p.vertices: vn[vi] += p.normal
vm = np.zeros(len(me.vertices), np.float32)
FX0, FX1 = X0 - 0.06, X1 + 0.06
for i, v in enumerate(me.vertices):
    n = vn[i] / max(1e-9, np.linalg.norm(vn[i]))
    if (Y0 - 0.045 < v.co.y < Y0 + 0.10 and n[1] < -0.2 and FX0 < v.co.x < FX1 and 0.45 < v.co.z < ZTOP) or i in FLAT: vm[i] = 1
at = me.attributes.new("decal_mask", "FLOAT", "POINT"); at.data.foreach_set("value", vm)
IMG_A = bpy.data.images.load(os.path.join(R2, "heraldry_A_enamel.png"))
fac, field, mixc = decal_nodes(me.materials[0].node_tree, imgs["basecolor"][1], IMG_A)
setup_eevee()
if MODE == "preview":
    # mask check: arms / field shown in magenta / cyan
    ln = me.materials[0].node_tree; lb = next(n for n in ln.nodes if n.type == "BSDF_PRINCIPLED")
    field.inputs[7].default_value = (0, 1, 1, 1)
    shot(OUT, "figmask_front", (0, -44.0, 9.0), (0, -34.0, 9.2), 45, AHEAD)
    shot(OUT, "figmask_face", (-1.6, -37.6, 9.9), (0, -34.6, 9.6), 50, AHEAD)
else:
    # bake the composited colour into the colour texture (self-bake, EMIT), fill gutters, drop the decal nodes
    ln = me.materials[0].node_tree; lb = next(n for n in ln.nodes if n.type == "BSDF_PRINCIPLED")
    cycles()
    img = bpy.data.images.new("Fig66_t1234_basecolor_arms", 2048, 2048, alpha=False)
    tn = ln.nodes.new("ShaderNodeTexImage"); tn.image = img
    em = ln.nodes.new("ShaderNodeEmission"); out = next(n for n in ln.nodes if n.type == "OUTPUT_MATERIAL")
    keep = out.inputs[0].links[0].from_socket
    ln.links.new(mixc.outputs[2], em.inputs["Color"]); ln.links.new(em.outputs[0], out.inputs[0])
    ln.nodes.active = tn
    for o in bpy.context.selected_objects: o.select_set(False)
    ob.select_set(True); bpy.context.view_layer.objects.active = ob
    bk = bpy.context.scene.render.bake; bk.use_selected_to_active = False; bk.margin = 0
    bpy.ops.object.bake(type="EMIT")
    ln.links.new(keep, out.inputs[0]); ln.nodes.remove(em)
    a = img_np(img); valid = a[..., :3].sum(-1) > 1e-4
    a[..., :3] = pushpull(a[..., :3], valid); a[..., 3] = 1; img_set(img, a)
    img.filepath_raw = os.path.join(MM, "Fig66_t1234_basecolor_arms.png"); img.file_format = "PNG"; img.save()
    ln.links.new(tn.outputs[0], lb.inputs["Base Color"])
    me.uv_layers.remove(me.uv_layers["Decal"]); me.attributes.remove(me.attributes["decal_mask"])
    setup_eevee()
    shot(OUT, "bow_figurehead_close", (-4.5, -40.5, 9.6), (0, -34.2, 9.2), 40, AHEAD)
    shot(OUT, "bow_figurehead_front", (0, -44.0, 9.0), (0, -34.0, 9.2), 45, AHEAD)
    shot(OUT, "bow_figurehead_face", (-1.6, -37.6, 9.9), (0, -34.6, 9.6), 50, AHEAD)
    shot(OUT, "bow_game_view", (14, -78, 16), (0, -20, 8), 35, AHEAD)
    st = json.load(open(os.path.join(R2, "stats_r3.json"))); st["Fig66_t1234_final"] = STATS["Fig66_t1234"]
    st["Fig66_t1234_final"]["arms_box"] = [X0, X1, Z0, Z1, ZTOP]
    json.dump(st, open(os.path.join(OUT, "stats_fig.json"), "w"), indent=1)
    bpy.data.objects.remove(bpy.data.objects["Fig66_t1234_LOD1"])
    for o in [o for o in bpy.data.objects if o.name.startswith(("Fig66_t42", "Fig66_t7"))]: bpy.data.objects.remove(o)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT, "fig_r3.blend"), relative_remap=True, copy=True)
log("done")
