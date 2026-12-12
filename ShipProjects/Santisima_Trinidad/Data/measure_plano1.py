"""Plano 1 (stcuader, sheer plan): trace rail, wales, channels on the x4 deskewed side view -> keel px / z."""
import sys, os, json
sys.path.insert(0, os.path.dirname(__file__))
from measure_common import *
from PIL import ImageDraw
IMG = os.path.join(OUT, "p1_side_x4.png")
g = np.asarray(Image.open(IMG).convert("L")) < 140
hz = horiz_mask(g, 6)
def kz(x, y): return x / 4, (KEEL_BOTTOM * 4 - y) / 4 * M_PER_KEEL
SEEDS = {   # name: (seed x4, seed y4, x4 min, x4 max)
    "rail_forecastle": (1600, 438, 880, 2180),
    "rail_waist": (3200, 470, 2240, 3770),
    "rail_qd_fwd": (3950, 446, 3800, 4110),
    "rail_qd": (4600, 390, 4130, 5240),
    "rail_poop": (5600, 320, 5262, 6660),
    "poop_open_rail": (5600, 210, 5240, 6660),
    "band_qu_top": (3200, 569, 700, 6400),
    "band_qu_bot": (3200, 640, 700, 6400),
    "band_um_top": (3200, 736, 700, 6400),
    "band_um_bot": (3200, 810, 700, 6400),
    "band_ml_top": (3200, 926, 700, 6400),
    "band_ml_bot": (3200, 1002, 700, 6400),
    "main_wale_top": (3200, 1122, 700, 6400),
    "main_wale_bot": (3200, 1236, 700, 6400),
    "LA7": (3200, 1184, 700, 6600),
    "base_line": (3200, 1894, 700, 6600),
    "keel_bottom_line": (3200, 1946, 700, 6600),
}
if len(sys.argv) > 1: SEEDS.update(json.load(open(sys.argv[1])))
res = {}
for name, (sx, sy, x0, x1) in SEEDS.items():
    a = follow(hz, sx, sy, x0); b = follow(hz, sx, sy, x1)
    pts = sorted(set(a + b))
    res[name] = pts
json.dump(res, open(os.path.join(OUT, "p1_lines_raw.json"), "w"))
im = Image.open(IMG).convert("RGB"); d = ImageDraw.Draw(im)
cols = [(255,0,0),(0,170,0),(0,0,255),(210,0,210),(0,150,150),(220,120,0)]
for i, (n, pts) in enumerate(res.items()):
    if len(pts) > 1: d.line(pts, fill=cols[i % 6], width=3)
    d.text((pts[0][0] - 60, pts[0][1] - 6), n, fill=cols[i % 6])
im.save(os.path.join(OUT, "p1_lines.png"))
for n, pts in res.items():
    s = [(round(kz(*p)[0]), round(kz(*p)[1], 2)) for p in pts[::max(1, len(pts)//12)]]
    print(n, len(pts), s)
