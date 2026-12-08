"""Trace the sections of a ship's body plan (lines drawing) into half-breadth tables.

python trace_body_plan.py <config.json>

A body plan draws every station's section as a curve: the after body on one side of the centre line, the fore body
on the other. Kit bulkheads (Victory, extract_outlines.py) are filled parts; here they are crossing pen lines, so
each curve is followed as a line: from a seed point both ways, stepping along it and at each step taking the dark
pixels on a small arc ahead that lie closest to the current direction (so a crossing waterline or diagonal is not
taken). Dashed diagonals and lettering are removed first (small connected blobs).

Config (pixels of the source image, origin top-left):
  image, crop [x0, y0, x1, y1], scale (resample factor), threshold, min_blob,
  centre_x, base_y (the rabbet/base line, crop pixels after scaling), m_per_px (after scaling),
  sections: [{"name", "side": "aft"|"fore", "seed": [x, y], "dir": [dx, dy]}],  (crop pixels after scaling)
  out (json), debug (png)
Output: {name: {"side", "pts": [[half_breadth_m, height_m], ...] sorted by height}}
"""
import sys, json, math
from PIL import Image, ImageDraw
Image.MAX_IMAGE_PIXELS = None

cfg = json.load(open(sys.argv[1], encoding="utf-8"))
src = Image.open(cfg["image"]).convert("L")
x0, y0, x1, y1 = cfg["crop"]
sc = cfg.get("scale", 0.5)
img = src.crop((x0, y0, x1, y1))
img = img.resize((int(img.width * sc), int(img.height * sc)), Image.BOX)
W, H = img.size
px = img.load()
thr = cfg.get("threshold", 160)
dark = bytearray(W * H)
for y in range(H):
    for x in range(W):
        if px[x, y] < thr: dark[y * W + x] = 1

# drop small blobs (dashes of the diagonals, numbers)
min_blob = cfg.get("min_blob", 120)
seen = bytearray(W * H)
for i in range(W * H):
    if dark[i] and not seen[i]:
        comp = [i]; seen[i] = 1; k = 0
        while k < len(comp):
            j = comp[k]; k += 1
            jx, jy = j % W, j // W
            for dx in (-1, 0, 1):
                for dy in (-1, 0, 1):
                    nx, ny = jx + dx, jy + dy
                    if 0 <= nx < W and 0 <= ny < H:
                        n = ny * W + nx
                        if dark[n] and not seen[n]:
                            seen[n] = 1; comp.append(n)
        if len(comp) < min_blob:
            for j in comp: dark[j] = 0

def is_dark(x, y):
    xi, yi = int(round(x)), int(round(y))
    return 0 <= xi < W and 0 <= yi < H and dark[yi * W + xi]

for yy in cfg.get("probe_rows", []):                    # list the line crossings of a row (to pick seeds)
    xs = [x for x in range(1, W) if dark[yy * W + x] and not dark[yy * W + x - 1]]
    print("row", yy, "left", [x for x in xs if x < cfg["centre_x"]], "right", [x for x in xs if x > cfg["centre_x"]])
R = cfg.get("step", 5)
CX = cfg["centre_x"]; BY = cfg["base_y"]
def follow(p, d, stop):
    pts = [p]; gap = 0
    for it in range(4000):
        a0 = math.atan2(d[1], d[0])
        hits = []
        for k in range(-24, 25) if it > 1 else range(-40, 41):
            a = a0 + math.radians(k * 3)
            hits.append((k, is_dark(p[0] + R * math.cos(a), p[1] + R * math.sin(a))))
        # the dark sample nearest straight ahead, centred on its own stroke (at most +-4 samples wide, so a line
        # crossing ours does not drag the centre sideways)
        TURN = cfg.get("max_turn_steps", 8) if it > 1 else 40
        dk = {k for k, h in hits if h}
        cand = sorted((k for k in dk if abs(k) <= TURN), key=abs)
        runs = []
        if cand:
            k0 = cand[0]; lo = hi = k0
            while lo - 1 in dk and k0 - lo < 4: lo -= 1
            while hi + 1 in dk and hi - k0 < 4: hi += 1
            runs = [[lo, hi]]
        if runs:
            r = min(runs, key=lambda r: abs((r[0] + r[1]) / 2))
            a = a0 + math.radians(3 * (r[0] + r[1]) / 2)
            nd = (math.cos(a), math.sin(a)); gap = 0
        else:
            nd = d; gap += 1
            if gap > cfg.get("max_gap", 4): break
        p = (p[0] + R * nd[0], p[1] + R * nd[1])
        d = nd if it <= 1 else (0.55 * d[0] + 0.45 * nd[0], 0.55 * d[1] + 0.45 * nd[1])
        n = math.hypot(*d); d = (d[0] / n, d[1] / n)
        if stop(p): break
        if gap == 0: pts.append(p)
    return pts

out = {}; dbg = Image.new("RGB", (W, H), "white"); dd = ImageDraw.Draw(dbg)
for y in range(H):
    for x in range(W):
        if dark[y * W + x]: dbg.putpixel((x, y), (170, 170, 170))
cols = [(220, 30, 30), (30, 150, 30), (30, 60, 220), (200, 120, 0), (150, 0, 150), (0, 150, 150)]
ytop = cfg.get("top_y", 0)
for i, s in enumerate(cfg["sections"]):
    side = 1 if s["side"] == "fore" else -1
    def stop(p, side=side):
        return side * (p[0] - CX) < cfg.get("centre_gap", 8) or p[1] > BY + 3 or p[1] < ytop or not (0 < p[0] < W)
    pts = []
    for sd in s.get("seeds", [s.get("seed")]):          # several seeds: pieces of one curve (broken pen line)
        seed = tuple(sd[:2]); d = tuple(s.get("dir", (0, -1)))
        up = follow(seed, d, stop)
        down = follow(seed, (-d[0], -d[1]), stop)
        piece = list(reversed(down)) + up[1:]
        pts += piece
        dd.line(piece, fill=cols[i % len(cols)], width=2)
    m = cfg["m_per_px"]
    # the scan is skewed: the centre line is x = cx(y), the waterlines rise by wl_slope px per px to the right
    def cx(y): return CX + cfg.get("centre_lean", 0.0) * (BY - y)
    WS = cfg.get("wl_slope", 0.0); Z0 = cfg.get("z_offset", 0.0)
    keep = cfg.get("clip", {}).get(s["name"])               # [z_min, z_max, hb_max] (m) to drop strays
    tab = []
    for x, y in pts:
        hb_, z_ = abs(x - cx(y)) * m, (BY - y + WS * (x - CX)) * m + Z0
        if keep and not (keep[0] <= z_ <= keep[1] and hb_ <= keep[2]): continue
        tab.append([round(hb_, 3), round(z_, 3)])
    tab.sort(key=lambda t: t[1])
    seed = tuple(s.get("seeds", [s.get("seed")])[0][:2])
    out[s["name"]] = {"side": s["side"], "pts": tab}
    c = cols[i % len(cols)]
    dd.text((seed[0] + 4, seed[1] - 12), s["name"], fill=c)
    print(f"{s['name']:>6} {s['side']}: {len(pts)} pts, z {tab[0][1]:.2f}..{tab[-1][1]:.2f} m, max hb {max(t[0] for t in tab):.2f} m")
dd.line([(CX, 0), (CX, H)], fill=(0, 0, 0)); dd.line([(0, BY), (W, BY)], fill=(0, 0, 0))
dbg.save(cfg["debug"])
json.dump(out, open(cfg["out"], "w"), indent=0)
print("saved", cfg["out"])
