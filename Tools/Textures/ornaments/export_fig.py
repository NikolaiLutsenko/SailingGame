import bpy, os, shutil, json
from mathutils import Matrix
A = "E:/SailingGame/ShipProjects/HMS_Victory/Renders/ornament_proto/round3/approved/figurehead"; os.makedirs(A, exist_ok=True)
MM = "E:/SailingGame/ShipProjects/HMS_Victory/Renders/ornament_proto/round2/mesh"
ob = bpy.data.objects["Fig66_t1234"]; place = [list(r) for r in ob.matrix_world]
ob.matrix_world = Matrix.Identity(4)
l1 = ob.copy(); l1.data = ob.data.copy(); l1.name = "Fig66_t1234_LOD1"; bpy.context.scene.collection.objects.link(l1)
d = l1.modifiers.new("dec", "DECIMATE"); d.ratio = 0.27
bpy.context.view_layer.objects.active = l1; bpy.ops.object.modifier_apply(modifier="dec")
tr = lambda o: sum(len(p.vertices) - 2 for p in o.data.polygons)
for o, fn in ((ob, "Victory_Figurehead.glb"), (l1, "Victory_Figurehead_LOD1.glb")):
    for x in bpy.context.selected_objects: x.select_set(False)
    o.select_set(True); bpy.context.view_layer.objects.active = o
    bpy.ops.export_scene.gltf(filepath=os.path.join(A, fn), use_selection=True, export_format="GLB", export_image_format="AUTO")
for k, src in (("basecolor", "Fig66_t1234_basecolor_arms.png"), ("metallic", "Fig66_t1234_metallic.png"), ("roughness", "Fig66_t1234_roughness.png"), ("normal", "Fig66_t1234_normal.png")):
    shutil.copy(os.path.join(MM, src), os.path.join(A, f"Victory_Figurehead_{k}.png"))
json.dump({"lod0_tris": tr(ob), "lod1_tris": tr(l1), "size_m": [round(x, 3) for x in ob.dimensions], "origin": "bottom-centre-back; front = -Y (Blender), up = +Z",
           "placement_world_matrix_victory": place, "anchor": "stem head (0, -33.55, 7.55), leaning forward 17 deg about X"},
          open(os.path.join(A, "figurehead.json"), "w"), indent=1)
print("[export] ok", tr(ob), tr(l1))
