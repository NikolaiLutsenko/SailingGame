"""Extracts one broadside gun (barrel, carriage, trucks, tackle) from the Aleksandr frigate into a library .blend.
Canonical frame: barrel axis along +X (muzzle +X), breech at the origin, bore axis at z = 0, centred on y = 0.
Custom props on the object: barrel_length, drop (bore axis height above the bottom of the trucks).
Usage: blender -b --factory-startup -P extract_cannon.py -- <AleksandrFrigate.gltf> <out.blend>"""
import bpy, bmesh, sys, math
from mathutils import Vector, Matrix
src, out = sys.argv[sys.argv.index("--") + 1:][:2]
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=src)
gun_objs = [o for o in bpy.data.objects if o.type == "MESH" and any("Cannon" in m.name for m in o.data.materials)]

def islands(bm):
    seen = set(); out_ = []
    for f in bm.faces:
        if f.index in seen: continue
        st = [f]; seen.add(f.index); fs = []
        while st:
            g = st.pop(); fs.append(g)
            for e in g.edges:
                for h in e.link_faces:
                    if h.index not in seen: seen.add(h.index); st.append(h)
        out_.append(fs)
    return out_

# the barrel: a CannonMetal piece ~2.4 m long, across the ship, on the starboard (+x) side near amidships
metal = next(o for o in gun_objs if any(m.name.endswith("CannonMetal") for m in o.data.materials))
bm = bmesh.new(); bm.from_mesh(metal.data); bm.transform(metal.matrix_world)
best = None
for fs in islands(bm):
    vs = {v for f in fs for v in f.verts}
    lo = Vector([min(v.co[i] for v in vs) for i in range(3)]); hi = Vector([max(v.co[i] for v in vs) for i in range(3)])
    d = hi - lo
    if d.x > 2.2 and d.y < 0.6 and lo.x > 0:
        c = (lo + hi) / 2
        if best is None or abs(c.y) < abs(best[0].y): best = (c, lo, hi)
c, lo, hi = best
print(f"[cannon] barrel at {tuple(round(v, 2) for v in c)} length {hi.x - lo.x:.2f}")
box_lo = Vector((lo.x - 0.6, c.y - 0.85, c.z - 1.3)); box_hi = Vector((hi.x + 0.05, c.y + 0.85, c.z + 0.45))

# gather every piece of every gun material inside the box
dst = bmesh.new(); mats = []
for o in gun_objs:
    b = bmesh.new(); b.from_mesh(o.data); b.transform(o.matrix_world)
    keep = set()
    for fs in islands(b):
        vs = {v for f in fs for v in f.verts}
        if all(box_lo.x <= v.co.x <= box_hi.x and box_lo.y <= v.co.y <= box_hi.y and box_lo.z <= v.co.z <= box_hi.z for v in vs):
            keep.update(f.index for f in fs)
    if not keep: continue
    bmesh.ops.delete(b, geom=[f for f in b.faces if f.index not in keep], context="FACES")
    bmesh.ops.delete(b, geom=[v for v in b.verts if not v.link_faces], context="VERTS")
    base = len(mats)
    for m in o.data.materials: mats.append(m)
    for f in b.faces: f.material_index += base
    me = bpy.data.meshes.new("tmp"); b.to_mesh(me); b.free()
    dst.from_mesh(me); bpy.data.meshes.remove(me)
    print(f"[cannon]   {o.data.materials[0].name}: {len(keep)} faces")

# canonical frame
dst.transform(Matrix.Translation(Vector((-lo.x, -c.y, -c.z))))
bottom = min(v.co.z for v in dst.verts)
me = bpy.data.meshes.new("AleksandrCannon"); dst.to_mesh(me)
for m in mats: me.materials.append(m)
ob = bpy.data.objects.new("AleksandrCannon", me)
ob["barrel_length"] = hi.x - lo.x; ob["drop"] = -bottom
bpy.context.scene.collection.objects.link(ob)
# lite: for guns on closed decks (only the muzzle shows through the port): no tackle, no trucks
lite = me.copy(); lite.name = "AleksandrCannonLite"
lb = bmesh.new(); lb.from_mesh(lite)
drop_mats = {i for i, m in enumerate(lite.materials) if m.name.endswith(("CannonRope", "CannonRope_Holder", "CannonWheels"))}
bmesh.ops.delete(lb, geom=[f for f in lb.faces if f.material_index in drop_mats], context="FACES")
bmesh.ops.delete(lb, geom=[v for v in lb.verts if not v.link_faces], context="VERTS")
lb.to_mesh(lite); lb.free()
lob = bpy.data.objects.new("AleksandrCannonLite", lite); lob["barrel_length"] = ob["barrel_length"]; lob["drop"] = ob["drop"]
bpy.context.scene.collection.objects.link(lob)
print(f"[cannon] lite {len(lite.polygons)} faces")
for o in list(bpy.data.objects):
    if o not in (ob, lob): bpy.data.objects.remove(o)

# Reduce: the gun is used many times on many ships. Each material on its own (the barrel keeps its shape, the
# over-built trucks and tackle give most), after welding the UV-seam splits so the collapse sees one surface.
RATIOS = {"CannonMetal": 1.0, "CannonAxel": 1.0, "CannonRope_Holder": 1.0, "CannonSupport": 0.7,
          "CannonSides": 0.7, "CannonWheels": 0.3, "CannonRope": 0.45}
def reduce(o):
    hi_me = o.data.copy(); hi_me.name = o.name + "_High"; hi_me.use_fake_user = True
    n0 = len(o.data.polygons)
    parts = []
    for mi, mat in enumerate(o.data.materials):
        b = bmesh.new(); b.from_mesh(o.data)
        bmesh.ops.delete(b, geom=[f for f in b.faces if f.material_index != mi], context="FACES")
        bmesh.ops.delete(b, geom=[v for v in b.verts if not v.link_faces], context="VERTS")
        bmesh.ops.remove_doubles(b, verts=b.verts, dist=0.0008)
        me_ = bpy.data.meshes.new("part"); b.to_mesh(me_); b.free()
        tmp = bpy.data.objects.new("part", me_); bpy.context.scene.collection.objects.link(tmp)
        ratio = next((r for k, r in sorted(RATIOS.items(), key=lambda kv: -len(kv[0])) if mat.name.endswith(k)), 0.6)
        if ratio < 1.0:
            md = tmp.modifiers.new("dec", "DECIMATE"); md.decimate_type = "COLLAPSE"; md.ratio = ratio
            md.use_collapse_triangulate = True
            dg = bpy.context.evaluated_depsgraph_get()
            red = bpy.data.meshes.new_from_object(tmp.evaluated_get(dg))
            bpy.data.objects.remove(tmp); bpy.data.meshes.remove(me_); me_ = red
        else:
            bpy.data.objects.remove(tmp)
        parts.append((mi, me_))
    out_ = bmesh.new()
    for mi, me_ in parts:
        b = bmesh.new(); b.from_mesh(me_)
        for f in b.faces: f.material_index = mi
        tm = bpy.data.meshes.new("t"); b.to_mesh(tm); b.free(); out_.from_mesh(tm); bpy.data.meshes.remove(tm); bpy.data.meshes.remove(me_)
    new = bpy.data.meshes.new(o.name)
    out_.to_mesh(new); out_.free()
    for m in o.data.materials: new.materials.append(m)
    old = o.data; o.data = new; bpy.data.meshes.remove(old); new.name = o.name
    for p_ in new.polygons: p_.use_smooth = True
    new.set_sharp_from_angle(angle=math.radians(50))
    tris = sum(len(p_.vertices) - 2 for p_ in new.polygons)
    print(f"[cannon] {o.name}: {n0} faces -> {tris} tris")
for o in (ob, lob): reduce(o)
me = ob.data
print(f"[cannon] {len(me.polygons)} faces, barrel {ob['barrel_length']:.2f} m, drop {ob['drop']:.2f} m, materials {[m.name for m in me.materials]}")
bpy.ops.wm.save_as_mainfile(filepath=out)
