"""Side view of the built model over the plans, in the level-keel frame of the generator (issue #105, shape check).

1) Blender:  blender -b <ship.blend> -P overlay_shape.py -- render <out_dir> <WL> <drag_deg>
   orthographic side view (port side, bow left), keel px X0..X1 and z Z0..Z1 m above the keel bottom, RES m/px;
   a model built with drag (shape.waterline) is turned back to a level keel first.
2) python overlay_shape.py overlay <out_dir>
   sheet 2 (1765 profile) and sheet 1 (rigged profile 1765) warped into the same frame (measure_shapes.py's frame:
   z = draught(x) + (WL_1765(x) - y) * M), their ink in red over side_ortho.png -> ov_s2.png, ov_s1.png; the
   measured lines of shape_measured.json in cyan -> ov_lines.png.
"""
import sys, os, math
X0, X1, Z0, Z1, RES, SK = -80.0, 1280.0, -1.0, 53.0, 0.02059, 0.04118
W, H = int((X1 - X0) * SK / RES), int((Z1 - Z0) / RES)
mode = sys.argv[sys.argv.index("--") + 1] if "--" in sys.argv else sys.argv[1]

if mode == "render":
    import bpy
    from mathutils import Matrix
    a = sys.argv[sys.argv.index("--") + 1:]
    out, WL, drag = a[1], float(a[2]), math.radians(float(a[3]))
    os.makedirs(out, exist_ok=True)
    root = next(o for o in bpy.data.objects if o.type == "EMPTY" and o.parent is None and o.children)
    if drag:
        R = Matrix.Rotation(drag, 4, "X")
        for ob in list(bpy.data.objects):
            if ob is root or (ob.parent is not None and ob.parent is not root): continue
            ob.matrix_basis = R @ ob.matrix_basis
    bpy.context.view_layer.update()
    x_mid = 304.4 - bpy.data.objects["Mast_Fore"].matrix_world.translation.y / SK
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
    cam.data.type = "ORTHO"; cam.data.ortho_scale = W * RES; cam.data.clip_end = 600
    cy = ((X0 + X1) / 2 - x_mid) * SK; cz = (Z0 + Z1) / 2 - WL
    cam.location = (250, cy, cz); cam.rotation_euler = (math.pi / 2, 0, math.pi / 2)
    sc.render.filepath = os.path.join(out, "side_ortho.png"); bpy.ops.render.render(write_still=True)
    print(f"[overlay] x_mid {x_mid:.1f} WL {WL} drag {math.degrees(drag):.2f} -> {out}")
    sys.exit(0)

# ---------------------------------------------------------------- overlay (plain python)
import json
import numpy as np
from PIL import Image, ImageDraw
Image.MAX_IMAGE_PIXELS = None
HERE = os.path.dirname(os.path.abspath(__file__))
M = 0.004572; F = M / 0.04118
# the frame of measure_shapes.py (re-fitted here: the keel and WL lines of sheet 2)


def load_frame():
    src = open(os.path.join(HERE, "measure_shapes.py"), encoding="utf-8").read()
    head = src.split("R = {\"ship\"")[0]          # helpers and frame fits only, not the measuring
    g = {"__file__": os.path.join(HERE, "measure_shapes.py"), "__name__": "frame"}
    exec(compile(head, "measure_shapes_head", "exec"), g)
    return g


def main(out):
    g = load_frame()
    wl65, draught = g["wl65"], g["draught"]
    S2 = np.array(Image.open(os.path.join(HERE, "..", "Plans", "HMS AJAX 02.tif")))
    S1 = np.array(Image.open(os.path.join(HERE, "..", "Plans", "HMS AJAX 01.tif")))
    # output pixel -> keel px, z -> sheet 2 1765 (x2, y2); sheet 1 from s2 by the registration of measure_shapes.py
    xs_k = X0 + (np.arange(W) + 0.5) * RES / SK
    zs = Z1 - (np.arange(H) + 0.5) * RES
    x2 = 12195 - xs_k / F
    dr = np.array([draught(x) for x in x2]); wl = np.array([wl65(x) for x in x2])
    X2 = np.broadcast_to(x2, (H, W)); Y2 = wl[None, :] - (zs[:, None] - dr[None, :]) / M
    def sample(S, X, Y):
        xi = np.clip(np.round(X).astype(int), 0, S.shape[1] - 1); yi = np.clip(np.round(Y).astype(int), 0, S.shape[0] - 1)
        v = S[yi, xi]
        return v
    ink2 = ~sample(S2, X2, Y2)                       # 1-bit tif: True = white -> ink = False
    X1s = 1904 + (X2 - 1100) * 1.003; Y1s = 9628 + (Y2 - 700) * 1.003
    ink1 = ~sample(S1, X1s, Y1s)
    # keep sheet 2 to its 1765 profile (the hull, above the keel, under ~13 m)
    ink2 &= (zs[:, None] < 13.5) & (zs[:, None] > -0.3)
    r = Image.open(os.path.join(out, "side_ortho.png")).convert("RGBA")
    bg = Image.new("RGBA", r.size, (255, 255, 255, 255)); bg.alpha_composite(r)
    base = np.asarray(bg.convert("RGB")).astype(float) * 0.7 + 255 * 0.3
    for name, ink in (("ov_s2.png", ink2), ("ov_s1.png", ink1)):
        a = base.copy(); a[ink] = [230, 0, 0]
        Image.fromarray(a.astype(np.uint8)).save(os.path.join(out, name))
    # measured lines (cyan) over the model
    SM = json.load(open(os.path.join(HERE, "shape_measured.json"), encoding="utf-8"))
    im = Image.fromarray(base.astype(np.uint8)); dr_ = ImageDraw.Draw(im)
    def P(px, z): return ((px - X0) * SK / RES, (Z1 - z) / RES)
    def line(pts, col=(0, 200, 230)):
        q = [P(p[0], p[1]) for p in sorted(pts)]
        if len(q) > 1: dr_.line(q, fill=col, width=3)
    sh = SM["sheer"]
    for k in ("bulwark_cap_qd", "bulwark_cap_fc", "waist_planksheer", "upper_deck", "gun_deck"):
        line(sh[k]["v"])
    for w_ in sh["wales"]: line(w_["top"]["v"]); line(w_["bottom"]["v"])
    for b in sh["paint_bands"]: line(b["bottom"]["v"])
    wlm = SM["waterline"]; line([[wlm["x_fwd_px"], wlm["z_fwd"]["v"]], [wlm["x_aft_px"], wlm["z_aft"]["v"]]], (0, 90, 255))
    for row in SM["sheer"]["port_sills"].values(): line(row["v"], (255, 140, 0))
    for nm, m in SM["masts"].items():
        for y in m["yards"]:
            if y["z"]["v"] is None: continue
            L = y["len"]["v"] / 2 / SK
            line([[m["x_px"]["v"] - L / 3, y["z"]["v"]], [m["x_px"]["v"] + L / 3, y["z"]["v"]]], (255, 0, 200))
    im.save(os.path.join(out, "ov_lines.png"))
    print("[overlay] written", out)


if __name__ == "__main__" and mode == "overlay":
    main(os.path.abspath(sys.argv[2]))
