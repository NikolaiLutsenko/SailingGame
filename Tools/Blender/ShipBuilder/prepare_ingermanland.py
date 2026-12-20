"""Ingermanland's found model -> the .glb import_ingermanland.py reads: metres, bow -Y, keel at z 0, the yards square to the ship.

blender -b --factory-startup -P prepare_ingermanland.py -- <Ingermanland.fbx> <out.glb>

3.3 of the model's size: the waterline is then 44 m and the breadth 12.2 m (she was 151 x 42 ft: 46.0 and 12.8 m; the model is slimmer).
The model's yards are braced round: each mast's are turned back about the mast, the lateen yard into the ship's middle plane.
"""
import bpy, math, os, re, sys
from mathutils import Matrix, Vector

SRC, OUT = sys.argv[sys.argv.index("--") + 1:][:2]
SCALE = 3.3
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=SRC)
bpy.context.view_layer.update()
turn = Matrix.Scale(SCALE, 4) @ Matrix.Rotation(math.pi / 2, 4, "Z")
obs = {}
for o in [o for o in bpy.data.objects if o.type == "MESH"]:
    o.data = o.data.copy()
    o.data.transform(turn @ o.matrix_world)
    if o.matrix_world.determinant() < 0:
        o.data.flip_normals()
    o.parent = None
    o.matrix_world = Matrix()
    m = re.match(r"mesh_(\d+)(?:\.(\d+))?$", o.name)
    k = int(m[1]) * 100 + int(m[2]) if m[2] else int(m[1])      # mesh_2253.007 -> part_225307 (one name, one number)
    obs[k] = o
    o.name = o.data.name = f"part_{k}"
for o in [o for o in bpy.data.objects if o.type != "MESH"]:
    bpy.data.objects.remove(o)
assert len(obs) == 124, len(obs)


def square(meshes, spar, axis, across=True):
    """meshes turned about the mast (axis: its y by z) until the biggest spar of the mesh lies across the ship (or along it)."""
    vs = [v.co for v in obs[spar].data.vertices]
    c = sum(vs, Vector()) / len(vs)
    xx, yy, xy = (sum((v[i] - c[i]) * (v[j] - c[j]) for v in vs) for i, j in ((0, 0), (1, 1), (0, 1)))
    a = .5 * math.atan2(2 * xy, xx - yy)                     # the direction of the spar from above
    if not across:
        a -= math.pi / 2 * (1 if a > 0 else -1)
    c, s = math.cos(-a), math.sin(-a)
    for k in meshes:
        for v in obs[k].data.vertices:
            z = v.co.z / SCALE
            i = next((i for i in range(1, len(axis)) if z < axis[i][0]), len(axis) - 1)
            (z0, y0), (z1, y1) = axis[i - 1], axis[i]
            y0 = SCALE * (y0 + (y1 - y0) * (z - z0) / (z1 - z0))
            x, y = v.co.x, v.co.y - y0
            v.co.x, v.co.y = x * c - y * s, x * s + y * c + y0
    if across:                                               # ... and level: they hang a few degrees down to port
        vs = [v.co for v in obs[spar].data.vertices]
        c = sum(vs, Vector()) / len(vs)
        tilt = sum((v.x - c.x) * (v.z - c.z) for v in vs) / sum((v.x - c.x) ** 2 for v in vs)
        for k in meshes:
            for v in obs[k].data.vertices:
                v.co.z -= v.co.x * tilt
        print("[level]", spar, round(math.degrees(math.atan(tilt)), 1))
    for k in meshes:
        obs[k].data.update()
    print("[square]", spar, round(math.degrees(a), 1))


FORE, MAIN, MIZZEN = ((6.2, -5.93), (10.7, -6.29), (13.5, -6.52)), ((6.4, .26), (11.2, -.01), (14.4, -.18)), ((6.2, 4.35), (9.9, 4.36))
square((2259, 2260, 2278, 2279, 2280, 2284), 2259, FORE)
square((2261, 2262, 2281, 2282, 2283, 2285, 2286), 2261, MAIN)
square((2257, 2258, 2277), 2257, MIZZEN)
square((2255, 2256, 2276), 2255, MIZZEN, across=False)
bpy.ops.export_scene.gltf(filepath=OUT, export_format="GLB", export_yup=True, export_animations=False)
print("[source]", len(obs), "meshes ->", OUT, os.path.getsize(OUT) // 1024, "KB")
