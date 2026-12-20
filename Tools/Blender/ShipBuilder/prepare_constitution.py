"""USS Constitution's found model -> the .glb import_constitution.py reads.

blender -b --factory-startup -P prepare_constitution.py -- <1798 USS Constitution Ship.glb> <out.glb>

The model is a collage: 394 meshes with several materials each, most of them plain colours, with pistols, cutlasses and sacks in the boats.
Here the clutter goes, every mesh is cut by its materials, every plain colour becomes a small picture and every piece gets a number
(printed: number, mesh, material). Metres, bow -Y, the keel at z 0, 0.84 of the model's size: her breadth is 13.3 m (43 ft 6 in).
"""
import bpy, os, re, sys
from mathutils import Matrix

SRC, OUT = sys.argv[sys.argv.index("--") + 1:][:2]
SCALE, KEEL = .84, -8.41
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=SRC)
bpy.context.view_layer.update()
KEEP = re.compile(r"^(Box\d+|Circle0[12]|Cylinder\d+(#\d)?|Maszty|Olinowanie|Plane0[2356]|Tube01(#1)?|klamry mos|okna|orzel|Group#(271|281).*|"
                  r"G-__(6196(08|26|35|44|53|62|71|80|89|98)|619707|620364|621165))$")
COLOURS = {"czarny": ("Black", (.022, .022, .024)), "*1": ("Black", 0), "[Color_009]": ("Black", 0), "[Color_009]2": ("Black", 0), "*2": ("White", (.62, .6, .54)),
           "01 - Default1": ("White", 0), "uklw": ("Red", (.28, .03, .025)), "02 - Default1": ("Red", 0), "Barierka": ("Yellow", (.5, .34, .06)),
           "pokład": ("Wood", (.3, .16, .07)), "drewno3": ("Wood", 0), "Drewno 1 działa": ("WoodDark", (.16, .085, .04)), "Drewno 2": ("WoodDark", 0),
           "działa": ("Gun", (.05, .05, .05)), "szary": ("Grey", (.2, .2, .2)), "Okna": ("Glass", (.02, .035, .04)), "Material": ("Sheathing", (.17, .085, .045)),
           "03 - Default1": ("Black", 0), "*5": ("Sheathing", 0), "[Wood_Lumber_ButtJoined]1": ("Deck", (.45, .36, .24)),
           "[Gray3]": ("Sheathing", 0), "[Color_009]3": ("Black", 0)}
pics, flat = {}, {n: c for n, c in COLOURS.values() if c}
ROLES = {"Side": 64, "Spar": 56, "Rope": 48, "Fittings": 40, "Inside": 32}      # (one paint, several uses: pictures of different size, the converter knows them by content)


def role(base):
    if base in ("Box84", "Box85", "okna", "orzel") or base.startswith("G-__6196"):
        return "Side"
    return "Spar" if base in ("Maszty", "Box86", "klamry mos") else "Rope" if base == "Olinowanie" else "Fittings"


def painted(kind, paint):
    name, c = (paint if paint in ("Deck", "Glass") else "Carving" if kind == "Carving" else kind + paint), flat[paint]
    if name not in pics:
        size = ROLES.get(kind, 24)
        im = bpy.data.images.new(name, size, size)
        srgb = [x * 12.92 if x < .0031308 else 1.055 * x ** (1 / 2.4) - .055 for x in c]
        im.pixels = (*srgb, 1) * (size * size)
        im.pack()
        m = bpy.data.materials.new("M_" + name)
        m.use_nodes = True
        t = m.node_tree.nodes.new("ShaderNodeTexImage")
        t.image = im
        m.node_tree.links.new(t.outputs["Color"], m.node_tree.nodes["Principled BSDF"].inputs["Base Color"])
        pics[name] = m
    return pics[name]


turn, meshes = Matrix.Scale(SCALE, 4) @ Matrix.Translation((0, 0, -KEEL)), []
for o in list(bpy.data.objects):
    if o.type == "MESH" and KEEP.match(o.name):
        w = turn @ o.matrix_world
        o.parent = None
        o.matrix_world = w
        o.data = o.data.copy()
        meshes.append(o)
for o in [o for o in bpy.data.objects if o not in meshes]:
    bpy.data.objects.remove(o)
k = 0
for o in sorted(meshes, key=lambda o: o.name):
    base = o.name
    bpy.ops.object.select_all(action="DESELECT")
    o.select_set(True)
    bpy.context.view_layer.objects.active = o
    before = set(bpy.data.objects)
    if len(o.data.materials) > 1:
        bpy.ops.object.mode_set(mode="EDIT")
        bpy.ops.mesh.select_all(action="SELECT")
        bpy.ops.mesh.separate(type="MATERIAL")
        bpy.ops.object.mode_set(mode="OBJECT")
    for p in [o] + [q for q in bpy.data.objects if q not in before]:
        if not p.data.polygons:
            bpy.data.objects.remove(p)
            continue
        m = p.data.materials[p.data.polygons[0].material_index]
        if m.name in COLOURS:
            paint = "Wood" if base == "klamry mos" and COLOURS[m.name][0] == "Deck" else COLOURS[m.name][0]      # (the tops are no decks)
            new = painted("Inside" if paint == "Red" else "Carving" if base == "orzel" and paint == "White" else role(base), paint)
            p.data.materials.clear()
            p.data.materials.append(new)
        k += 1
        p.name = p.data.name = f"part_{k}"
        uv = p.data.uv_layers.active or p.data.uv_layers.new()
        if m.name in COLOURS:
            for f in p.data.polygons:
                for l in f.loop_indices:
                    v = p.matrix_world @ p.data.vertices[p.data.loops[l].vertex_index].co
                    uv.data[l].uv = (v.y / 4, (v.z + v.x) / 4)
        q = [p.matrix_world @ v.co for v in p.data.vertices]
        print("[part]", k, "|", base, "|", m.name, "->", p.data.materials[0].name, "|", sum(len(f.vertices) - 2 for f in p.data.polygons),
              "|", *(f"{f(v[i] for v in q):.1f}" for i in range(3) for f in (min, max)))
bpy.ops.export_scene.gltf(filepath=OUT, export_format="GLB", export_yup=True, export_animations=False)
print("[source]", k, "parts ->", OUT, os.path.getsize(OUT) // 1024, "KB")
