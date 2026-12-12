"""Orthographic side / top renders of the built .blend, framed exactly like the plan images, for overlays.
blender -b <ship.blend> -P render_overlay.py -- <out_dir>
side_ortho.png matches Plans/Previews/sheer_keel.png pixel for pixel (keel px, 0.04118 m/px); overlay_plans.py lays
the plan over it."""
import bpy, sys, os, math
from mathutils import Vector
out = sys.argv[sys.argv.index("--") + 1]; os.makedirs(out, exist_ok=True)
import json
SK, KB, FORE_PX = 0.04118, 899, 340
WL = json.load(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "build_params.json"), encoding="utf-8"))["waterline_z"]
W, H = 1497, 940
sc = bpy.context.scene
x_mid = FORE_PX - bpy.data.objects["Mast_Fore"].matrix_world.translation.y / SK
print("[overlay] x_mid", x_mid)
for ob in list(bpy.data.objects):
    if ob.type in ("CAMERA", "LIGHT") or ob.name == "Sea": bpy.data.objects.remove(ob)
for m in bpy.data.materials: m.use_backface_culling = True
sc.render.engine = "BLENDER_EEVEE"
sc.render.resolution_x, sc.render.resolution_y = W, H
sc.render.film_transparent = True
w = bpy.data.worlds.new("W"); sc.world = w; w.use_nodes = True
w.node_tree.nodes["Background"].inputs["Strength"].default_value = 1.0
sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN")); sun.data.energy = 3.5
sun.rotation_euler = (math.radians(40), math.radians(30), math.radians(80)); sc.collection.objects.link(sun)
cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam")); sc.collection.objects.link(cam); sc.camera = cam
cam.data.type = "ORTHO"; cam.data.ortho_scale = W * SK; cam.data.clip_end = 500
cy = (W / 2 - x_mid) * SK; cz = (KB - H / 2) * SK - WL
cam.location = (200, cy, cz)
cam.rotation_euler = (math.pi / 2, 0, math.pi / 2)
sc.render.filepath = os.path.join(out, "side_ortho.png"); bpy.ops.render.render(write_still=True)
# top view (bow left, port side up), 0.04118 m/px, centred on the hull
cam.location = (0, cy, 200); cam.rotation_euler = (0, 0, math.radians(90))
sc.render.resolution_y = 500; cam.data.ortho_scale = W * SK
sc.render.filepath = os.path.join(out, "top_ortho.png"); bpy.ops.render.render(write_still=True)
print("[overlay] cy", cy, "cz", cz)
