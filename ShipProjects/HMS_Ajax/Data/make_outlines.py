"""HMS Ajax: bulkheads_raw.json (extract_bulkheads.py) + the keel/stem/knee polygon -> outlines_raw.json for
build_ship.py (MECHANICS.md M13.3, kit-with-bulkheads route).

python make_outlines.py   (paths relative to this folder)

Sheet coordinates: s3 = HMS AJAX 03.tif full-res px (backbone section, stern left, bow right), 4.572 mm per px of the
real ship (kit 1:72, 400 dpi). s2 = sheet 2 (1765 profile) px = s3 + (5, 130). Keel px (0.04118 m/px, bow LEFT):
kx = (X0 - s3x) * F, ky = KB - (KEEL_Y - s3y) * F.
Bulkheads: each one is lifted so that its top (centre of the beam) sits under the upper deck (ponte di coperta) at
its station on the backbone; below its tip the rows go on down to the keel bottom as the keel/deadwood (half-width
DEAD_HB m before the planking is added by build_ship).
"""
import json
import numpy as np, os
HERE = os.path.dirname(os.path.abspath(__file__))
M_PX = 0.004572                  # m per sheet px
F = M_PX / 0.04118               # sheet px -> keel px
X0, KEEL_Y, KB = 12190, 2930, 500
DEAD_HB = 0.06                   # (+0.15 planking = 0.21 m: the keel and deadwood half-thickness)

def kx(x): return (X0 - x) * F
def ky(y): return KB - (KEEL_Y - y) * F

# name: (station x on the backbone (centre of the 5 mm bulkhead), top of the bulkhead on its sheet (centre line),
#        underside of the coperta at the station on the backbone)
ST = {"B02": (1739, 791, 1026), "B03": (1933, 756, 1040), "B04": (2320, 771, 1067), "B05": (2940, 2693, 1107),
      "B06": (4128, 2996, 1166), "B07": (5307, 2981, 1201), "B08": (6489, 4910, 1238), "B09": (7679, 4875, 1235),
      "B10": (8857, 4855, 1219), "B11": (9689, 6737, 1194), "B12": (10085, 6705, 1182), "B13": (10282, 6790, 1181)}

raw = json.load(open(os.path.join(HERE, "bulkheads_raw.json"), encoding="utf-8"))
out = {}; stations = {}
for name, (sx, top_b, under) in ST.items():
    rows = {int(k): v for k, v in raw[name]["rows"].items()}
    ys = sorted(rows)
    wide = sorted(ys, key=lambda y: -(rows[y][1] - rows[y][0]))[:max(5, len(ys) // 4)]
    cx = sorted((rows[y][0] + rows[y][1]) / 2 for y in wide)[len(wide) // 2]
    o = {}
    for y in ys:
        hb = cx - rows[y][0]                         # the left side (the right one is cut by labels on some)
        if hb < 8: continue
        yy = y - top_b + under                       # backbone y
        if yy >= KEEL_Y: continue
        o[yy] = hb
    # rows cut short by a label or a lightening hole (B12 near the waterline): interpolate over them
    ks = sorted(o)
    def notch(k):      # narrower than the side both above and below it: not the hull's shape
        up = [o[j] for j in ks if k - 150 <= j < k]; dn = [o[j] for j in ks if k < j <= k + 150]
        return bool(up and dn) and o[k] < 0.85 * max(up) and o[k] < 0.85 * max(dn)
    good = [k for k in ks if not notch(k)]
    for k in ks:
        if k not in good: o[k] = float(np.interp(k, good, [o[j] for j in good]))
    # below the widest row the side only widens going up (a lens of a notch left by the fill: take the running max)
    ks = sorted(o); ymax = max(ks, key=lambda k: o[k]); run = 0.0
    for k in reversed(ks):
        if k < ymax: break
        run = max(run, o[k]); o[k] = run
    # the deck camber at the top of the bulkhead: the side falls in steeply there (> 0.6 m per m over 20 rows).
    # Cut the top rows down to the lowest such row within 1 m of the top, so the hull above is extrapolated
    # from the side (tumblehome), not from the beam's curve
    ks = sorted(o); top = ks[0]; cut = None
    for yy in ks:
        if yy - top > 1.0 / M_PX: break
        if yy + 20 in o and o[yy] < o[yy + 20] - 12: cut = yy
    if cut is not None:
        for yy in [k for k in ks if k <= cut]: del o[yy]
    tip = max(o); hb_tip = o[tip]
    for yy in range(tip + 1, KEEL_Y + 1):          # deadwood down to the keel bottom
        o[yy] = min(hb_tip, DEAD_HB / M_PX)
    out[name] = {"rows": {str(y): [round(cx - h), round(cx + h)] for y, h in sorted(o.items())}}
    stations[name] = round(kx(sx), 1)
    print(f"{name}: px {kx(sx):7.1f}  top z {(KEEL_Y - min(o)) * M_PX:5.2f}  tip z {(KEEL_Y - tip) * M_PX:5.2f}  "
          f"max hb {max(o.values()) * M_PX:.2f} m")

# keel + stem + knee of the head (cutwater), s3 px, clockwise from the stern post's foot
S2 = lambda x, y: (x - 5, y - 130)
poly = [(1770, 2930), (9800, 2930),
        (10000, 2885), (10250, 2700), (10420, 2450), (10560, 2150), S2(10660, 2040),      # gripe -> cutwater at the WL
        S2(10780, 1900), S2(10900, 1780), S2(11010, 1680), S2(11100, 1580), S2(11160, 1480), S2(11200, 1400),
        (10950, 1330), (10700, 1355), (10560, 1360),                                       # top of the knee (head)
        (10560, 1150), (6000, 1210), (1600, 1000), (1545, 1590)]
P = [(kx(x), ky(y)) for x, y in poly]
def inside(px, py):
    c = False
    for (x1, y1), (x2, y2) in zip(P, P[1:] + P[:1]):
        if (y1 > py) != (y2 > py) and px < x1 + (py - y1) * (x2 - x1) / (y2 - y1): c = not c
    return c
xs = [p[0] for p in P]; ys = [p[1] for p in P]
rows, cols = {}, {}
for y in range(int(min(ys)), int(max(ys)) + 1):
    xi = [x for x in range(int(min(xs)) - 1, int(max(xs)) + 2) if inside(x + 0.5, y + 0.5)]
    if xi: rows[str(y)] = [xi[0], xi[-1]]
for x in range(int(min(xs)), int(max(xs)) + 1):
    yi = [y for y in range(int(min(ys)) - 1, int(max(ys)) + 2) if inside(x + 0.5, y + 0.5)]
    if yi: cols[str(x)] = [yi[0], yi[-1]]
out["KEEL"] = {"rows": rows, "cols": cols}
json.dump(out, open(os.path.join(HERE, "outlines_raw.json"), "w"), indent=0)
json.dump(stations, open(os.path.join(HERE, "stations.json"), "w"))
print("stations", json.dumps(stations))
# hull stem (the planked bow, inside the knee): s3 points -> [z, keel px] for build_params stem.profile
STEM = [(9800, 2930), (10000, 2860), (10150, 2760), (10280, 2620), (10380, 2450), (10450, 2280), (10500, 2100),
        (10525, 1900), (10540, 1700), (10550, 1500), (10555, 1300), (10560, 1150)]
print("stem.profile", json.dumps([[round((KEEL_Y - y) * M_PX, 2), round(kx(x), 1)] for x, y in STEM]))
print("keel px: post", round(kx(1770), 1), " forefoot", round(kx(9800), 1), " knee tip", round(min(xs), 1))
