"""Shared steps for the crew figures (issue #226): what has to be done to a Mixamo-rigged mesh before it is posed or exported."""
import bpy, bmesh


def weld(ob):
    """The OBJ round trip through Mixamo splits the vertices: weld them, or the figure shades faceted."""
    bm = bmesh.new(); bm.from_mesh(ob.data); bmesh.ops.remove_doubles(bm, verts=bm.verts[:], dist=1e-6)
    bm.to_mesh(ob.data); bm.free()


def mitten(ob, arm):
    """The four fingers bend as one slab, only the thumb on its own (the user's call: the generated hands have the fingers
    nearly fused). Mixamo's "2 chain fingers" skeleton already is that (thumb + index); from a fuller skeleton the other
    fingers' weights are folded into the first finger chain the skeleton has. Returns that finger's name."""
    import re
    keep = next(f for f in ("Index", "Middle", "Ring", "Pinky") if f"mixamorig:LeftHand{f}1" in arm.data.bones)
    vg = ob.vertex_groups; names = [g.name for g in vg]; move = {}
    pat = re.compile(r"(mixamorig:(?:Left|Right)Hand)(Index|Middle|Ring|Pinky)(\d)$")
    for v in ob.data.vertices:
        for g in v.groups:
            m_ = pat.match(names[g.group])
            if m_ and m_.group(2) != keep and g.weight > 0: move.setdefault(m_.group(1) + keep + m_.group(3), []).append((v.index, g.weight))
    for n in names:                                   # by name, one at a time: removing a group shifts the others
        m_ = pat.match(n)
        if m_ and m_.group(2) != keep: vg.remove(vg[n])
    for n, ws in move.items():
        dst = vg.get(n) or vg.new(name=n)
        for i, w_ in ws: dst.add([i], w_, "ADD")
    return keep
