"""Side view of the built model over the plans, in the level-keel frame of the generator (issue #105, shape check).

1) Blender:  blender -b <ship.blend> -P overlay_shape.py -- render <out_dir> <WL> <drag_deg> <tag>
   orthographic side views (port side, bow left) of two frames: "hull" (keel px -80..1720, z -1..22) and "rig"
   (keel px -700..1720, z -1..78); a model built with trim (shape.waterline) is turned back to a level keel first.
   Writes <tag>_hull.png, <tag>_rig.png.
2) python overlay_shape.py overlay <out_dir> <tag>
   sheet 1 (stcuader.tiff, lines) and sheet 6 (running rigging, Renders/measure/st6_half.png, registered by the
   lower ports: rig_registration.json) mapped into the same frame, their ink in red over the render ->
   <tag>_ov_hull.png, <tag>_ov_rig.png; measured lines of shape_measured.json in colour -> <tag>_ov_lines.png.
"""
import sys, os, math
SK = 0.04118
FRAMES = {"hull": (-80.0, 1720.0, -1.0, 22.0, 0.0125), "rig": (-700.0, 1720.0, -1.0, 78.0, 0.035)}
def size(f):
    X0, X1, Z0, Z1, RES = FRAMES[f]
    return int((X1 - X0) * SK / RES), int((Z1 - Z0) / RES)
args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
mode = args[0]

if mode == "render":
    import bpy
    from mathutils import Matrix
    out, WL, drag, tag = args[1], float(args[2]), math.radians(float(args[3])), args[4]
    os.makedirs(out, exist_ok=True)
    root = next(o for o in bpy.data.objects if o.type == "EMPTY" and o.parent is None and o.children)
    if drag:
        R = Matrix.Rotation(drag, 4, "X")
        for ob in list(bpy.data.objects):
            if ob is root or (ob.parent is not None and ob.parent is not root): continue
            ob.matrix_basis = R @ ob.matrix_basis
    bpy.context.view_layer.update()
    fore_px = float(args[5]) if len(args) > 5 else 349.4
    x_mid = fore_px - bpy.data.objects["Mast_Fore"].matrix_world.translation.y / SK
    for ob in list(bpy.data.objects):
        if ob.type in ("CAMERA", "LIGHT") or ob.name == "Sea": bpy.data.objects.remove(ob)
    sc = bpy.context.scene
    for m in bpy.data.materials: m.use_backface_culling = True
    sc.render.engine = "BLENDER_EEVEE"
    sc.render.film_transparent = True
    w = bpy.data.worlds.new("W"); sc.world = w; w.use_nodes = True
    w.node_tree.nodes["Background"].inputs["Strength"].default_value = 1.0
    sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN")); sun.data.energy = 3.5
    sun.rotation_euler = (math.radians(40), math.radians(30), math.radians(80)); sc.collection.objects.link(sun)
    cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam")); sc.collection.objects.link(cam); sc.camera = cam
    cam.data.type = "ORTHO"; cam.data.clip_end = 600
    for f, (X0, X1, Z0, Z1, RES) in FRAMES.items():
        W, H = size(f)
        sc.render.resolution_x, sc.render.resolution_y = W, H
        cam.data.ortho_scale = W * RES
        cam.location = (250, ((X0 + X1) / 2 - x_mid) * SK, (Z0 + Z1) / 2 - WL)
        cam.rotation_euler = (math.pi / 2, 0, math.pi / 2)
        sc.render.filepath = os.path.join(out, f"{tag}_{f}.png"); bpy.ops.render.render(write_still=True)
    print(f"[overlay] x_mid {x_mid:.1f} WL {WL} drag {math.degrees(drag):.2f} -> {out}")
    sys.exit(0)

# ---------------------------------------------------------------- overlay (plain python)
import json
import numpy as np
from PIL import Image, ImageDraw
Image.MAX_IMAGE_PIXELS = None
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import measure_common as mc

def keel_to_orig(kx, z):
    """Inverse of measure_common.orig_to_keel: (keel px, z) -> stcuader.tiff pixel."""
    cw, ch = mc.CROP[2] - mc.CROP[0], mc.CROP[3] - mc.CROP[1]
    cx, cy = cw / 2, ch / 2
    ky = mc.KEEL_BOTTOM - z / mc.M_PER_KEEL
    xr = (mc.KW - kx) * cw / mc.KW - cx; yr = ky * ch / mc.KH - cy
    a = math.radians(mc.ANG)
    x = xr * np.cos(a) + yr * np.sin(a); y = -xr * np.sin(a) + yr * np.cos(a)
    return x + cx + mc.CROP[0], y + cy + mc.CROP[1]

def keel_to_rig(sheet, kx, z):
    r = json.load(open(os.path.join(mc.OUT, "rig_registration.json")))[sheet]
    ky = mc.KEEL_BOTTOM - z / mc.M_PER_KEEL
    u, v = kx - r["tx"], ky - r["ty"]; a, b = r["a"], r["b"]; d = a * a + b * b
    return (a * u + b * v) / d, (-b * u + a * v) / d

def sample(S, X, Y):
    xi = np.round(X).astype(int); yi = np.round(Y).astype(int)
    ok = (xi >= 0) & (xi < S.shape[1]) & (yi >= 0) & (yi < S.shape[0])
    v = np.zeros(X.shape, bool)
    v[ok] = S[yi[ok], xi[ok]]
    return v

def grid(f):
    X0, X1, Z0, Z1, RES = FRAMES[f]; W, H = size(f)
    xs = X0 + (np.arange(W) + 0.5) * RES / SK; zs = Z1 - (np.arange(H) + 0.5) * RES
    return np.broadcast_to(xs, (H, W)), np.broadcast_to(zs[:, None], (H, W))

def base_img(out, tag, f):
    r = Image.open(os.path.join(out, f"{tag}_{f}.png")).convert("RGBA")
    bg = Image.new("RGBA", r.size, (255, 255, 255, 255)); bg.alpha_composite(r)
    return np.asarray(bg.convert("RGB")).astype(float) * 0.7 + 255 * 0.3

def main(out, tag):
    KX, Z = grid("hull")
    S1 = np.asarray(Image.open(os.path.join(mc.PLANS, "stcuader.tiff")).convert("L")) < 128
    X, Y = keel_to_orig(KX, Z)
    ink = sample(S1, X, Y)
    a = base_img(out, tag, "hull"); a[ink] = [230, 0, 0]
    Image.fromarray(a.astype(np.uint8)).save(os.path.join(out, f"{tag}_ov_hull.png"))
    KX, Z = grid("rig")
    S6 = np.asarray(Image.open(os.path.join(mc.OUT, "st6_half.png")).convert("L")) < 128
    X, Y = keel_to_rig("st6", KX, Z)
    ink = sample(S6, X, Y)
    a = base_img(out, tag, "rig"); a[ink] = [230, 0, 0]
    Image.fromarray(a.astype(np.uint8)).save(os.path.join(out, f"{tag}_ov_rig.png"))
    # measured lines over the hull render
    SM = json.load(open(os.path.join(HERE, "shape_measured.json"), encoding="utf-8"))
    X0, X1, Z0, Z1, RES = FRAMES["hull"]
    im = Image.fromarray(base_img(out, tag, "hull").astype(np.uint8)); dr = ImageDraw.Draw(im)
    def P(px, z): return ((px - X0) * SK / RES, (Z1 - z) / RES)
    def line(pts, col=(0, 200, 230), w=3):
        q = [P(p[0], p[1]) for p in sorted(pts)]
        if len(q) > 1: dr.line(q, fill=col, width=w)
    sh = SM["sheer"]
    for k, v in sh["rail"].items(): line(v["v"])
    line(sh["upper_deck"]["v"], (0, 160, 0))
    for v in sh["decks_all"].values(): line(v["v"], (0, 160, 0), 2)
    for w_ in sh["wales"]["v"]: line(w_["top"], (120, 0, 200)); line(w_["bottom"], (120, 0, 200))
    wl = SM["waterline"]; line([[wl["x_fwd_px"], wl["z_fwd"]["v"]], [wl["x_aft_px"], wl["z_aft"]["v"]]], (0, 90, 255), 4)
    for row in sh["port_sills"].values(): line(row["v"], (255, 140, 0))
    im.save(os.path.join(out, f"{tag}_ov_lines.png"))
    print("[overlay] written", out, tag)

if __name__ == "__main__" and mode == "overlay":
    main(os.path.abspath(args[1]), args[2])
