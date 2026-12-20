"""A found model in any frame -> the .glb the import_<ship>.py converters read: metres, bow -Y, keel at z 0, the pictures packed.

blender -b --factory-startup -P prepare_source.py -- <model> <out.glb> <the bow's axis: -y | +y | -x | +x> [scale] [z of the keel in the model]
"""
import bpy, math, os, sys
from mathutils import Matrix

A = sys.argv[sys.argv.index("--") + 1:]
src, out, bow = A[:3]
scale, keel = (float(A[3]) if len(A) > 3 else 1), (float(A[4]) if len(A) > 4 else 0)
bpy.ops.wm.read_factory_settings(use_empty=True)
(bpy.ops.import_scene.fbx if src.lower().endswith(".fbx") else bpy.ops.import_scene.gltf)(filepath=src)
bpy.context.view_layer.update()
turn = Matrix.Scale(scale, 4) @ Matrix.Translation((0, 0, -keel)) @ Matrix.Rotation({"-y": 0, "+y": math.pi, "-x": math.pi / 2, "+x": -math.pi / 2}[bow], 4, "Z")
meshes = [o for o in bpy.data.objects if o.type == "MESH"]
for o in meshes:
    w = turn @ o.matrix_world
    o.parent = None
    o.matrix_world = w
for o in [o for o in bpy.data.objects if o.type != "MESH"]:
    bpy.data.objects.remove(o)
for im in bpy.data.images:
    if im.source == "FILE" and not im.packed_file and not os.path.exists(bpy.path.abspath(im.filepath)):
        print("[missing picture]", im.name, im.filepath)
bpy.ops.export_scene.gltf(filepath=out, export_format="GLB", export_yup=True, export_animations=False)
print("[source]", len(meshes), "meshes ->", out, os.path.getsize(out) // 1024, "KB")
