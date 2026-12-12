"""Bow views (2026-12-12, user: "the bow should be sharper"):
blender -b <ship.blend> -P render_bow.py -- <out_dir> <prefix>
top       - plan view from straight above, orthographic, whole hull (62 m frame)
top_bow   - plan view of the fore body, orthographic (22 m frame)
game3q    - the game camera's height and distance, from the port bow
bow3q_low - low port bow quarter (as render_compare.py)
bow_front - nearly head-on, a little to port and above
head_close - the head (knee, rails, figure, catheads) close up from the port bow
The Blender origin is the waterline amidships: a water block with its top at z = 0."""
import bpy, sys, os, math
from mathutils import Vector
argv = sys.argv[sys.argv.index("--") + 1:]
out, pre = argv[0], argv[1] if len(argv) > 1 else ""
os.makedirs(out, exist_ok=True)
sc = bpy.context.scene
for ob in list(bpy.data.objects):
    if ob.type in ("CAMERA", "LIGHT"): bpy.data.objects.remove(ob)
for m in bpy.data.materials: m.use_backface_culling = True
for eng in ("BLENDER_EEVEE", "BLENDER_EEVEE_NEXT"):
    try: sc.render.engine = eng; break
    except Exception: pass
try: sc.eevee.taa_render_samples = 32
except Exception: pass
w = bpy.data.worlds.new("W"); sc.world = w; w.use_nodes = True
w.node_tree.nodes["Background"].inputs["Color"].default_value = (0.75, 0.78, 0.82, 1)
w.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.9
sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN")); sun.data.energy = 4.0
sun.rotation_euler = (math.radians(40), 0, math.radians(60)); sc.collection.objects.link(sun)
bpy.ops.mesh.primitive_cube_add(size=1, location=(0, 0, -15))
wp = bpy.context.active_object; wp.name = "Water"; wp.scale = (600, 600, 30)
wm = bpy.data.materials.new("WaterRef"); wm.use_nodes = True
bs = wm.node_tree.nodes.get("Principled BSDF")
bs.inputs["Base Color"].default_value = (0.08, 0.13, 0.17, 1); bs.inputs["Roughness"].default_value = 0.35
wp.data.materials.append(wm)
cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam")); sc.collection.objects.link(cam); sc.camera = cam
cam.data.clip_end = 3000
hull = bpy.data.objects["Hull"]
bb = [hull.matrix_world @ Vector(c) for c in hull.bound_box]
yf, ys = min(v.y for v in bb), max(v.y for v in bb)
yc = (yf + ys) / 2
views = {"top": ((0, yc - 4, 300), (0, yc - 4, 0), "O", 62.0, (1000, 1600)),
         "top_bow": ((0, yf + 9, 300), (0, yf + 9, 0), "O", 22.0, (1200, 1200)),
         "game3q": ((30, yf - 40, 24), (0, yf + 10, 6), "P", 35, (1400, 900)),
         "bow3q_low": ((42, yf - 30, 14), (0, yc - 4, 4), "P", 45, (1400, 900)),
         "bow_front": ((9, yf - 34, 9), (0, yf + 6, 4), "P", 50, (1200, 1000)),
         "head_close": ((13, yf - 6, 8), (0, yf + 5, 4.5), "P", 40, (1200, 900))}
for n, (loc, tgt, kind, lens, res) in views.items():
    sc.render.resolution_x, sc.render.resolution_y = res
    cam.location = loc
    if kind == "O": cam.data.type = "ORTHO"; cam.data.ortho_scale = lens
    else: cam.data.type = "PERSP"; cam.data.lens = lens
    q = (Vector(tgt) - Vector(loc)).to_track_quat("-Z", "Y")
    cam.rotation_euler = q.to_euler()
    if n.startswith("top"): cam.rotation_euler = (0, 0, math.radians(180))   # bow up in the frame
    sc.render.filepath = os.path.join(out, pre + n + ".png"); bpy.ops.render.render(write_still=True)
print(f"[bow] hull y {yf:.2f}..{ys:.2f}")
