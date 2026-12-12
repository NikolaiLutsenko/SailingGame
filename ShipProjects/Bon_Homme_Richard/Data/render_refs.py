"""Renders in the framing of the user's reference pictures (2026-12-12): blender -b <ship.blend> -P render_refs.py -- <out_dir> <prefix>
side_ortho - port side, orthographic (measuring: freeboard, ports, bulwarks over the water plane at the WL);
ref2       - port broadside from low over the water, bow left (painting, ref 2);
ref1       - elevated port bow quarter, bow towards the lower left (illustration, ref 1);
ref3       - port stern quarter, low (kit model photo, ref 3).
The Blender origin is the waterline amidships: a dark water plane at z = 0 shows where the ship floats."""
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
sun.rotation_euler = (math.radians(50), 0, math.radians(60)); sc.collection.objects.link(sun)
# water block, its top at the waterline
bpy.ops.mesh.primitive_cube_add(size=1, location=(0, 0, -15))      # a block, so the side view hides what is under water
wp = bpy.context.active_object; wp.name = "Water"; wp.scale = (400, 400, 30)
wm = bpy.data.materials.new("WaterRef"); wm.use_nodes = True
bs = wm.node_tree.nodes.get("Principled BSDF")
bs.inputs["Base Color"].default_value = (0.05, 0.08, 0.1, 1); bs.inputs["Roughness"].default_value = 0.35
wp.data.materials.append(wm)
cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam")); sc.collection.objects.link(cam); sc.camera = cam
cam.data.clip_end = 3000
hull = bpy.data.objects["Hull"]
bb = [hull.matrix_world @ Vector(c) for c in hull.bound_box]
yf, ys = min(v.y for v in bb), max(v.y for v in bb)
yc = (yf + ys) / 2
views = {"side_ortho": ((400, yc, 6), (0, yc, 6), "O", 62.0, (2000, 1000)),
         "ref2": ((190, yc - 10, 5.0), (0, yc - 4, 9.0), "P", 85, (1400, 1030)),
         "ref1": ((52, yf - 46, 50), (0, yc + 3, 8), "P", 50, (1500, 1000)),
         "ref3": ((30, ys + 22, 9), (0, ys - 8, 9), "P", 40, (1100, 1400))}
for n, (loc, tgt, kind, lens, res) in views.items():
    sc.render.resolution_x, sc.render.resolution_y = res
    cam.location = loc
    if kind == "O": cam.data.type = "ORTHO"; cam.data.ortho_scale = lens
    else: cam.data.type = "PERSP"; cam.data.lens = lens
    cam.rotation_euler = (Vector(tgt) - Vector(loc)).to_track_quat("-Z", "Y").to_euler()
    sc.render.filepath = os.path.join(out, pre + n + ".png"); bpy.ops.render.render(write_still=True)
hy = sorted(v.y for v in bb)
print(f"[refs] hull y {yf:.2f}..{ys:.2f} length {ys - yf:.2f} m, top z {max(v.z for v in bb):.2f} over the WL")
