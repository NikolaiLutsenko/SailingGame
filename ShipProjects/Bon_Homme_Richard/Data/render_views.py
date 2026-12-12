"""Extra close-up renders of the built .blend (stern straight on, bow straight on, helm, head, waist).
blender -b <ship.blend> -P render_views.py -- <out_dir>"""
import bpy, sys, os, math
from mathutils import Vector
out = sys.argv[sys.argv.index("--") + 1]; os.makedirs(out, exist_ok=True)
sc = bpy.context.scene
for ob in list(bpy.data.objects):
    if ob.type in ("CAMERA", "LIGHT"): bpy.data.objects.remove(ob)
for m in bpy.data.materials: m.use_backface_culling = True
sc.render.engine = "BLENDER_EEVEE"; sc.render.resolution_x, sc.render.resolution_y = 1280, 720
w = bpy.data.worlds.new("W"); sc.world = w; w.use_nodes = True
w.node_tree.nodes["Background"].inputs["Color"].default_value = (0.55, 0.68, 0.85, 1)
w.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.8
sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN")); sun.data.energy = 4.0
sun.rotation_euler = (math.radians(50), 0, math.radians(35)); sc.collection.objects.link(sun)
cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam")); sc.collection.objects.link(cam); sc.camera = cam
cam.data.lens = 35
helm = bpy.data.objects.get("HelmWheel")
hp = helm.matrix_world.translation if helm else Vector((0, 20, 7))
ys = max(v[1] for o in bpy.data.objects if o.name == "Hull" for v in o.bound_box)
yf = min(v[1] for o in bpy.data.objects if o.name == "Hull" for v in o.bound_box)
views = {"s1_stern": ((0, ys + 22, 7), (0, ys, 6.5), 35), "s2_bow": ((0, yf - 26, 6), (0, yf, 5), 35),
         "s3_helm": ((3.5, hp.y + 4, hp.z + 1.5), hp, 35), "s4_head": ((-9, yf + 2, 6.5), (0, yf + 1, 5.5), 35),
         "s5_stern_3q": ((-14, ys + 14, 9), (0, ys - 2, 6.5), 35), "s6_qd": ((6, ys + 6, 14), (0, ys - 14, 6), 30),
         "s7_fc": ((-6, yf + 2, 13), (0, yf + 14, 6), 30), "s8_side": ((-60, 0, 6), (0, 0, 6), 35)}
for n, (loc, tgt, lens) in views.items():
    cam.location = loc; cam.data.lens = lens
    cam.rotation_euler = (Vector(tgt) - Vector(loc)).to_track_quat("-Z", "Y").to_euler()
    sc.render.filepath = os.path.join(out, n + ".png"); bpy.ops.render.render(write_still=True)
