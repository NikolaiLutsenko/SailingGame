"""Crew figure into the game (issue #226): Mixamo's rigged FBX -> a clean FBX and textures in the Unity project.

blender -b --factory-startup -P export_crew.py -- <rigged.fbx> <texture_prefix> <Assets/.../Resources/Crew> <Name> [<check_dir>]

Mixamo reads the OBJ's metres as centimetres (armature scale 0.01): the scale is applied here, so the file is in metres.
The mesh is welded and the fingers folded into one chain (crew_lib). Two simplified copies on the same skeleton go into
the file with it: <Name>_LOD1 (30% of the triangles) and <Name>_LOD2 (17%); the game picks one by the distance to the camera.
With <check_dir> it renders the three side by side. Writes <Name>.fbx, <Name>_baseColor.png and
<Name>_normal.png, and prints the figure's height hips-to-crown, which the game uses to size it whatever the importer
did with units (Ship/ShipHelmsman.BindHeight)."""
import bpy, sys, os, shutil
from mathutils import Vector
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from crew_lib import weld, mitten

argv = sys.argv[sys.argv.index("--") + 1:]
FBX, TEX, OUT, NAME = argv[:4]
os.makedirs(OUT, exist_ok=True)
for o in list(bpy.data.objects): bpy.data.objects.remove(o)
bpy.ops.import_scene.fbx(filepath=FBX)
arm = next(o for o in bpy.data.objects if o.type == "ARMATURE"); body = next(o for o in bpy.data.objects if o.type == "MESH")
arm.animation_data_clear(); arm.scale = (1, 1, 1); arm.name = NAME; body.name = NAME + "_Body"
for a in list(bpy.data.actions): bpy.data.actions.remove(a)
weld(body); finger = mitten(body, arm)
for p in body.data.polygons: p.use_smooth = True
body.data.materials.clear(); body.data.materials.append(bpy.data.materials.new(NAME))
bpy.context.view_layer.update()
B = arm.data.bones; W = arm.matrix_world
head = lambda n: W @ B["mixamorig:" + n].head_local
feet = (head("LeftToeBase").z + head("RightToeBase").z) / 2
print(f"[crew] {NAME}: {len(body.data.polygons)} faces, {len(B)} bones, finger chain {finger}; "
      f"hips {head('Hips').z:.3f} m, crown {head('HeadTop_End').z:.3f} m, hips-to-crown {head('HeadTop_End').z - head('Hips').z:.4f} m, "
      f"shoulder {head('LeftArm').z:.3f} m, toes {feet:.3f} m, "
      f"upper arm {(head('LeftForeArm') - head('LeftArm')).length:.3f} m, forearm {(head('LeftHand') - head('LeftForeArm')).length:.3f} m")
lods = [body]
for n, ratio in (("_LOD1", 0.30), ("_LOD2", 0.17)):
    lo = body.copy(); lo.data = body.data.copy(); lo.name = NAME + n; bpy.context.scene.collection.objects.link(lo)
    for o in bpy.context.selected_objects: o.select_set(False)
    lo.select_set(True); bpy.context.view_layer.objects.active = lo
    d = lo.modifiers.new("dec", "DECIMATE"); d.ratio = ratio
    bpy.ops.object.modifier_move_to_index(modifier="dec", index=0)        # before the armature: it is the rest shape that is simplified
    bpy.ops.object.modifier_apply(modifier="dec")
    lods.append(lo)
print("[crew] triangles", {o.name: sum(len(p.vertices) - 2 for p in o.data.polygons) for o in lods})

if len(argv) > 4:                                                         # the three side by side, textured
    import math
    sc = bpy.context.scene; m = body.data.materials[0]
    try: m.use_nodes = True
    except Exception: pass
    t = m.node_tree.nodes.new("ShaderNodeTexImage"); t.image = bpy.data.images.load(TEX + "_basecolor.png")
    m.node_tree.links.new(t.outputs[0], m.node_tree.nodes["Principled BSDF"].inputs["Base Color"])
    w = bpy.data.worlds.new("W"); sc.world = w
    try: w.use_nodes = True
    except Exception: pass
    w.node_tree.nodes["Background"].inputs["Color"].default_value = (0.6, 0.7, 0.85, 1)
    sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN")); sun.data.energy = 3; sc.collection.objects.link(sun)
    sun.rotation_euler = (math.radians(60), 0, math.radians(-25))
    cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam")); sc.collection.objects.link(cam); sc.camera = cam
    cam.location = (0, -5.2, 0.95); cam.rotation_euler = (math.radians(90), 0, 0); cam.data.lens = 42
    sc.render.engine = "BLENDER_EEVEE"; sc.render.resolution_x, sc.render.resolution_y = 900, 900
    try: sc.view_settings.view_transform = "Standard"
    except Exception: pass
    os.makedirs(argv[4], exist_ok=True)
    for i, o in enumerate(lods):                                          # one at a time, in place: a skinned mesh moved aside is deformed wrongly
        for other in lods: other.hide_render = other is not o
        sc.render.filepath = os.path.join(argv[4], "%s_lod%d.png" % (NAME, i)); bpy.ops.render.render(write_still=True)
    for o in lods: o.hide_render = False
    m.node_tree.nodes.remove(t)

for o in bpy.context.selected_objects: o.select_set(False)
arm.select_set(True); bpy.context.view_layer.objects.active = arm
for o in lods: o.select_set(True)
bpy.ops.export_scene.fbx(filepath=os.path.join(OUT, NAME + ".fbx"), use_selection=True, object_types={"ARMATURE", "MESH"},
                         add_leaf_bones=False, bake_anim=False, mesh_smooth_type="OFF", path_mode="STRIP")
shutil.copyfile(TEX + "_basecolor.png", os.path.join(OUT, NAME + "_baseColor.png"))
shutil.copyfile(TEX + "_normal.png", os.path.join(OUT, NAME + "_normal.png"))
print(f"[crew] wrote {NAME}.fbx and 2 textures to {OUT}")
