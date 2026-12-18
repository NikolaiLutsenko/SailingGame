"""Crew figure from TRELLIS (issue #226): bakes the textured high mesh onto the game mesh, renders check pictures and
writes a zip for the Mixamo auto-rigger.

blender -b --factory-startup -P bake_sailor.py -- <figure.glb> <out_dir> <Name> [<height m, hat included>]

Needs <figure>_lo.glb next to <figure.glb> (image_to_3d.py trellis ... --lo). Writes into out_dir: <Name>_basecolor /
_metallic / _roughness / _normal.png (2K), <Name>_upload.zip (OBJ with the colour texture, unrigged), <Name>.blend and
<Name>_1_front ... _5_face.png. The figure stands on z 0, centred, facing -Y."""
import bpy, sys, os, math
import numpy as np
from mathutils import Vector, Matrix

argv = sys.argv[sys.argv.index("--") + 1:]
GLB, OUT, NAME = argv[0], argv[1], argv[2]
HEIGHT = float(argv[3]) if len(argv) > 3 else 1.82
os.makedirs(OUT, exist_ok=True)
for o in list(bpy.data.objects): bpy.data.objects.remove(o)

P = OUT   # lib_r3.py wants it; the bake helpers come from the ornament harness
exec(open(os.path.join(os.path.dirname(__file__), "..", "..", "Textures", "ornaments", "lib_r3.py"), encoding="utf-8").read())
MM = OUT  # where import_bake saves the textures

ob, imgs = import_bake(GLB, NAME, height=HEIGHT)
vs = np.array([v.co[:] for v in ob.data.vertices])
ob.data.transform(Matrix.Translation((0, -(vs[:, 1].min() + vs[:, 1].max()) / 2, 0)))     # centre fore and aft
lod1 = bpy.data.objects[NAME + "_LOD1"]; lod1.data.transform(Matrix.Translation((0, -(vs[:, 1].min() + vs[:, 1].max()) / 2, 0)))
print(f"[crew] {NAME}: {STATS[NAME]}")

# ---------------------------------------------------------------- check pictures
w = bpy.data.worlds.new("W"); sc.world = w
try: w.use_nodes = True
except Exception: pass
w.node_tree.nodes["Background"].inputs["Color"].default_value = (0.6, 0.7, 0.85, 1)
w.node_tree.nodes["Background"].inputs["Strength"].default_value = 1.0
sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN")); sun.data.energy = 3.0; sc.collection.objects.link(sun)
cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam")); sc.collection.objects.link(cam); sc.camera = cam
setup_eevee()
try: sc.view_settings.view_transform = "Standard"
except Exception: pass
mid = HEIGHT / 2
for n, loc, tgt, lens in (("1_front", (0, -5.2, mid), (0, 0, mid), 50), ("2_threequarter", (3.7, -3.7, mid + 0.3), (0, 0, mid), 50),
                          ("3_side", (5.2, 0, mid), (0, 0, mid), 50), ("4_back", (0, 5.2, mid), (0, 0, mid), 50),
                          ("5_face", (0.35, -1.5, HEIGHT - 0.2), (0, 0, HEIGHT - 0.22), 60)):
    fw = (Vector(tgt) - Vector(loc)).normalized(); right = fw.cross(Vector((0, 0, 1))).normalized()
    rot = (fw * 0.6 + right * 0.45 + Vector((0, 0, -0.75))).to_track_quat("-Z", "Y").to_euler()
    shot(OUT, f"{NAME}_{n}", loc, tgt, lens, rot, res=(900, 1300))

# ---------------------------------------------------------------- the .blend, and a zip for the auto-rigger
# Mixamo refuses Blender's FBX ("unable to map your existing skeleton"), so: OBJ + MTL + colour texture, zipped
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT, NAME + ".blend"))
import zipfile, tempfile
for o in bpy.context.selected_objects: o.select_set(False)
ob.select_set(True); bpy.context.view_layer.objects.active = ob
nt = ob.data.materials[0].node_tree; b = nt.nodes["Principled BSDF"]
for inp in ("Metallic", "Roughness", "Normal"):
    for l in list(b.inputs[inp].links): nt.links.remove(l)
tmp = tempfile.mkdtemp()
bpy.ops.wm.obj_export(filepath=os.path.join(tmp, NAME + ".obj"), export_selected_objects=True, path_mode="COPY", export_materials=True,
                      forward_axis="NEGATIVE_Z", up_axis="Y")
with zipfile.ZipFile(os.path.join(OUT, NAME + "_upload.zip"), "w", zipfile.ZIP_DEFLATED) as z:
    for f in os.listdir(tmp): z.write(os.path.join(tmp, f), f)
print(f"[crew] wrote {NAME}_upload.zip")
