"""Stern close-ups of a built ship .blend: straight astern, 3/4 from both quarters, the carving, the quarter gallery,
the counter and rudder from low down. Run on the .blend that build_ship.py saved:

blender -b <ship.blend> -P render_stern.py -- <out_dir> [<prefix>]

Writes <prefix>st1_astern.png ... into out_dir (prefix default ''). Heights come from the hull's bounding box, so
it frames any ship (bow toward -Y, stern +Y, waterline at z 0)."""
import bpy, sys, os, math
from mathutils import Vector
argv = sys.argv[sys.argv.index("--") + 1:]
out = argv[0]; pre = argv[1] if len(argv) > 1 else ""
os.makedirs(out, exist_ok=True)
sc = bpy.context.scene
for ob in list(bpy.data.objects):
    if ob.type in ("CAMERA", "LIGHT"): bpy.data.objects.remove(ob)
for m in bpy.data.materials: m.use_backface_culling = True
for eng in ("BLENDER_EEVEE", "BLENDER_EEVEE_NEXT"):
    try:
        sc.render.engine = eng; break
    except Exception:
        pass
sc.render.resolution_x, sc.render.resolution_y = 1600, 1000
try: sc.eevee.taa_render_samples = 48
except Exception: pass
w = bpy.data.worlds.new("W"); sc.world = w; w.use_nodes = True
w.node_tree.nodes["Background"].inputs["Color"].default_value = (0.55, 0.68, 0.85, 1)
w.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.9
sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN")); sun.data.energy = 4.0
sun.rotation_euler = (math.radians(55), 0, math.radians(150)); sc.collection.objects.link(sun)   # light from astern
cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam")); sc.collection.objects.link(cam); sc.camera = cam
hull = bpy.data.objects["Hull"]
bb = [hull.matrix_world @ Vector(c) for c in hull.bound_box]
ys = max(v.y for v in bb); zt = max(v.z for v in bb); hw = max(v.x for v in bb)
zs = zt - 2.5                     # around the stern windows
views = {
    "st1_astern": ((0, ys + 34, zs), (0, ys, zs - 0.6), 50),
    "st2_q_port": ((-16, ys + 17, zs + 3.5), (-1.0, ys - 1.0, zs - 1.0), 40),
    "st3_q_stbd": ((16, ys + 17, zs + 3.5), (1.0, ys - 1.0, zs - 1.0), 40),
    "st4_carving": ((0, ys + 8, zt + 0.3), (0, ys, zt - 0.7), 50),
    "st5_gallery": ((-hw - 8, ys - 0.5, zs - 0.3), (-hw + 0.5, ys - 2.0, zs - 0.6), 40),
    "st6_low": ((-6, ys + 14, -0.3), (0, ys - 1.0, zs - 2.5), 40),
    "st7_windows": ((-2.5, ys + 7, zs - 0.6), (-1.5, ys, zs - 1.2), 55),
}
sea = bpy.data.objects.get("Sea")
for n, (loc, tgt, lens) in views.items():
    cam.location = loc; cam.data.lens = lens
    cam.rotation_euler = (Vector(tgt) - Vector(loc)).to_track_quat("-Z", "Y").to_euler()
    sc.render.filepath = os.path.join(out, pre + n + ".png"); bpy.ops.render.render(write_still=True)
    print(f"[render] {n}")
