"""HMS Ajax: kit bulkheads 2-13 off sheet 3 (HMS AJAX 03.tif, 400 dpi, model 1:72 -> 4.572 mm per px).

python -I extract_bulkheads.py <Plans/HMS AJAX 03.tif> <Data/bulkheads_raw.json> <debug dir>
Per bulkhead: flood-fill the white body from seed(s) (dark lines = walls, dilated by 1 px to close gaps), then per
row the leftmost/rightmost filled pixel and the centre line x. Output rows in sheet pixels; the vertical placement
on the keel is done by make_outlines.py.
"""
import sys, json, os
import numpy as np
from PIL import Image, ImageDraw, ImageFilter
Image.MAX_IMAGE_PIXELS = None

SRC, OUT, DBG = sys.argv[1:4]
# name: (seeds, window x0, y0, x1, y1)
PARTS = json.load(open(os.path.join(os.path.dirname(os.path.abspath(OUT)), "bulkhead_seeds.json"), encoding="utf-8"))
im = Image.open(SRC).convert("L")
os.makedirs(DBG, exist_ok=True)
out = {}
for name, spec in PARTS.items():
    x0, y0, x1, y1 = spec["window"]
    win = im.crop((x0, y0, x1, y1)).point(lambda v: 0 if v < 140 else 255)
    win = win.filter(ImageFilter.MinFilter(5))          # thicken the lines by 1 px: no leaks through gaps
    a = np.array(win)
    reg = np.zeros(a.shape, bool)
    for sx, sy in spec["seeds"]:
        w2 = win.copy()
        px, py = sx - x0, sy - y0
        for r in range(0, 200, 2):                     # seed on a line: nearest white pixel
            hit = [(px + dx, py + dy) for dx in range(-r, r + 1, 2) for dy in (-r, r)] + [(px + dx, py + dy) for dy in range(-r, r + 1, 2) for dx in (-r, r)]
            hit = [h for h in hit if a[h[1], h[0]] == 255]
            if hit: px, py = hit[0]; break
        ImageDraw.floodfill(w2, (px, py), 128)
        reg |= np.array(w2) == 128
    touches = reg[0].any() or reg[-1].any() or reg[:, 0].any() or reg[:, -1].any()
    rows = {}
    for yy in np.where(reg.any(axis=1))[0]:
        xs = np.where(reg[yy])[0]
        rows[int(yy + y0)] = [int(xs[0] + x0 - 3), int(xs[-1] + x0 + 3)]   # (-2/+2: back to the middle of the line)
    out[name] = {"rows": rows, "leak": bool(touches), "area": int(reg.sum())}
    ys = sorted(rows)
    print(f"{name}: area {reg.sum()} leak {touches} y {ys[0]}..{ys[-1]} width max {max(r[1]-r[0] for r in rows.values())}")
    dbg = np.stack([a] * 3, axis=2).astype(np.float32)
    dbg[reg] = dbg[reg] * 0.5 + np.array([0, 120, 0])
    Image.fromarray(dbg.astype(np.uint8)).resize(((x1 - x0) // 4, (y1 - y0) // 4)).save(os.path.join(DBG, name + ".png"))
json.dump(out, open(OUT, "w"), indent=0)
