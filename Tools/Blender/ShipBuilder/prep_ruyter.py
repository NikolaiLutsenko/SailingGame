"""Admiraal de Ruyter's .obj -> the glb import_ruyter.py reads: one material a mesh, the paint baked into the pictures.

blender -b --factory-startup -P prep_ruyter.py -- <Admiraal de Ruyter.obj> <out.glb>

The .obj draws its sides with grey wood and keeps the paint in the materials' Kd. Each (picture, Kd) becomes one picture of its own.
"""
import bpy, sys
import numpy as np

src, out = sys.argv[-2:]
NAMES = {"board_wood_s": {"0.235": "SideBlack", "0.365": "SideGrey"}, "z_bort_1": {"0.153": "SideBlue"}, "bort_coper": {"0.694": "SideCopper"},
         "bort_inside": {"1.000": "Inside"}, "rail_wood_001_s": {"0.235": "RailBlack", "1.000": "RailOchre", "0.420": "RailBrown", "0.255": "RailDark"},
         "tmr_custom_color": {"0.859": "Fittings"}, "ryt_decor_color": {"1.000": "Carving"}, "ryt_pylon_color": {"1.000": "CarvingPost"},
         "ryt_figurehead2_color": {"1.000": "FigureHead"}, "deck_001": {"1.000": "Deck"}, "z_glass_dirt_01": {"0.286": "SternGlass"}, "lamp_d": {"1.000": "Lantern"},
         "masts_constructor_d": {"0.506": "SparBlack", "1.000": "SparOchre"}, "rope_black_sm": {"0.706": "RopeBlack"}}
kd, cur = {}, None
for l in open(src[:-4] + ".mtl", encoding="utf-8", errors="replace"):
    w = l.split(None, 1)
    if w and w[0] == "newmtl":
        cur = w[1].strip()
    elif w and w[0] == "Kd":
        kd[cur] = w[1].split()
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.wm.obj_import(filepath=src)
count = lambda: sum(len(p.vertices) - 2 for o in bpy.data.objects if o.type == "MESH" for p in o.data.polygons)
before = count()
for o in [x for x in bpy.data.objects if x.type == "MESH" and len(x.data.materials) > 1]:
    bpy.ops.object.select_all(action="DESELECT")
    o.select_set(True)
    bpy.context.view_layer.objects.active = o
    bpy.ops.mesh.separate(type="MATERIAL")
assert count() == before
made = {}
for m in list(bpy.data.materials):
    nt = m.node_tree
    b = next(n for n in nt.nodes if n.type == "BSDF_PRINCIPLED")
    tex = next((l.from_node for l in nt.links if l.to_node == b and l.to_socket.name == "Base Color"), None)
    for l in list(nt.links):
        if l.to_node == b:
            nt.links.remove(l)
    for n in [n for n in nt.nodes if n.type == "TEX_IMAGE" and n != tex]:
        nt.nodes.remove(n)
    if tex is None:
        continue
    im = tex.image
    stem = im.name.rsplit(".", 1)[0]
    name = NAMES.get(stem, {}).get(kd[m.name][0])
    if stem in NAMES:
        assert name, (stem, kd[m.name])
        if name not in made:
            w, h = im.size
            a = np.empty(w * h * 4, dtype=np.float32)
            im.pixels.foreach_get(a)
            a = a.reshape(-1, 4)
            a[:, :3] *= np.array([float(x) for x in kd[m.name]], dtype=np.float32)      # (as the screen shows them: both numbers are sRGB)
            a[:, 3] = 1
            made[name] = bpy.data.images.new(name, w, h)
            made[name].pixels.foreach_set(a.ravel())
            made[name].pack()
            print("[paint]", name, stem, kd[m.name], "mean", [round(float(x), 2) for x in a[:, :3].mean(0)])
        tex.image = made[name]
    nt.links.new(tex.outputs["Color"], b.inputs["Base Color"])
obs = sorted((x for x in bpy.data.objects if x.type == "MESH"), key=lambda o: (int(o.name.split(".")[0].split("_")[-1]), o.name))
for i, o in enumerate(obs):
    o.name = "tmp%d" % i
for i, o in enumerate(obs):
    o.name = o.data.name = "ruyter_%d" % i
bpy.ops.export_scene.gltf(filepath=out, export_format="GLB")
print("[done]", len(obs), before)
