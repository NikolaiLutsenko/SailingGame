"""Shared helpers for measuring Trinidad's plans (issue #105). Load sheets, map Plano 1 (stcuader) pixels to keel px."""
import math, os
import numpy as np
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PLANS = os.path.join(ROOT, "Plans")
OUT = os.path.join(ROOT, "Renders", "measure")
M_PER_ORIG = 0.0047625          # Plano 1, 400 dpi at 1:75
M_PER_KEEL = 0.04118
KEEL_BOTTOM = 486               # keel px row of the keel bottom in sheer_keel.png
CROP = (3900, 1300, 18727, 6100)
ANG = 1.66
KW, KH = 1715, 555

def load(name, scale=1.0):
    im = Image.open(os.path.join(PLANS, name)).convert("L")
    if scale != 1.0:
        im = im.resize((round(im.width * scale), round(im.height * scale)), Image.BILINEAR)
    return im

def make_keel_image():
    """Rebuild sheer_keel.png the way NOTES.md describes (crop, rotate -1.66, scale, mirror)."""
    im = load("stcuader.tiff").crop(CROP)
    im = im.rotate(-ANG, resample=Image.BILINEAR, fillcolor=255)
    im = im.resize((KW, KH), Image.BILINEAR)
    return im.transpose(Image.FLIP_LEFT_RIGHT)

def orig_to_keel(X, Y, ang=ANG):
    """stcuader pixel -> (keel px x, z m above keel bottom). PIL rotate(-a) turns the image clockwise about the crop centre."""
    cw, ch = CROP[2] - CROP[0], CROP[3] - CROP[1]
    cx, cy = cw / 2, ch / 2
    x, y = X - CROP[0] - cx, Y - CROP[1] - cy
    a = math.radians(ang)
    # clockwise rotation in image coords (y down): x' = x cos + y sin? -> derive: PIL rotate(theta) is CCW visually.
    xr = x * math.cos(a) - y * math.sin(a)
    yr = x * math.sin(a) + y * math.cos(a)
    xr += cx; yr += cy
    kx = xr * KW / cw; ky = yr * KH / ch
    kx = KW - kx
    return kx, (KEEL_BOTTOM - ky) * M_PER_KEEL

def components(mask, min_w=1, max_w=10**9, min_h=1, max_h=10**9):
    """Connected components (4-conn) of a bool mask by row runs + union-find. Returns list of
    (x0, y0, x1, y1, area) with x1/y1 exclusive, filtered by size."""
    H, W = mask.shape
    runs = []      # (y, x0, x1)
    row_runs = []
    for y in range(H):
        r = mask[y]
        d = np.diff(np.concatenate(([0], r.view(np.int8), [0])))
        s = np.flatnonzero(d == 1); e = np.flatnonzero(d == -1)
        start = len(runs)
        runs.extend((y, a, b) for a, b in zip(s, e))
        row_runs.append((start, len(runs)))
    par = list(range(len(runs)))
    def f(i):
        while par[i] != i:
            par[i] = par[par[i]]; i = par[i]
        return i
    for y in range(1, H):
        a0, a1 = row_runs[y - 1]; b0, b1 = row_runs[y]
        i, j = a0, b0
        while i < a1 and j < b1:
            _, xa0, xa1 = runs[i]; _, xb0, xb1 = runs[j]
            if xa0 < xb1 and xb0 < xa1:
                ri, rj = f(i), f(j)
                if ri != rj: par[ri] = rj
            if xa1 < xb1: i += 1
            else: j += 1
    box = {}
    for k, (y, a, b) in enumerate(runs):
        r = f(k)
        if r in box:
            bx = box[r]; bx[0] = min(bx[0], a); bx[1] = min(bx[1], y); bx[2] = max(bx[2], b); bx[3] = max(bx[3], y + 1); bx[4] += b - a
        else: box[r] = [a, y, b, y + 1, b - a]
    out = []
    for bx in box.values():
        w = bx[2] - bx[0]; h = bx[3] - bx[1]
        if min_w <= w <= max_w and min_h <= h <= max_h: out.append(tuple(int(v) for v in bx))
    return out

def horiz_mask(g_dark, k=6, need=None):
    need = need if need is not None else 2 * k
    cs = np.cumsum(np.pad(g_dark, ((0, 0), (k + 1, k))).astype(np.int32), axis=1)
    return (cs[:, 2 * k + 1:] - cs[:, :-2 * k - 1]) >= need

def follow(hz, x_seed, y_seed, x_end, step=4, tol=3, max_gap=160, slope_n=6):
    """Follow a near-horizontal line in mask hz from (x_seed, y_seed) toward x_end. Returns [(x, y)] of hits."""
    H, W = hz.shape
    d = 1 if x_end > x_seed else -1
    # snap seed
    col = hz[max(0, int(y_seed) - 6):int(y_seed) + 7, int(x_seed)]
    ys = np.flatnonzero(col)
    if len(ys) == 0: return []
    y = max(0, int(y_seed) - 6) + ys[np.argmin(abs(ys + max(0, int(y_seed) - 6) - y_seed))]
    pts = [(x_seed, float(y))]
    x = x_seed; last_hit = x
    while (x - x_end) * d < 0:
        x += d * step
        if not (0 <= x < W): break
        if len(pts) > slope_n:
            (xa, ya), (xb, yb) = pts[-slope_n], pts[-1]
            s = (yb - ya) / (xb - xa) if xb != xa else 0
        else: s = 0
        pred = pts[-1][1] + s * (x - pts[-1][0])
        lo = int(pred - tol); hi = int(pred + tol) + 1
        col = hz[max(lo, 0):hi, x]
        hits = np.flatnonzero(col)
        if len(hits):
            # centre of the run nearest pred
            yy = hits + max(lo, 0)
            runs = np.split(yy, np.flatnonzero(np.diff(yy) > 1) + 1)
            best = min(runs, key=lambda r: abs(r.mean() - pred))
            pts.append((x, float(best.mean()))); last_hit = x
        elif abs(x - last_hit) > max_gap: break
    return pts

import json as _json
_REG = None
def rig_tf(sheet, X, Y):
    """Rig sheet half-scale deskewed mirrored px (Renders/measure/<sheet>_half.png) -> (keel px, z m). Similarity
    fitted on the 12 lower-deck ports against Plano 1 (Renders/measure/rig_registration.json)."""
    global _REG
    if _REG is None: _REG = _json.load(open(os.path.join(OUT, "rig_registration.json")))
    r = _REG[sheet]
    kx = r["a"] * X - r["b"] * Y + r["tx"]; ky = r["b"] * X + r["a"] * Y + r["ty"]
    return kx, (KEEL_BOTTOM - ky) * M_PER_KEEL
def rig_scale(sheet):
    global _REG
    if _REG is None: _REG = _json.load(open(os.path.join(OUT, "rig_registration.json")))
    r = _REG[sheet]; return math.hypot(r["a"], r["b"]) * M_PER_KEEL   # m per half-px
