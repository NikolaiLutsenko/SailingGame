import bpy, bmesh, os, math, json, time
import numpy as np
from mathutils import Vector, Matrix
R2 = os.path.join(P, "round2"); MM = os.path.join(R2, "mesh")
sc = bpy.context.scene
STATS = {}
stats = STATS
log = lambda *a: print("[r3]", *a, flush=True)
tris = lambda ob: sum(len(p.vertices) - 2 for p in ob.data.polygons)
def pushpull(px, valid):
    lv = [(px * valid[..., None], valid.astype(np.float32))]
    c, w = lv[0]
    while c.shape[0] > 1 and c.shape[1] > 1:
        h, w_ = c.shape[:2]
        c = c.reshape(h // 2, 2, w_ // 2, 2, -1).sum((1, 3)); w = w.reshape(h // 2, 2, w_ // 2, 2).sum((1, 3)); lv.append((c, w))
    cur = lv[-1][0] / np.maximum(lv[-1][1], 1e-8)[..., None]
    for c, w in reversed(lv[:-1]):
        up = cur.repeat(2, 0).repeat(2, 1)
        cur = np.where((w > 0)[..., None], c / np.maximum(w, 1e-8)[..., None], up)
    return cur


def img_np(img):
    a = np.empty(img.size[0] * img.size[1] * 4, np.float32); img.pixels.foreach_get(a)
    return a.reshape(img.size[1], img.size[0], 4)


def img_set(img, a): img.pixels.foreach_set(a.astype(np.float32).ravel()); img.update()


def load_norm(path, height, name, length=None, align=False):
    before = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=path)
    new = [o for o in bpy.data.objects if o not in before]
    ob = [o for o in new if o.type == "MESH"][0]
    for o in new:
        if o is not ob and o.type != "MESH": bpy.data.objects.remove(o)
    ob.parent = None; ob.name = name
    ob.data.transform(ob.matrix_world); ob.matrix_world = Matrix.Identity(4)
    if align:
        vs = np.array([v.co[:] for v in ob.data.vertices]); xy = vs[:, :2] - vs[:, :2].mean(0)
        w_, V_ = np.linalg.eigh(np.cov(xy.T)); e = V_[:, np.argmax(w_)]
        if (e[0] if abs(e[0]) >= abs(e[1]) else e[1]) < 0: e = -e          # deterministic sign (same for hi and lo)
        ang = math.atan2(e[1], e[0]); ob.data.transform(Matrix.Rotation(-ang, 4, "Z"))
        vs = np.array([v.co[:] for v in ob.data.vertices]); top = vs[vs[:, 2] > np.percentile(vs[:, 2], 92)]
        if top[:, 0].mean() < (vs[:, 0].min() + vs[:, 0].max()) / 2:       # head toward +x (the shield): mirror x
            ob.data.transform(Matrix.Scale(-1, 4, (1, 0, 0))); ob.data.flip_normals()
    vs = np.array([v.co[:] for v in ob.data.vertices]); mn, mx = vs.min(0), vs.max(0)
    s = (length / (mx[0] - mn[0])) if length else height / (mx[2] - mn[2])
    ob.data.transform(Matrix.Scale(s, 4) @ Matrix.Translation(Vector((-(mn[0] + mx[0]) / 2, -mx[1], -mn[2]))))
    return ob, (mx - mn) * s


def cycles():
    sc.render.engine = "CYCLES"; sc.cycles.samples = 1
    try:
        cp = bpy.context.preferences.addons["cycles"].preferences; cp.compute_device_type = "CUDA"; cp.get_devices()
        for dv in cp.devices: dv.use = True
        sc.cycles.device = "GPU"
    except Exception as e: log("cycles cpu", e)


def import_bake(glb, name, height=None, length=None, tex=2048, align=False):
    """TRELLIS <glb> (textured ~300k, bake source) + <glb>_lo (game mesh, own UVs): bake colour/metal/rough/normal,
    fill the UV gutters of both textures (pull-push) so no black bleeds in at seams or mip levels."""
    t0 = time.time(); cycles()
    hi, _ = load_norm(glb, height, name + "_HI", length, align)
    ob, size = load_norm(glb.replace(".glb", "_lo.glb"), height, name, length, align)
    for p in ob.data.polygons: p.use_smooth = True
    hm = hi.data.materials[0]; hn = hm.node_tree; hb = next(n for n in hn.nodes if n.type == "BSDF_PRINCIPLED")
    bc_node = hb.inputs["Base Color"].links[0].from_node
    bc = img_np(bc_node.image); valid_src = bc[..., :3].sum(-1) > 1e-4
    for n in hn.nodes:
        if n.type == "TEX_IMAGE" and n.image and tuple(n.image.size) == tuple(bc_node.image.size):
            a = img_np(n.image); a[..., :3] = pushpull(a[..., :3], valid_src); a[..., 3] = 1; img_set(n.image, a)
    lm = bpy.data.materials.new(name + "_M"); lm.use_nodes = True; ln = lm.node_tree; lb = ln.nodes["Principled BSDF"]
    ob.data.materials.clear(); ob.data.materials.append(lm)
    h_ = max(size)
    bk = sc.render.bake; bk.use_selected_to_active = True; bk.cage_extrusion = 0.02 * h_; bk.max_ray_distance = 0.06 * h_; bk.margin = 0
    imgs = {}
    for kind, chan in (("basecolor", "Base Color"), ("metallic", "Metallic"), ("roughness", "Roughness"), ("normal", None)):
        img = bpy.data.images.new(f"{name}_{kind}", tex, tex, alpha=False)
        img.colorspace_settings.name = "sRGB" if kind == "basecolor" else "Non-Color"
        tn = ln.nodes.new("ShaderNodeTexImage"); tn.image = img; ln.nodes.active = tn
        for o in bpy.context.selected_objects: o.select_set(False)
        hi.select_set(True); ob.select_set(True); bpy.context.view_layer.objects.active = ob
        if kind == "normal": bpy.ops.object.bake(type="NORMAL")
        else:
            em = hn.nodes.new("ShaderNodeEmission"); o_ = next(n for n in hn.nodes if n.type == "OUTPUT_MATERIAL")
            keep = o_.inputs[0].links[0].from_socket; s_ = hb.inputs[chan]
            if s_.is_linked: hn.links.new(s_.links[0].from_socket, em.inputs["Color"])
            else:
                v = s_.default_value; em.inputs["Color"].default_value = tuple(v) if hasattr(v, "__len__") else (v, v, v, 1)
            hn.links.new(em.outputs[0], o_.inputs[0]); bpy.ops.object.bake(type="EMIT")
            hn.links.new(keep, o_.inputs[0]); hn.nodes.remove(em)
        imgs[kind] = (img, tn)
    valid = img_np(imgs["basecolor"][0])[..., :3].sum(-1) > 1e-4
    for kind, (img, tn) in imgs.items():
        a = img_np(img); a[..., :3] = pushpull(a[..., :3], valid); a[..., 3] = 1; img_set(img, a)
        img.filepath_raw = os.path.join(MM, f"{name}_{kind}.png"); img.file_format = "PNG"; img.save()
    ln.links.new(imgs["basecolor"][1].outputs[0], lb.inputs["Base Color"])
    ln.links.new(imgs["metallic"][1].outputs[0], lb.inputs["Metallic"])
    ln.links.new(imgs["roughness"][1].outputs[0], lb.inputs["Roughness"])
    nm = ln.nodes.new("ShaderNodeNormalMap"); ln.links.new(imgs["normal"][1].outputs[0], nm.inputs["Color"]); ln.links.new(nm.outputs[0], lb.inputs["Normal"])
    st = {"src_tris": tris(hi), "lod0_tris": tris(ob), "size_m": [round(float(x), 2) for x in size],
          "uv_coverage_pct": round(float(valid.mean() * 100), 1), "bake_s": round(time.time() - t0, 1)}
    bpy.data.objects.remove(hi)
    l1 = ob.copy(); l1.data = ob.data.copy(); l1.name = name + "_LOD1"; sc.collection.objects.link(l1)
    d = l1.modifiers.new("dec", "DECIMATE"); d.ratio = 0.27
    bpy.context.view_layer.objects.active = l1; bpy.ops.object.modifier_apply(modifier="dec")
    l1.hide_render = True; l1.hide_set(True); st["lod1_tris"] = tris(l1)
    log(name, st); stats[name] = st
    return ob, imgs




def decal_nodes(ln, bc_node, dec_img, field_col=(0.32, 0.03, 0.04, 1)):
    """Shield decal: field colour where decal_mask (attribute) is set, the arms (Decal UV, CLIP) over it, never on skin."""
    lb = next(n for n in ln.nodes if n.type == "BSDF_PRINCIPLED")
    nuv = ln.nodes.new("ShaderNodeUVMap"); nuv.uv_map = "Decal"
    dec = ln.nodes.new("ShaderNodeTexImage"); dec.image = dec_img; dec.extension = "CLIP"; ln.links.new(nuv.outputs[0], dec.inputs[0])
    attr = ln.nodes.new("ShaderNodeAttribute"); attr.attribute_name = "decal_mask"
    mr = ln.nodes.new("ShaderNodeMapRange"); mr.inputs[1].default_value = 0.45; mr.inputs[2].default_value = 0.8
    ln.links.new(attr.outputs["Fac"], mr.inputs[0])
    sep = ln.nodes.new("ShaderNodeSeparateColor"); sep.mode = "HSV"; ln.links.new(bc_node.outputs[0], sep.inputs[0])
    def M(op, a, b):
        n = ln.nodes.new("ShaderNodeMath"); n.operation = op
        for k, x in enumerate((a, b)):
            if isinstance(x, float): n.inputs[k].default_value = x
            else: ln.links.new(x, n.inputs[k])
        return n.outputs[0]
    rng = lambda sock, lo, hi: M("MULTIPLY", M("GREATER_THAN", sock, lo), M("LESS_THAN", sock, hi))
    skin = M("MULTIPLY", M("MULTIPLY", rng(sep.outputs[0], 0.03, 0.10), rng(sep.outputs[1], 0.25, 0.78)), rng(sep.outputs[2], 0.2, 1.01))
    nsk = M("SUBTRACT", 1.0, skin)
    ffac = M("MULTIPLY", mr.outputs[0], nsk)
    fac = M("MULTIPLY", ffac, dec.outputs["Alpha"])
    field = ln.nodes.new("ShaderNodeMix"); field.data_type = "RGBA"; field.inputs[7].default_value = field_col
    ln.links.new(ffac, field.inputs["Factor"]); ln.links.new(bc_node.outputs[0], field.inputs[6])
    mixc = ln.nodes.new("ShaderNodeMix"); mixc.data_type = "RGBA"
    ln.links.new(fac, mixc.inputs["Factor"]); ln.links.new(field.outputs[2], mixc.inputs[6]); ln.links.new(dec.outputs[0], mixc.inputs[7])
    ln.links.new(mixc.outputs[2], lb.inputs["Base Color"])
    return fac, field, mixc


ASTERN = (math.radians(55), 0, math.radians(160)); AHEAD = (math.radians(55), 0, math.radians(-20))
def setup_eevee():
    for m in bpy.data.materials: m.use_backface_culling = False
    sc.render.engine = "BLENDER_EEVEE"
    try: sc.eevee.taa_render_samples = 64
    except Exception: pass
def shot(folder, name, loc, tgt, lens, sun_rot, res=(1600, 1000)):
    cam = sc.camera; SUN = next(o for o in bpy.data.objects if o.type == "LIGHT")
    SUN.rotation_euler = sun_rot; sc.render.resolution_x, sc.render.resolution_y = res
    cam.location = loc; cam.data.lens = lens; cam.data.clip_start = 0.05
    cam.rotation_euler = (Vector(tgt) - Vector(loc)).to_track_quat("-Z", "Y").to_euler()
    sc.render.filepath = os.path.join(folder, name + ".png"); bpy.ops.render.render(write_still=True); log("render", name)
