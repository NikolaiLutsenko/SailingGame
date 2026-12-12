"""3/4 stern views at the game's chase-camera angle (behind, above): blender -b <blend> -P this -- <out_dir> <prefix>"""
import bpy, sys, os, math
from mathutils import Vector
argv = sys.argv[sys.argv.index("--") + 1:]
out, pre = argv[0], argv[1]
os.makedirs(out, exist_ok=True)
sc = bpy.context.scene
for ob in list(bpy.data.objects):
    if ob.type in ("CAMERA", "LIGHT"): bpy.data.objects.remove(ob)
for m in bpy.data.materials: m.use_backface_culling = True
for eng in ("BLENDER_EEVEE", "BLENDER_EEVEE_NEXT"):
    try: sc.render.engine = eng; break
    except Exception: pass
sc.render.resolution_x, sc.render.resolution_y = 1600, 1000
try: sc.eevee.taa_render_samples = 48
except Exception: pass
w = bpy.data.worlds.new("W"); sc.world = w; w.use_nodes = True
w.node_tree.nodes["Background"].inputs["Color"].default_value = (0.55, 0.68, 0.85, 1)
w.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.9
sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN")); sun.data.energy = 4.0
sun.rotation_euler = (math.radians(55), 0, math.radians(150)); sc.collection.objects.link(sun)
cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam")); sc.collection.objects.link(cam); sc.camera = cam
cam.data.clip_end = 2000
hull = bpy.data.objects["Hull"]
bb = [hull.matrix_world @ Vector(c) for c in hull.bound_box]
ys = max(v.y for v in bb)
views = {"game_3q_stern": ((-30, ys + 42, 24), (0, ys - 10, 6), 35),
         "game_3q_stern_near": ((-17, ys + 22, 14), (0, ys - 3, 7), 35)}
for n, (loc, tgt, lens) in views.items():
    cam.location = loc; cam.data.lens = lens
    cam.rotation_euler = (Vector(tgt) - Vector(loc)).to_track_quat("-Z", "Y").to_euler()
    sc.render.filepath = os.path.join(out, pre + n + ".png"); bpy.ops.render.render(write_still=True)
