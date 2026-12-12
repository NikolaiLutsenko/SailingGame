"""HMS Victory: side view of the built model over the plans (issue #105 shape check), after HMS_Ajax/Data/overlay_shape.py.

1) Blender:  blender -b <ship.blend> -P overlay_shape.py -- render <out_dir> <drag_deg> <fore mast keel px>
   orthographic side view (port side, bow left) in the level-keel frame: keel px X0..X1, z Z0..Z1 m over the keel bottom.
2) python overlay_shape.py overlay <out_dir>
   sheet 4 (Table03) side view warped into the same frame (registration of shape_measured.json: tif y = px * 6.546 + 182,
   tif x = z / 0.006291 + 203) in red over side_ortho.png -> ov_hull.png (whole ship) and ov_hull_bow/mid/stern.png;
   the measured rig points (tops, caps, crosstrees, trucks, set yards, bowsprit end) in magenta over the model
   -> ov_rig.png.
"""
import sys, os, math
X0, X1, Z0, Z1, RES, SK = -60.0, 1700.0, -1.0, 72.0, 0.03, 0.04118
W, H = int((X1 - X0) * SK / RES), int((Z1 - Z0) / RES)
mode = sys.argv[sys.argv.index("--") + 1] if "--" in sys.argv else sys.argv[1]

if mode == "render":
    import bpy
    from mathutils import Matrix
    a = sys.argv[sys.argv.index("--") + 1:]
    out, drag, fore_px = a[1], math.radians(float(a[2])), float(a[3])
    os.makedirs(out, exist_ok=True)
    root = next(o for o in bpy.data.objects if o.type == "EMPTY" and o.parent is None and o.children)
    if drag:
        R = Matrix.Rotation(drag, 4, "X")
        for ob in list(bpy.data.objects):
            if ob is root or (ob.parent is not None and ob.parent is not root): continue
            ob.matrix_basis = R @ ob.matrix_basis
    bpy.context.view_layer.update()
    mf = bpy.data.objects["Mast_Fore"].matrix_world.translation
    x_mid = fore_px - mf.y / SK
    WLz = None
    for ob in list(bpy.data.objects):
        if ob.type in ("CAMERA", "LIGHT") or ob.name == "Sea": bpy.data.objects.remove(ob)
    # the waterline height: Mast_Fore's origin is at the deck (z_deck - WL); read WL from the custom prop if any
    WLz = float(a[4]) if len(a) > 4 else 5.945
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
    cy = ((X0 + X1) / 2 - x_mid) * SK; cz = (Z0 + Z1) / 2 - WLz
    cam.location = (250, cy, cz); cam.rotation_euler = (math.pi / 2, 0, math.pi / 2)
    sc.render.filepath = os.path.join(out, "side_ortho.png"); bpy.ops.render.render(write_still=True)
    print(f"[overlay] x_mid {x_mid:.1f} WL {WLz} drag {math.degrees(drag):.2f} -> {out}")
    sys.exit(0)

import json
import numpy as np
from PIL import Image, ImageDraw
Image.MAX_IMAGE_PIXELS = None
HERE = os.path.dirname(os.path.abspath(__file__))


def main(out):
    T = np.array(Image.open(os.path.join(HERE, "..", "Plans", "Table03.tif")))   # 1-bit: True = white
    xs_k = X0 + (np.arange(W) + 0.5) * RES / SK
    zs = Z1 - (np.arange(H) + 0.5) * RES
    ty = np.clip(np.round(xs_k * 6.546 + 182).astype(int), 0, T.shape[0] - 1)
    tx = np.round(zs / 0.006291 + 203).astype(int)
    ok = (tx >= 0) & (tx < 3300)
    txc = np.clip(tx, 0, T.shape[1] - 1)
    ink = ~T[ty[None, :], txc[:, None]]
    ink &= ok[:, None]
    r = Image.open(os.path.join(out, "side_ortho.png")).convert("RGBA")
    bg = Image.new("RGBA", r.size, (255, 255, 255, 255)); bg.alpha_composite(r)
    base = np.asarray(bg.convert("RGB")).astype(float) * 0.65 + 255 * 0.35
    a = base.copy(); a[ink] = [230, 0, 0]
    im = Image.fromarray(a.astype(np.uint8))
    # the model's waterline (build_params shape.waterline: the historical draft since 2026-12-12) in blue, the plan's
    # dash line (copper line) in cyan
    BP = json.load(open(os.path.join(HERE, "build_params.json"), encoding="utf-8"))
    wlb = BP.get("shape", {}).get("waterline")
    if wlb:
        d0 = ImageDraw.Draw(im)
        def P0(px, z): return ((px - X0) * SK / RES, (Z1 - z) / RES)
        d0.line([P0(*wlb["fwd"]), P0(*wlb["aft"])], fill=(0, 70, 255), width=3)
        SM0 = json.load(open(os.path.join(HERE, "shape_measured.json"), encoding="utf-8"))["waterline"]
        V0 = lambda o: o["v"] if isinstance(o, dict) else o
        d0.line([P0(V0(SM0["x_fwd_px"]), V0(SM0["z_fwd"])), P0(V0(SM0["x_aft_px"]), V0(SM0["z_aft"]))],
                fill=(0, 200, 220), width=2)
    hz = int((Z1 - 21.0) / RES)                     # the hull band (z -1..21 m)
    hull = im.crop((0, hz, W, H))
    hull.save(os.path.join(out, "ov_hull.png"))
    hw = hull.width
    for nm, (u0, u1) in (("bow", (0, 0.36)), ("mid", (0.32, 0.68)), ("stern", (0.64, 1.0))):
        hull.crop((int(u0 * hw), 0, int(u1 * hw), hull.height)).save(os.path.join(out, f"ov_hull_{nm}.png"))
    # rig: measured points over the model
    SM = json.load(open(os.path.join(HERE, "shape_measured.json"), encoding="utf-8"))
    im2 = Image.fromarray(base.astype(np.uint8)); d = ImageDraw.Draw(im2)
    def P(px, z): return ((px - X0) * SK / RES, (Z1 - z) / RES)
    def tick(px, z, half_m=1.5, col=(230, 0, 200)):
        a_, b_ = P(px - half_m / SK, z), P(px + half_m / SK, z); d.line([a_, b_], fill=col, width=4)
    def V(o): return o["v"] if isinstance(o, dict) and "v" in o else o
    for nm, m in SM["masts"].items():
        x = V(m["x_px"])
        for k in ("lower_cap_z", "topmast_cap_z", "truck_z"):
            if k in m and V(m[k]) is not None: tick(x, V(m[k]), 1.2, (0, 160, 230))
        for k in ("top_platform", "crosstrees"):
            if V(m[k]["z"]) is not None: tick(x, V(m[k]["z"]), 2.0, (255, 140, 0))
        for y in m["yards"]:
            if V(y["z"]) is not None: tick(x, V(y["z"]), V(y["len"]) / 2, (230, 0, 200))
    oe = V(SM["bowsprit"]["outer_end"]); en = V(SM["bowsprit"]["heel"])
    d.line([P(*en), P(*oe)], fill=(230, 0, 200), width=3)
    wl = SM["waterline"]
    d.line([P(V(wl["x_fwd_px"]), V(wl["z_fwd"])), P(V(wl["x_aft_px"]), V(wl["z_aft"]))], fill=(0, 90, 255), width=3)
    im2.save(os.path.join(out, "ov_rig.png"))
    print("[overlay] written", out)


if __name__ == "__main__" and mode == "overlay":
    main(os.path.abspath(sys.argv[2]))
