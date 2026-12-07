"""Extract part outlines from scanned kit plans (run inside Blender: numpy + image loading).

blender -b --factory-startup -P extract_outlines.py -- <config.json>

Config: {"parts": [{"name", "image", "seed": [x, y], "window": r}], "out": "path.json",
         "debug": "dir"}  -- coordinates in image pixels (origin top-left).
For every part: flood-fill the white interior containing the seed (bounded by dark plan lines),
then output, per row, the leftmost/rightmost interior pixel, and per column top/bottom.
"""
import bpy, sys, json, os
import numpy as np

args = sys.argv[sys.argv.index("--") + 1:]
cfg = json.load(open(args[0], encoding="utf-8"))
base = os.path.dirname(os.path.abspath(args[0]))

_cache = {}
def load_gray(path):
    if path not in _cache:
        img = bpy.data.images.load(path)
        w, h = img.size
        px = np.empty(w * h * 4, dtype=np.float32)
        img.pixels.foreach_get(px)
        g = px.reshape(h, w, 4)[::-1, :, :3].mean(axis=2)  # top-left origin
        _cache[path] = g
    return _cache[path]

def flood(free, seed):
    reg = np.zeros_like(free)
    reg[seed[1], seed[0]] = True
    for _ in range(5000):
        grow = reg.copy()
        grow[1:, :] |= reg[:-1, :]
        grow[:-1, :] |= reg[1:, :]
        grow[:, 1:] |= reg[:, :-1]
        grow[:, :-1] |= reg[:, 1:]
        grow &= free
        if (grow == reg).all():
            break
        reg = grow
    return reg

def dilate(m, n):
    for _ in range(n):
        d = m.copy()
        d[1:, :] |= m[:-1, :]; d[:-1, :] |= m[1:, :]
        d[:, 1:] |= m[:, :-1]; d[:, :-1] |= m[:, 1:]
        m = d
    return m

out = {}
for p in cfg["parts"]:
    g = load_gray(os.path.join(base, p["image"]))
    H, W = g.shape
    sx, sy = p["seed"]
    r = p.get("window", 400)
    x0, y0 = max(0, sx - r), max(0, sy - r)
    x1, y1 = min(W, sx + r), min(H, sy + r)
    result = None
    for thr, grow in [(t, gr) for gr in (0, 1, 2) for t in (p.get("threshold", 0.88), 0.94)]:
        dark = g[y0:y1, x0:x1] < thr
        free = ~dilate(dark, grow)
        seed = (sx - x0, sy - y0)
        if not free[seed[1], seed[0]]:
            # move seed to nearest free pixel to the left
            xs = np.where(free[seed[1], :seed[0]])[0]
            seed = (int(xs[-1]), seed[1])
        reg = flood(free, seed)
        touches = reg[0, :].any() or reg[-1, :].any() or reg[:, 0].any() or reg[:, -1].any()
        result = (reg, grow, touches)
        if not touches:
            break
    reg, grow, touches = result
    if p.get("solid", True) and not touches:
        # The part is everything enclosed by its outer contour: inner lines (deck marks, cut-outs)
        # must not split it. Background = free pixels reachable from the window border.
        bg = np.zeros_like(free)
        bg[0, :] = free[0, :]; bg[-1, :] = free[-1, :]; bg[:, 0] = free[:, 0]; bg[:, -1] = free[:, -1]
        for _ in range(5000):
            g2 = bg.copy()
            g2[1:, :] |= bg[:-1, :]; g2[:-1, :] |= bg[1:, :]; g2[:, 1:] |= bg[:, :-1]; g2[:, :-1] |= bg[:, 1:]
            g2 &= free
            if (g2 == bg).all():
                break
            bg = g2
        reg = flood(~bg, seed)
    # undo the dilation: the outline sits in the middle of the line
    rows = {}
    for yy in np.where(reg.any(axis=1))[0]:
        xs = np.where(reg[yy])[0]
        rows[int(yy + y0)] = [int(xs[0] + x0 - grow), int(xs[-1] + x0 + grow)]
    cols = {}
    for xx in np.where(reg.any(axis=0))[0]:
        ys = np.where(reg[:, xx])[0]
        cols[int(xx + x0)] = [int(ys[0] + y0 - grow), int(ys[-1] + y0 + grow)]
    out[p["name"]] = {"rows": rows, "cols": cols, "leak": bool(touches), "grow": grow,
                      "area": int(reg.sum())}
    print(f"{p['name']}: area={reg.sum()} grow={grow} leak={touches} "
          f"bbox x[{min(cols)}..{max(cols)}] y[{min(rows)}..{max(rows)}]")
    if cfg.get("debug"):
        dbg = np.stack([g[y0:y1, x0:x1]] * 3, axis=2)
        dbg[reg] = dbg[reg] * 0.5 + np.array([0.0, 0.5, 0.0])
        hh, ww = dbg.shape[:2]
        im = bpy.data.images.new("dbg_" + p["name"], ww, hh)
        rgba = np.concatenate([dbg, np.ones((hh, ww, 1))], axis=2)[::-1].astype(np.float32)
        im.pixels.foreach_set(rgba.ravel())
        os.makedirs(cfg["debug"], exist_ok=True)
        im.filepath_raw = os.path.join(cfg["debug"], p["name"] + ".png")
        im.file_format = "PNG"
        im.save()

json.dump(out, open(cfg["out"], "w"), indent=0)
print("saved", cfg["out"])
