"""Turn traced body-plan sections + a sheer-plan profile into the outlines file build_ship.py reads.

python sections_to_outlines.py <config.json>

build_ship.py was written for kit bulkheads: per station, rows of a filled part ({y: [x_left, x_right]} in sheet
pixels, `scale_bulkhead` m/px, bottom row = keel bottom) and the keel piece ({"rows", "cols"} in keel pixels).
A lines drawing gives curves instead (trace_body_plan.py -> {name: {"pts": [[half_breadth, z], ...]}}); this writes
them as 1 cm rows (scale_bulkhead = 0.01), and the stem/keel profile from the sheer plan image.

Config:
  sections: traced json; stations: {name: source name} (a station may reuse a curve, e.g. "2-1" drawn once)
  keel_image: sheer plan in keel pixels (bow left), keel_bottom_px, rows_from_y,
  stem_threshold, stem_seed [x, y] (a point on the stem's fore edge), back_px (stern post), head_top_y
  out
"""
import sys, json
from PIL import Image

cfg = json.load(open(sys.argv[1], encoding="utf-8"))
sec = json.load(open(cfg["sections"], encoding="utf-8"))
out = {}

def clean(pts, step=0.02):
    """Median half-breadth per height bin, then a running median against stray jumps."""
    bins = {}
    for hb, z in pts:
        bins.setdefault(round(z / step), []).append(hb)
    zs = sorted(bins)
    hb = [sorted(bins[k])[len(bins[k]) // 2] for k in zs]
    sm = []
    for i in range(len(hb)):
        w = sorted(hb[max(0, i - 4): i + 5]); sm.append(w[len(w) // 2])
    return [(k * step, h) for k, h in zip(zs, sm)]

def interp_hb(pts, z):
    if z <= pts[0][0]: return pts[0][1]
    if z >= pts[-1][0]: return pts[-1][1]
    for (za, ha), (zb_, hb_) in zip(pts, pts[1:]):
        if za <= z <= zb_: return ha if zb_ == za else ha + (hb_ - ha) * (z - za) / (zb_ - za)

for st, src in cfg["stations"].items():
    if isinstance(src, list):
        # a curve the tracer lost (ran onto the plan's frame): the mean of its neighbours
        cs = [clean(sec[n]["pts"]) for n in src]
        z0 = max(c[0][0] for c in cs); z1 = min(c[-1][0] for c in cs)
        pts = [(z0 + i * 0.02, sum(interp_hb(c, z0 + i * 0.02) for c in cs) / len(cs)) for i in range(int((z1 - z0) / 0.02) + 1)]
        src = "+".join(src)
    else:
        pts = clean(sec[src]["pts"])
    z0, z1 = pts[0][0], pts[-1][0]
    rows = {}
    zc = int(round(z0 * 100))
    k = 0
    while zc <= int(z1 * 100):
        z = zc / 100
        while k + 1 < len(pts) and pts[k + 1][0] < z: k += 1
        (za, ha), (zb_, hb_) = pts[k], pts[min(k + 1, len(pts) - 1)]
        h = ha if zb_ == za else ha + (hb_ - ha) * (z - za) / (zb_ - za)
        hcm = int(round(max(0.02, h) * 100))
        rows[str(10000 - zc)] = [5000 - hcm, 5000 + hcm]
        zc += 1
    # below the lowest traced point (the rabbet) down to the keel bottom: the keel's own width
    for zc in range(0, int(round(z0 * 100))):
        rows[str(10000 - zc)] = [5000 - 15, 5000 + 15]
    out[st] = {"rows": rows, "cols": {}, "source": src}
    print(f"{st} <- {src}: z 0..{z1:.2f} m, max hb {max(h for _, h in pts):.2f} m")

# stem / keel profile from the sheer plan (keel pixels, bow left)
im = Image.open(cfg["keel_image"]).convert("L"); px = im.load(); W, H = im.size
KB = cfg["keel_bottom_px"]; thr = cfg.get("stem_threshold", 150)
def follow_rows(seed, y_end, step):
    """Follow a pen line row by row: in each row the dark pixel nearest to where the line is heading
    (a waterline crossing it is one long run: skipped, the line is carried on straight)."""
    x, y = seed; slope = 0.0; pts = {y: x}
    while y != y_end:
        y += step
        pred = x + slope
        cands = [xx for xx in range(int(pred) - 7, int(pred) + 8)
                 if 0 <= xx < W and px[xx, y] < thr and not all(px[min(W - 1, xx + d), y] < thr for d in (4, 8, 12))]
        if cands:
            nx = min(cands, key=lambda c: abs(c - pred))
            slope = 0.7 * slope + 0.3 * (nx - x); x = nx
        else:
            x = pred
        pts[y] = int(round(x))
    return pts
seed = cfg["stem_seed"]
front = follow_rows(seed, cfg["rows_from_y"], -1)
front.update(follow_rows(seed, KB, 1))
krows = {y: [x, cfg["back_px"]] for y, x in front.items()}
kcols = {}
top_y = cfg["head_top_y"]
for col in range(min(v[0] for v in krows.values()), cfg["back_px"] + 1):
    ys_ = [y for y, v in krows.items() if v[0] <= col]
    if ys_: kcols[col] = [max(min(ys_), top_y), max(ys_)]
out["KEEL"] = {"rows": {str(k): v for k, v in krows.items()}, "cols": {str(k): v for k, v in kcols.items()}}
print(f"KEEL rows {min(krows)}..{max(krows)}  front at keel {krows[max(krows)][0]}  at WL row {krows.get(cfg.get('wl_row', 0), ['?'])[0]}")
json.dump(out, open(cfg["out"], "w"), indent=0)
print("saved", cfg["out"])
