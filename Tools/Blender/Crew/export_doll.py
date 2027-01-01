"""A figure of HumanBuilder (NapoleonGame/Art/Doll) into the game (MECHANICS.md M3.16): the FBX its export.py wrote for Unity -> <Name>.fbx and textures.

blender -b --factory-startup -P export_doll.py -- <folder of export.py> <Assets/.../Resources/Crew> <Name>

First, in NapoleonGame: export.py -- figure.glb recipe.json folder unity --size=2048 --tris=<LEVELS of crew_levels.json>
The bones get Mixamo's names, by which the game knows them (Ship/CrewRig), and a bone at the crown; the rest pose stays as it was
sewn, arms half down: the game measures the hands itself. Levels of detail are <Name>, <Name>_LOD1, ... on one skeleton."""
import bpy, sys, os, glob, shutil
from mathutils import Vector
SRC, OUT, NAME = sys.argv[sys.argv.index('--') + 1:]
BONES = {'pelvis': 'Hips', 'spine_01': 'Spine', 'spine_02': 'Spine1', 'spine_03': 'Spine2', 'neck_01': 'Neck', 'head': 'Head'}
for s, S in (('_l', 'Left'), ('_r', 'Right')):
    BONES.update({'clavicle' + s: S + 'Shoulder', 'upperarm' + s: S + 'Arm', 'lowerarm' + s: S + 'ForeArm', 'hand' + s: S + 'Hand', 'thigh' + s: S + 'UpLeg', 'calf' + s: S + 'Leg', 'foot' + s: S + 'Foot', 'ball' + s: S + 'ToeBase'})
    for f in ('thumb', 'index', 'middle', 'ring', 'pinky'): BONES.update({f'{f}_0{k}{s}': f'{S}Hand{f.capitalize()}{k}' for k in (1, 2, 3)})
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=glob.glob(os.path.join(SRC, '*.fbx'))[0])
arm = next(o for o in bpy.data.objects if o.type == 'ARMATURE'); body = sorted((o for o in bpy.data.objects if o.type == 'MESH'), key=lambda o: -len(o.data.polygons)); arm.animation_data_clear()
for o in [arm] + body: o.select_set(True)
bpy.context.view_layer.objects.active = arm; bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
crown = max((body[0].matrix_world @ v.co).z for v in body[0].data.vertices if any(body[0].vertex_groups[g.group].name == 'head' and g.weight > .5 for g in v.groups))
bpy.ops.object.mode_set(mode='EDIT'); E = arm.data.edit_bones; h = E['head']; c = E.new('mixamorig:HeadTop_End')
# the top of the skull, not of the hat: a man's head is as high above its joint as the joint above the base of the neck, near enough, or the crown if that is lower
c.head = Vector((h.head.x, h.head.y, min(crown, h.head.z + .205))); c.tail = c.head + Vector((0, 0, .03)); c.parent = h; bpy.ops.object.mode_set(mode='OBJECT')
for a, b in BONES.items():
    if a in arm.data.bones: arm.data.bones[a].name = 'mixamorig:' + b       # the vertex groups follow
arm.name = NAME; mats = {}
for i, o in enumerate(body):
    o.name = NAME + ('_Body' if i == 0 else f'_LOD{i}')
    for g in [g for g in o.vertex_groups if g.name not in arm.data.bones]: o.vertex_groups.remove(g)
    for m in o.data.materials: mats.setdefault('Hair' if m.name.split('.')[0].endswith('_Hair') else 'Body', m)
    print(f'[crew] {o.name}: {sum(len(p.vertices) - 2 for p in o.data.polygons)} triangles, materials {[m.name for m in o.data.materials]}')
for k, m in mats.items(): m.name = NAME + ('_Hair' if k == 'Hair' else '')
B = arm.data.bones; z = lambda n: B['mixamorig:' + n].head_local.z
print(f"[crew] {NAME}: {len(B)} bones, hips {z('Hips'):.3f} m, crown {z('HeadTop_End'):.3f} m, hat or hair {crown:.3f} m, shoulder {z('LeftArm'):.3f} m")
os.makedirs(OUT, exist_ok=True)
bpy.ops.export_scene.fbx(filepath=os.path.join(OUT, NAME + '.fbx'), use_selection=True, object_types={'ARMATURE', 'MESH'}, add_leaf_bones=False, bake_anim=False, mesh_smooth_type='OFF', path_mode='STRIP')
T = os.path.join(SRC, 'textures'); pic = lambda s: glob.glob(os.path.join(T, f'T_*_{s}.png'))
for s, d in (('BaseColor', 'baseColor'), ('Normal', 'normal'), ('Hair', 'hair')):
    if pic(s): shutil.copyfile(pic(s)[0], os.path.join(OUT, f'{NAME}_{d}.png'))
# where the light does not get - under the arms, under the collar, in the folds - goes into the colour: the crew's shader has no picture for it
if pic('Occlusion'):
    import numpy as np
    def read(p): im = bpy.data.images.load(p); im.colorspace_settings.name = 'Non-Color'; a = np.empty(im.size[0] * im.size[1] * 4, np.float32); im.pixels.foreach_get(a); return im, a.reshape(im.size[1], im.size[0], 4)
    im, a = read(os.path.join(OUT, NAME + '_baseColor.png')); _, o = read(pic('Occlusion')[0]); k = max(1, o.shape[0] // a.shape[0]); o = o[::k, ::k, :1]
    a[:, :, :3] *= .58 + .42 * np.clip(o / max(np.percentile(o, 80), .05), 0, 1); im.pixels.foreach_set(a.ravel()); im.filepath_raw = os.path.join(OUT, NAME + '_baseColor.png'); im.file_format = 'PNG'; im.save()
print('[crew] wrote', NAME)
