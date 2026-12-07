"""Report inverted closed islands (negative signed volume) and open islands per mesh object.
blender -b <file.blend> -P check_normals.py"""
import bpy, bmesh
bad_total = 0
for ob in sorted(bpy.data.objects, key=lambda o: o.name):
    if ob.type != "MESH" or ob.name in ("Sea",): continue
    bm = bmesh.new(); bm.from_mesh(ob.data)
    bm.verts.ensure_lookup_table()
    seen = set(); inv = 0; opn = 0; isl = 0
    for f0 in bm.faces:
        if f0.index in seen: continue
        stack = [f0]; faces = []; seen.add(f0.index)
        while stack:
            f = stack.pop(); faces.append(f)
            for e in f.edges:
                for g in e.link_faces:
                    if g.index not in seen:
                        seen.add(g.index); stack.append(g)
        isl += 1
        closed = all(len(e.link_faces) == 2 for f in faces for e in f.edges)
        if not closed:
            opn += 1; continue
        vol = 0.0
        for f in faces:
            vs = [v.co for v in f.verts]
            for i in range(1, len(vs) - 1):
                vol += vs[0].dot(vs[i].cross(vs[i + 1])) / 6
        if vol < -1e-6:
            inv += 1
            c = sum((v.co for f in faces for v in f.verts), faces[0].verts[0].co * 0) / sum(len(f.verts) for f in faces)
            print(f"[inverted] {ob.name} island of {len(faces)} faces at {tuple(round(x, 2) for x in c)} vol {vol:.3f}")
    bm.free()
    if inv:
        bad_total += inv
        print(f"[normals] {ob.name}: {inv} inverted / {isl} islands ({opn} open)")
    elif opn and not ob.name.startswith(("Shrouds", "Stays")):
        print(f"[open] {ob.name}: {opn} open / {isl} islands")
print(f"[normals] total inverted islands: {bad_total}")
