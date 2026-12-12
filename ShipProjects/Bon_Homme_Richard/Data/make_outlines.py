"""Bon Homme Richard: outlines_raw.json for build_ship.py (MECHANICS.md -> M13.3, kit-with-bulkheads route).

python ShipProjects/Bon_Homme_Richard/Data/make_outlines.py

Inputs (all plan sheets share one scan scale, 0.0225 m per px of the full-size TIF, checked against the real ship:
beam 40 ft, LWL ~44 m, draught ~5.5 m):
  outlines_bulkheads.json - bulkheads B01..B12 of sheet 3 (extract_outlines.py, extract_config.json)
  Plans/Previews/1_full.png - sheet 1 side view (bow left): the stem / cutwater / head knee is a hand-picked polyline
Writes:
  outlines_raw.json - stations + KEEL piece in keel px (0.04118 m/px, the generator's unit)
  Plans/Previews/sheer_keel.png - sheet 1 rescaled to keel px (crop origin X0, Y0 of the full TIF)
"""
import json, os, sys
import numpy as np
from PIL import Image
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
# zmap.py (2026-12-12) lowered the kit's upper works; issue #105 phase 2 dropped it (the 13.7 m line is an open rail,
# not the planked side - NOTES.md): the outlines are as drawn. USE_ZMAP = True restores the old lowered hull.
USE_ZMAP = False
if USE_ZMAP:
    from zmap import zmap, zunmap
else:
    def zmap(z): return float(z)
    def zunmap(z): return float(z)
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
M_PX = 0.0225                     # m per px of the full-size scans
K = M_PX / 0.04118                # full px -> keel px
X0, Y0 = 1110, 1000               # crop origin of sheet 1 (puts the figurehead near keel col 30)
def kx(X): return (X - X0) * K
def ky(Y): return (Y - Y0) * K

raw = json.load(open(os.path.join(HERE, "outlines_bulkheads.json"), encoding="utf-8"))
out = {k: v for k, v in raw.items() if k not in ("B01", "B12", "B09")}   # B01 beakhead / B12 transom stand high, B09 leaked: interpolated

# fore edge of stem, cutwater and head knee (sheet 1 full px, top -> keel bottom)
FRONT = [(1165, 2060), (1185, 2140), (1230, 2190), (1330, 2225), (1440, 2255), (1462, 2300), (1478, 2360), (1492, 2400),
         (1515, 2450), (1555, 2505), (1610, 2550), (1680, 2600), (1760, 2638), (1850, 2645)]
# top edge of the head knee (under the head grating), from the figure back to the stem head
KTOP = [(1160, 2080), (1220, 2160), (1350, 2195), (1530, 2215)]
BACK = 3375                       # stern post at the keel
KB = int(round(ky(2645)))
def interp(pts, y):
    for (xa, ya), (xb, yb) in zip(pts, pts[1:]):
        if ya <= y <= yb: return xa + (xb - xa) * (y - ya) / max(1e-6, yb - ya)
    return pts[-1][0] if y > pts[-1][1] else pts[0][0]
fk = [(kx(x), ky(y)) for x, y in FRONT]
rows = {}
for y in range(int(ky(FRONT[0][1])), KB + 1):
    rows[y] = [int(round(interp(fk, y))), int(round(kx(BACK)))]
tk = [(kx(x), ky(y)) for x, y in KTOP]
def top_at(c):
    for (xa, ya), (xb, yb) in zip(tk, tk[1:]):
        if xa <= c <= xb: return ya + (yb - ya) * (c - xa) / (xb - xa)
    return tk[0][1] if c < tk[0][0] else tk[-1][1]
cols = {}
for c in range(min(v[0] for v in rows.values()), int(round(kx(BACK))) + 1):
    ys = [y for y, v in rows.items() if v[0] <= c]
    if ys: cols[c] = [int(round(min(max(min(ys), top_at(c)), max(ys) - 4))), max(ys)]   # (never upside down at the tip)
out["KEEL"] = {"rows": {str(k): v for k, v in rows.items()}, "cols": {str(k): v for k, v in cols.items()}}

# ---- lower the upper works (zmap): every outline row is re-sampled at its new height
SKP = 0.04118
def remap_rows(rows_, bottom, m_px):
    """rows {y: [a, b]} with y growing down, bottom row = z 0 -> the same outline with z' = zmap(z)."""
    ys = sorted(int(y) for y in rows_)
    top_new = zmap((bottom - ys[0]) * m_px)
    res = {}
    for yn in range(int(round(bottom - top_new / m_px)), bottom + 1):
        z_old = zunmap((bottom - yn) * m_px)
        yo = int(round(bottom - z_old / m_px))
        yo = min(ys, key=lambda y: abs(y - yo)) if str(yo) not in rows_ and yo not in rows_ else yo
        res[str(yn)] = rows_[str(yo)] if str(yo) in rows_ else rows_[yo]
    return res
for name, v in out.items():
    if name == "KEEL":
        kb = max(int(y) for y in v["rows"])
        v["rows"] = remap_rows(v["rows"], kb, SKP)
        v["cols"] = {c: [int(round(kb - zmap((kb - a) * SKP) / SKP)), int(round(kb - zmap((kb - b) * SKP) / SKP))]
                     for c, (a, b) in v["cols"].items()}
    else:
        bottom = max(int(y) for y in v["rows"])
        v["rows"] = remap_rows(v["rows"], bottom, M_PX)
        v.pop("cols", None)
json.dump(out, open(os.path.join(HERE, "outlines_raw.json"), "w"), indent=0)
print("KEEL rows", min(rows), "..", KB, " stations", sorted(k for k in out if k != "KEEL"))

im = Image.open(os.path.join(ROOT, "Plans", "Previews", "1_full.png")).convert("L")
im = im.crop((X0, 0, im.size[0], im.size[1]))
im = im.resize((int(im.size[0] * K), int(im.size[1] * K)), Image.LANCZOS)
# keep Y0 as the crop origin in keel px too
im = im.crop((0, int(Y0 * K), im.size[0], im.size[1]))
im.save(os.path.join(ROOT, "Plans", "Previews", "sheer_keel.png"))
# the same sheet with its upper works lowered like the model (zmap), for the side overlay (overlay_plans.py)
a = np.asarray(im); H_ = a.shape[0]; KBr = 899
src = [min(H_ - 1, max(0, int(round(KBr - zunmap((KBr - y) * SKP) / SKP)))) for y in range(H_)]
Image.fromarray(a[src, :]).save(os.path.join(ROOT, "Plans", "Previews", "sheer_keel_lowered.png"))
print("sheer_keel.png", im.size, "KB", KB)
