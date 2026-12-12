"""Bon Homme Richard: side view of the built model over sheet 1 (1.tif), issue #105 shape check.

1) Blender:  blender -b <ship.blend> -P overlay_shape.py -- render <out_dir> [build_params.json of that .blend]
   orthographic side view (port side, bow left) in the plan's own frame: keel px X0..X1, z Z0..Z1 m above the keel
   bottom, RES = 0.0225 m/px (the TIF's scale, so the plan is sampled 1:1). A model built with drag is turned back.
2) python overlay_shape.py overlay <out_dir>
   sheet 1 ink in red over side_ortho.png -> ov_s1.png (+ ov_hull.png: the hull, ov_rig.png: half size), the
   measured lines of shape_measured.json over the model -> ov_lines.png.
Frame (measure_lib.py): X_full = keel px / K + 1110, Y_full = 2645 - z / 0.0225.
"""
import sys, os, math, json
X0, X1, Z0, Z1, RES, SK = -600.0, 1420.0, -1.0, 61.0, 0.0225, 0.04118
W, H = int((X1 - X0) * SK / RES), int((Z1 - Z0) / RES)
HERE = os.path.dirname(os.path.abspath(__file__))
args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
mode = args[0]

if mode == "render":
    import bpy
    from mathutils import Matrix
    out = os.path.abspath(args[1]); os.makedirs(out, exist_ok=True)
    BP = json.load(open(args[2] if len(args) > 2 else os.path.join(HERE, "build_params.json"), encoding="utf-8"))   # (3rd arg: the params the .blend was built from)
    WL = BP["waterline_z"]; wl_ = (BP.get("shape") or {}).get("waterline")
    fore_px = BP["masts"]["Fore"]["x_px"]
    root = next(o for o in bpy.data.objects if o.type == "EMPTY" and o.parent is None and o.children)
    if wl_ and abs(wl_["aft"][1] - wl_["fwd"][1]) > 1e-4:
        (xf, zf), (xa, za) = wl_["fwd"], wl_["aft"]
        drag = math.atan2(za - zf, (xa - xf) * SK)
        WL = zf + (za - zf) * 0.5
        R = Matrix.Rotation(drag, 4, "X")
        for ob in list(bpy.data.objects):
            if ob is root or (ob.parent is not None and ob.parent is not root): continue
            ob.matrix_basis = R @ ob.matrix_basis
    bpy.context.view_layer.update()
    x_mid = fore_px - bpy.data.objects["Mast_Fore"].matrix_world.translation.y / SK
    for ob in list(bpy.data.objects):
        if ob.type in ("CAMERA", "LIGHT") or ob.name == "Sea": bpy.data.objects.remove(ob)
    sc = bpy.context.scene
    for m in bpy.data.materials: m.use_backface_culling = True
    sc.render.engine = "BLENDER_EEVEE"
    sc.render.resolution_x, sc.render.resolution_y = W, H
    sc.render.film_transparent = True
    w = bpy.data.worlds.new("W"); sc.world = w; w.use_nodes = True
    w.node_tree.nodes["Background"].inputs["Strength"].default_value = 1.0
    sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN")); sun.data.energy = 3.5
    sun.rotation_euler = (math.radians(40), math.radians(30), math.radians(80)); sc.collection.objects.link(sun)
    cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam")); sc.collection.objects.link(cam); sc.camera = cam
    cam.data.type = "ORTHO"; cam.data.ortho_scale = max(W, H) * RES; cam.data.clip_end = 600
    cy = ((X0 + X1) / 2 - x_mid) * SK; cz = (Z0 + Z1) / 2 - WL
    cam.location = (250, cy, cz); cam.rotation_euler = (math.pi / 2, 0, math.pi / 2)
    sc.render.filepath = os.path.join(out, "side_ortho.png"); bpy.ops.render.render(write_still=True)
    print(f"[overlay] x_mid {x_mid:.1f} WL {WL} -> {out}")
    sys.exit(0)

# ---------------------------------------------------------------- overlay (plain python)
import numpy as np
from PIL import Image, ImageDraw
Image.MAX_IMAGE_PIXELS = None
M_PX = 0.0225; K = M_PX / SK


def main(out):
    S1 = np.asarray(Image.open(os.path.join(HERE, "..", "Plans", "1.tif")).convert("L")) < 128
    xs_k = X0 + (np.arange(W) + 0.5) * RES / SK
    zs = Z1 - (np.arange(H) + 0.5) * RES
    Xf = np.round(xs_k / K + 1110).astype(int); Yf = np.round(2645 - zs / M_PX).astype(int)
    ok = (Xf[None, :] >= 0) & (Xf[None, :] < S1.shape[1]) & (Yf[:, None] >= 0) & (Yf[:, None] < S1.shape[0])
    ink = S1[np.clip(Yf, 0, S1.shape[0] - 1)][:, np.clip(Xf, 0, S1.shape[1] - 1)] & ok
    r = Image.open(os.path.join(out, "side_ortho.png")).convert("RGBA")
    bg = Image.new("RGBA", r.size, (255, 255, 255, 255)); bg.alpha_composite(r)
    base = np.asarray(bg.convert("RGB")).astype(float)
    base = base[:H, :W] * 0.7 + 255 * 0.3
    a = base.copy(); a[ink] = [230, 0, 0]
    im = Image.fromarray(a.astype(np.uint8)); im.save(os.path.join(out, "ov_s1.png"))
    def crop(x0, x1, z0, z1):
        return im.crop((int((x0 - X0) * SK / RES), int((Z1 - z1) / RES), int((x1 - X0) * SK / RES), int((Z1 - z0) / RES)))
    crop(100, 1420, -0.5, 17).save(os.path.join(out, "ov_hull.png"))
    crop(150, 760, 4, 16).save(os.path.join(out, "ov_hull_fwd.png"))
    crop(700, 1420, 4, 16).save(os.path.join(out, "ov_hull_aft.png"))
    im.resize((W // 2, H // 2), Image.LANCZOS).save(os.path.join(out, "ov_rig.png"))
    # measured lines over the model
    SM = json.load(open(os.path.join(HERE, "shape_measured.json"), encoding="utf-8"))
    li = Image.fromarray(base.astype(np.uint8)); d = ImageDraw.Draw(li)
    def P(px, z): return ((px - X0) * SK / RES, (Z1 - z) / RES)
    def line(pts, col=(0, 200, 230), w=3):
        q = [P(p[0], p[1]) for p in sorted(pts)]
        if len(q) > 1: d.line(q, fill=col, width=w)
    sh = SM["sheer"]
    for k in ("rail_open", "rail_cap", "fc_bulwark", "qd_bulwark", "upper_deck", "forecastle_deck", "quarter_deck"):
        line(sh[k]["v"])
    for w_ in sh["wales"]: line(w_["top"]); line(w_["bottom"])
    wl = SM["waterline"]; line([[wl["x_fwd_px"]["v"], wl["z_fwd"]["v"]], [wl["x_aft_px"]["v"], wl["z_aft"]["v"]]], (0, 90, 255))
    for row in sh["port_sills"].values(): line(row["v"], (255, 140, 0))
    for nm, m in SM["masts"].items():
        xm = m["x_px"]["v"]
        for y in m["yards"]:
            L = y["len"]["v"] / 2 / SK
            line([[xm - L, y["z"]["v"]], [xm + L, y["z"]["v"]]], (255, 0, 200))
        for k in ("top_platform_z", "cap_z", "truck_z", "trestletrees_z"):
            if m.get(k) and m[k]["v"]: line([[xm - 40, m[k]["v"]], [xm + 40, m[k]["v"]]], (0, 160, 0))
    la = SM["mizzen_rig"]["lateen_ends"]["v"]; line(la, (255, 0, 200))
    li.save(os.path.join(out, "ov_lines.png"))
    li.resize((W // 2, H // 2), Image.LANCZOS).save(os.path.join(out, "ov_lines_small.png"))
    print("[overlay] written", out)


if __name__ == "__main__" and mode == "overlay":
    main(os.path.abspath(args[1]))
